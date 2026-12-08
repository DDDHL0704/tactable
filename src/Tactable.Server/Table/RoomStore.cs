using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Microsoft.Data.Sqlite;

namespace Tactable.Server.Table;

internal sealed class RoomStore(Database database, PackageStore packages)
{
    public List<RoomState> LoadActive()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT snapshot FROM rooms WHERE archived = 0";
        using var reader = command.ExecuteReader();
        var rooms = new List<RoomState>();
        while (reader.Read())
        {
            rooms.Add(ModePreset.EnsureTrackers(JsonSerializer.Deserialize<RoomState>(reader.GetString(0), Database.Json)!));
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
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO rooms (id, code, snapshot) VALUES ($id, $code, $snapshot)
            ON CONFLICT (code) DO NOTHING
            """;
        command.Parameters.AddWithValue("$code", state.Code);
        command.Parameters.AddWithValue("$id", state.RoomId);
        command.Parameters.AddWithValue("$snapshot", JsonSerializer.Serialize(state, Database.Json));
        if (command.ExecuteNonQuery() == 0)
            return null;

        // 房间和活跃任务关联一起提交，防止两个请求同时开启任务。
        if (campaign is not null)
            CampaignStore.Attach(transaction, campaign, state);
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
        var state = RoomState.Create(request, package, scenario, code, story);
        if (story is null)
            return state;
        try
        {
            return StoryEngine.Initialize(state, campaign!);
        }
        catch (Exception exception) when (exception is OperationError or OverflowException)
        {
            throw new CampaignException(StatusCodes.Status400BadRequest, "任务开局布置失败");
        }
    }

    public void Save(RoomState state, string? operation = null, long? undoneSeq = null,
        CampaignSettlement? settlement = null, (string Seat, Guid Player)? binding = null,
        IReadOnlyList<StoryLog>? storyActions = null)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE rooms SET snapshot = $snapshot WHERE id = $id";
        command.Parameters.AddWithValue("$id", state.RoomId);
        command.Parameters.AddWithValue("$snapshot", JsonSerializer.Serialize(state, Database.Json));
        command.ExecuteNonQuery();

        if (operation is not null)
        {
            var entry = state.Log.First(item => item.Seq == state.Seq);
            command.Parameters.Clear();
            command.CommandText = """
                INSERT INTO room_operations (room_id, seq, at, seat, type, text, undone_seq)
                VALUES ($id, $seq, $at, $seat, $type, $text, $undone)
                """;
            command.Parameters.AddWithValue("$id", state.RoomId);
            command.Parameters.AddWithValue("$seq", entry.Seq);
            command.Parameters.AddWithValue("$at", entry.At);
            command.Parameters.AddWithValue("$seat", entry.Seat!);
            command.Parameters.AddWithValue("$type", operation);
            command.Parameters.AddWithValue("$text", entry.Text);
            command.Parameters.AddWithValue("$undone", (object?)undoneSeq ?? DBNull.Value);
            command.ExecuteNonQuery();
        }

        if (storyActions is not null)
            SaveStoryActions(transaction, state, storyActions);
        if (binding is { } bind)
            CampaignStore.BindSeat(transaction, state, bind.Seat, bind.Player);
        if (settlement is not null)
            CampaignStore.Complete(transaction, state, settlement);
        transaction.Commit();
    }

    private static void SaveStoryActions(SqliteTransaction transaction, RoomState state, IReadOnlyList<StoryLog> actions)
    {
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
            position.Value = i;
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
