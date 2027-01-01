using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Tactable.Server.Storage;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;
using Microsoft.Data.Sqlite;

namespace Tactable.Server.Table;

internal sealed class RoomStore(Database database, PackageStore packages, RuleHooks hooks)
{
    // 相邻撤销点的棋盘大部分相同。只在存库时一起压缩，当前局面仍可用 SQLite 直接查。
    private sealed class UndoHistoryConverter : JsonConverter<List<UndoSnapshot>>
    {
        public override List<UndoSnapshot> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.StartArray)
                return [.. JsonSerializer.Deserialize<UndoSnapshot[]>(ref reader, options)!];

            using var buffer = new MemoryStream(reader.GetBytesFromBase64());
            using var history = new BrotliStream(buffer, CompressionMode.Decompress);
            return [.. JsonSerializer.Deserialize<UndoSnapshot[]>(history, options)!];
        }

        public override void Write(Utf8JsonWriter writer, List<UndoSnapshot> value, JsonSerializerOptions options)
        {
            // 没有重复棋盘时沿用旧数组。按数组序列化，避免递归进入此转换器。
            if (value.Count < 2)
            {
                JsonSerializer.Serialize(writer, value.ToArray(), options);
                return;
            }

            using var buffer = new MemoryStream();
            using (var history = new BrotliStream(buffer, new BrotliCompressionOptions { Quality = 2 }, leaveOpen: true))
                JsonSerializer.Serialize(history, value.ToArray(), options);
            writer.WriteBase64StringValue(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        }
    }

    private static readonly JsonSerializerOptions SnapshotJson = new(Database.Json)
    {
        Converters = { new UndoHistoryConverter() },
        // 只写入库内 JSON，不嵌入网页。撤销历史里的中文直接存 UTF-8。
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                type =>
                {
                    if (type.Type == typeof(RoomState))
                        type.Properties.Single(property => property.Name == "package").ShouldSerialize = (_, _) => false;
                }
            }
        }
    };

    // 房间只读包定义，局内变化写在各自的快照里。最后一间房归档后不再保留大包。
    private readonly Dictionary<string, WeakReference<PackageDef>> loadedPackages = [];

    private PackageDef ReadPackage(byte[] document)
    {
        // 同编号、同版本也可能重新导入过，用完整原文的摘要区分。
        var key = Convert.ToHexString(SHA256.HashData(document));
        if (loadedPackages.TryGetValue(key, out var cached) && cached.TryGetTarget(out var package))
            return package;

        package = JsonSerializer.Deserialize<PackageDef>(document, Database.Json)!;
        loadedPackages[key] = new(package);
        return package;
    }

    public List<RoomState> LoadActive()
    {
        var rooms = LoadRooms(null);
        var ids = rooms.Where(r => r.MissionId is not null && r.CampaignTaskStatus == RoomState.ActiveTask)
            .Select(r => r.CampaignId!).ToArray();
        if (ids.Length == 0)
            return rooms;

        // 一次查本批活动房的轻量索引。只修内存，随正常存房落盘，不推进步骤或存档版本。
        using var connection = database.Open();
        var stories = CampaignStore.ReadIndex(connection, activeIds: ids).ToDictionary(item => item.Id);
        for (var i = 0; i < rooms.Count; i++)
        {
            var room = rooms[i];
            if (room.CampaignId is { } id && stories.GetValueOrDefault(id) is { Players: { } players } story
                && story.ActiveRoomId == room.RoomId)
                rooms[i] = room.WithOwners(players);
        }
        return rooms;
    }

    public RoomState? LoadSettled(string id) => LoadRooms(id).SingleOrDefault();

    private List<RoomState> LoadRooms(string? settledId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT rooms.snapshot, CAST(room_packages.document AS BLOB)
            FROM rooms JOIN room_packages ON rooms.id = room_packages.room_id
            WHERE rooms.archived = 0
            """;
        // 未关联战役的房间没有这个字段，启动时也要读。
        command.CommandText += settledId is null
            ? " AND json_extract(rooms.snapshot, '$.campaignTaskStatus') IS NOT $settled"
            : " AND rooms.id = $id AND json_extract(rooms.snapshot, '$.campaignTaskStatus') = $settled";
        command.Parameters.AddWithValue("$settled", RoomState.SettledTask);
        if (settledId is not null)
            command.Parameters.AddWithValue("$id", settledId);
        using var reader = command.ExecuteReader();
        var rooms = new List<RoomState>();
        while (reader.Read())
        {
            var snapshot = JsonSerializer.Deserialize<RoomState>(reader.GetString(0), SnapshotJson)!;
            var package = ReadPackage(reader.GetFieldValue<byte[]>(1));
            snapshot = snapshot with { Package = package };
            if (snapshot.UndoRequest is { Seq: 0 } request && snapshot.UndoSnapshots.LastOrDefault() is { } last)
                snapshot = snapshot with { UndoRequest = request with { Steps = 1, Seq = last.Seq } };
            BoardActions.RepairLegacyWithdrawals(snapshot.Board);
            if (snapshot.Mode == "campaign")
            {
                void RestoreCampaign(BoardState board, RuleBatch? batch)
                {
                    StoryEngine.RestoreOpeningTotals(batch, package, snapshot.ScenarioId);
                    CampaignSupply.RestoreVisibility(board.Zones, batch);
                    EffectRuntime.RestoreEquipmentSources(snapshot, board);
                    OpeningAllies.RestorePlacement(snapshot, board, batch);
                    OpeningHeroPlacement.RestorePlacement(snapshot, board, batch);
                }

                RestoreCampaign(snapshot.Board, snapshot.PendingBatch);
                foreach (var undo in snapshot.UndoSnapshots)
                    RestoreCampaign(undo.Board, undo.PendingBatch);
                foreach (var group in snapshot.Board.Groups)
                    StatusDeployment.RecordDefeatedUniqueGroup(snapshot.Board, package, group.Id);
            }
            if (snapshot.Board.Activation is { DoneFigureIds: null } activation)
            {
                // 旧快照只有整组的剩余行动，把它交给当前组第一枚可行动棋子。
                var figure = BoardActions.ActiveGroupFigures(snapshot.Board, activation).FirstOrDefault();
                snapshot.Board.Activation = activation with { FigureId = figure?.Id, DoneFigureIds = [] };
            }
            var room = ModePreset.EnsureTrackers(snapshot);
            rooms.Add(RefreshRewards(room, connection));
        }

        return rooms;
    }

    public RoomState? Insert(CreateRoom request, Guid? player, string code)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        using var transaction = connection.BeginTransaction();
        var campaign = CampaignStore.ForRoom(transaction, request, player);
        var state = CreateState(request, campaign, code);
        // 碰到房间码冲突时事务回滚，存档版本和房间关联都不会留下。
        if (campaign is not null)
        {
            var (owned, carried) = CampaignLoadout.Resolve(campaign, campaign.Loadout);
            CampaignCardMoves.CommitLoadout(campaign, owned);
            campaign = campaign with { OwnedCards = owned };
            campaign = CampaignStore.Attach(transaction, campaign, state);
            state = state with { CampaignVersion = campaign.Version };
            if (campaign.Story is not null)
                state = InitializeStory(state, campaign with { OwnedCards = carried });
            state = CampaignStore.SyncCardEffects(transaction, state, [], []);
            if (state.CampaignVersion != campaign.Version)
                state = RefreshRewards(state, connection, transaction);
        }
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO rooms (id, code, snapshot) VALUES ($id, $code, CAST($snapshot AS TEXT))
            ON CONFLICT (code) DO NOTHING
            """;
        command.Parameters.AddWithValue("$code", state.Code);
        command.Parameters.AddWithValue("$id", state.RoomId);
        command.Parameters.AddWithValue("$snapshot", JsonSerializer.SerializeToUtf8Bytes(state, SnapshotJson));
        if (command.ExecuteNonQuery() == 0)
            return null;

        // 房间始终使用开房时的内容。每步写入的快照只记录会变的桌面。
        command.Parameters.Clear();
        command.CommandText = "INSERT INTO room_packages (room_id, document) VALUES ($id, $document)";
        command.Parameters.AddWithValue("$id", state.RoomId);
        command.Parameters.AddWithValue("$document", JsonSerializer.Serialize(state.Package, Database.Json));
        command.ExecuteNonQuery();

        SaveStoryActions(transaction, state, state.InitialStoryLogs);
        transaction.Commit();
        return state;
    }

    private RoomState CreateState(CreateRoom request, Campaign? campaign, string code)
    {
        var story = campaign?.Story;
        var packageId = request.PackageId ?? campaign?.PackageId;
        var package = story?.Package ?? (packageId is null ? null : packages.Get(packageId));
        var scenarioId = story?.Book.Missions.Single(mission => mission.Id == request.MissionId).ScenarioId ?? request.ScenarioId;
        var scenario = package?.Scenarios.FirstOrDefault(item => item.Id == scenarioId);
        if (package is null || scenario is null)
            throw new CampaignException(StatusCodes.Status400BadRequest, "找不到内容包或场景");
        return RoomState.Create(request, package, scenario, code, story);
    }

    private RoomState InitializeStory(RoomState state, Campaign campaign)
    {
        try
        {
            return StoryEngine.Initialize(state, campaign, hooks);
        }
        catch (Exception exception) when (exception is OperationError or OverflowException)
        {
            throw new CampaignException(StatusCodes.Status400BadRequest, "任务开局布置失败");
        }
    }

    private RoomState RefreshRewards(RoomState room, SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        if (room.CampaignTaskStatus != RoomState.ActiveTask || room.CampaignId is not { } id
            || room.Board.Story is not { ResultId: { } result, Resolution.RewardPreview.CampaignVersion: { } version } story)
            return room;

        var campaign = CampaignStore.Read(connection, id, transaction);
        if (campaign?.ActiveRoomId != room.RoomId || campaign.Version <= version)
            return room;

        // 任务清理已经执行完，只按同步后的余额和持牌重算奖励。待选也要引用新预览里的奖励实例。
        var board = room.Board with { Story = story with { } };
        var engine = new StoryEngine(room, board, room.Seq, () => campaign);
        var batch = room.PendingBatch is { } pending ? pending with { Choice = null } : new RuleBatch(RoomState.NewId());
        var rules = new RuleBatchContext(room, board, "p1", engine, hooks, batch);
        var resolution = engine.Resolve(result);
        board.Story.Resolution = resolution;
        CampaignRewards.ContinueChoices(rules, resolution, story.UsesRewardChoices);
        return room with { Board = board, CampaignVersion = campaign.Version, PendingBatch = batch.Choice is null ? null : batch };
    }

    public RoomState Save(RoomState state, string? operation = null, IReadOnlyList<OwnedCard>? restoredAgendas = null,
        CampaignSettlement? settlement = null, (string Seat, Guid Player)? binding = null,
        IReadOnlyList<StoryLog>? storyActions = null, AgendaChange? agenda = null,
        BoardState? previousBoard = null, bool refreshRewards = false)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var version = state.CampaignVersion;
        if (binding is { } bind)
            state = state with { CampaignVersion = CampaignStore.BindSeat(transaction, state, bind.Seat, bind.Player) };
        if (previousBoard is not null)
            state = CampaignStore.SyncCardEffects(transaction, state, previousBoard.AgendaEffects, previousBoard.CampaignCreditPayments, restoredAgendas);
        if (settlement is not null)
        {
            (state, var settlementLogs) = CampaignStore.Complete(transaction, state, settlement, hooks);
            storyActions = [.. storyActions ?? [], .. settlementLogs];
        }
        if (agenda is not null)
            state = state with { CampaignVersion = CampaignStore.ChangeAgenda(transaction, state, agenda) };
        if (refreshRewards || state.CampaignVersion != version)
            state = RefreshRewards(state, connection, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // 直接绑定 UTF-8，避免每步把整份快照往返转成 UTF-16。列仍存 TEXT。
        command.CommandText = "UPDATE rooms SET snapshot = CAST($snapshot AS TEXT) WHERE id = $id";
        command.Parameters.AddWithValue("$id", state.RoomId);
        command.Parameters.AddWithValue("$snapshot", JsonSerializer.SerializeToUtf8Bytes(state, SnapshotJson));
        command.ExecuteNonQuery();

        if (operation is not null)
        {
            var entry = state.Log.First(item => item.Seq == state.Seq);
            command.Parameters.Clear();
            command.CommandText = """
                INSERT INTO room_operations (room_id, seq, at, seat, type, text, undone_seq, undone_to_seq)
                VALUES ($id, $seq, $at, $seat, $type, $text, $undone, $to)
                """;
            command.Parameters.AddWithValue("$id", state.RoomId);
            command.Parameters.AddWithValue("$seq", entry.Seq);
            command.Parameters.AddWithValue("$at", entry.At);
            command.Parameters.AddWithValue("$seat", entry.Seat!);
            command.Parameters.AddWithValue("$type", operation);
            command.Parameters.AddWithValue("$text", entry.Text);
            command.Parameters.AddWithValue("$undone", (object?)entry.UndoneSeq ?? DBNull.Value);
            command.Parameters.AddWithValue("$to", (object?)entry.UndoneToSeq ?? DBNull.Value);
            command.ExecuteNonQuery();
        }

        if (storyActions is { Count: > 0 })
            SaveStoryActions(transaction, state, storyActions);
        transaction.Commit();
        return state;
    }

    private static void SaveStoryActions(SqliteTransaction transaction, RoomState state, IReadOnlyList<StoryLog> actions)
    {
        using var nextPositionCommand = transaction.Connection!.CreateCommand();
        nextPositionCommand.Transaction = transaction;
        nextPositionCommand.CommandText = "SELECT COALESCE(MAX(position) + 1, 0) FROM room_story_actions WHERE room_id = $id AND seq = $seq";
        nextPositionCommand.Parameters.AddWithValue("$id", state.RoomId);
        nextPositionCommand.Parameters.AddWithValue("$seq", state.Seq);
        var nextPosition = Convert.ToInt32(nextPositionCommand.ExecuteScalar());

        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO room_story_actions (room_id, seq, position, type, text, audience)
            VALUES ($id, $seq, $position, $type, $text, $audience)
            """;
        command.Parameters.AddWithValue("$id", state.RoomId);
        command.Parameters.AddWithValue("$seq", state.Seq);
        var position = command.Parameters.Add("$position", SqliteType.Integer);
        var type = command.Parameters.Add("$type", SqliteType.Text);
        var text = command.Parameters.Add("$text", SqliteType.Text);
        var audience = command.Parameters.Add("$audience", SqliteType.Text);
        for (var i = 0; i < actions.Count; i++)
        {
            position.Value = nextPosition + i;
            type.Value = actions[i].Type;
            text.Value = actions[i].Text;
            audience.Value = (object?)actions[i].Audience ?? DBNull.Value;
            command.ExecuteNonQuery();
        }
    }

    public void Archive(RoomState room, Guid? player)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        using var transaction = connection.BeginTransaction();
        CampaignStore.AuthorizeArchive(transaction, room, player);
        command.Transaction = transaction;
        command.CommandText = "UPDATE rooms SET archived = 1 WHERE id = $id";
        command.Parameters.AddWithValue("$id", room.RoomId);
        command.ExecuteNonQuery();
        if (room.CampaignTaskStatus == RoomState.ActiveTask)
            CampaignStore.Complete(transaction, room, null);
        transaction.Commit();
    }
}
