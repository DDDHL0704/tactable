using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Campaigns;

internal sealed partial class CampaignStore(Database database, PackageStore packages, ILogger<CampaignStore> logger)
{
    // 旧服务器可能已把重复任务写进存档。启动时一次性清掉空闲存档中的旧候选。
    public void RepairForcedQueues()
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT document FROM campaigns
            WHERE json_extract(document, '$.activeRoomId') IS NULL
              AND json_array_length(document, '$.story.forced') > 0
            """;
        var repairs = new List<Campaign>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var campaign = JsonSerializer.Deserialize<Campaign>(reader.GetString(0), Database.Json)!;
                var repaired = RemovePlayedForcedMissions(campaign);
                if (!ReferenceEquals(repaired, campaign))
                    repairs.Add(repaired);
            }
        }

        foreach (var campaign in repairs)
        {
            Save(transaction, campaign);
            logger.LogInformation("战役存档 {CampaignId} 执行 {Operation}", campaign.Id, "story.repairForcedQueue");
        }
        transaction.Commit();
    }

    public List<CampaignSummary> List(Guid? player)
    {
        using var connection = database.Open();
        return ReadIndex(connection).Where(item => item.Players is null || item.SeatOf(player) is not null)
            .Select(item => item.Summary(player)).ToList();
    }

    public Campaign? Get(string id, Guid? player)
    {
        using var connection = database.Open();
        var campaign = Read(connection, id);
        if (campaign is not null)
            RequireParticipant(campaign, player);
        return campaign;
    }

    public Campaign Create(CreateCampaign request, Guid? player)
    {
        Validate(request.Name, request.Sides);
        if (string.IsNullOrEmpty(request.PackageId) || packages.Get(request.PackageId) is not { } package)
            throw new CampaignException(StatusCodes.Status400BadRequest, "找不到内容包");

        var campaign = new Campaign(RoomState.NewId(), request.Name.Trim(), request.PackageId, null, DateTimeOffset.UtcNow,
            request.Sides, []);
        if (request.StorybookId is not null)
        {
            if (player is null || !StoryValidation.IsSeat(request.Seat))
                throw new CampaignException(StatusCodes.Status400BadRequest, "请选择座位，并用 X-Player-Id 提交玩家 UUID");
            var book = package.Storybooks.FirstOrDefault(item => item.Id == request.StorybookId)
                ?? throw new CampaignException(StatusCodes.Status400BadRequest, "找不到故事书");
            var heroes = request.Heroes ?? [];
            if (heroes.Length is < 2 or > 4)
                throw new CampaignException(StatusCodes.Status400BadRequest, "战役需要 2～4 名英雄");
            if (heroes.Any(hero => hero is null || string.IsNullOrWhiteSpace(hero.Id) || string.IsNullOrWhiteSpace(hero.Name)
                || !package.Units.Any(unit => unit.Id == hero.UnitDefId && unit.Side is null or "" or "p2"))
                || heroes.Select(hero => hero.Id).Distinct().Count() != heroes.Length)
                throw new CampaignException(StatusCodes.Status400BadRequest, "英雄编号、名称或单位无效");
            if (book.Preparation is { } config && heroes.Any(hero =>
                !config.Decks.Any(deck => deck.Kind == "heroClass" && deck.UnitDefId == hero.UnitDefId)))
                throw PreparationRules.BadRequest("所选英雄须有职业组");
            if (book.Preparation?.TimePeriod is not null)
            {
                // 只在新战役的独立快照中固定可用牌池。候选、选组和自动建堆读取同一份配置。
                var preparation = book.Preparation.ForTimePeriod(package.Cards.ToDictionary(card => card.Id));
                package = package with
                {
                    Storybooks = package.Storybooks.Select(item => item.Id == book.Id
                        ? item with { Preparation = preparation } : item).ToArray()
                };
            }
            campaign = campaign with
            {
                Sides = book.Preparation is null ? campaign.Sides : PreparationRules.KeepResourceRows(new(new([], []), new([], [])), campaign.Sides),
                Story = new(book.Id, package, new() { [request.Seat!] = player.Value }, heroes, book.Flow!.Start)
            };
        }
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO campaigns (id, updated_at, document) VALUES ($id, $updatedAt, $document)";
        BindCampaign(command, campaign);
        command.ExecuteNonQuery();
        SaveIndex(connection, campaign, transaction);
        if (campaign.Story is not null)
            IssueCode(transaction, campaign.Id, request.Seat!);
        transaction.Commit();
        return campaign;
    }

    public Campaign Update(string id, UpdateCampaign request, Guid? player)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var campaign = RequireIdle(transaction, id, player, request.Version);
        Validate(request.Name, request.Sides);
        var sides = campaign.Story?.Book.Preparation is null ? request.Sides
            : PreparationRules.KeepResourceRows(campaign.Sides, request.Sides);
        campaign = campaign with { Name = request.Name.Trim(), Sides = sides, UpdatedAt = DateTimeOffset.UtcNow };
        campaign = Save(transaction, campaign);
        transaction.Commit();
        return campaign;
    }

    public Campaign Prepare(string id, Guid? player, int? version, string operation, Func<Campaign, string, Campaign> change)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var campaign = Read(connection, id, transaction) ?? throw new CampaignException(StatusCodes.Status404NotFound, "找不到战役存档");
        var seat = campaign.Story?.SeatOf(player) ?? throw PreparationRules.Forbidden("仅存档参与者可整备");
        if (version is null)
            throw PreparationRules.BadRequest("请提交存档版本");
        CheckVersion(campaign, version, player);
        if (campaign.Story!.NeedsReservation)
            throw PreparationRules.Conflict(PreparationRules.ReservationBlock);
        if (campaign.Story.Book.Preparation is null)
            throw PreparationRules.Conflict("本故事书未启用整备");
        try
        {
            var updated = change(campaign, seat);
            // 物品买卖或修正可能使已有方案里的实例和携带数量失效。
            if (updated.Loadout is not null && !campaign.OwnedCards.Where(card => card.Seat == "p2")
                .SequenceEqual(updated.OwnedCards.Where(card => card.Seat == "p2")))
                updated = updated with { Loadout = null };
            campaign = Save(transaction, updated with { UpdatedAt = DateTimeOffset.UtcNow });
        }
        catch (OverflowException)
        {
            throw PreparationRules.BadRequest("数值超出范围");
        }
        transaction.Commit();
        logger.LogInformation("战役存档 {CampaignId} 座位 {Seat} 执行 {Operation}", id, seat, operation);
        return campaign;
    }

    public Campaign Join(string id, Guid? player) => Join(id, player, sideDeckOnly: false);

    public Campaign JoinSideDeck(string id, Guid? player) => Join(id, player, sideDeckOnly: true);

    private Campaign Join(string id, Guid? player, bool sideDeckOnly)
    {
        if (player is not { } participant)
            throw PreparationRules.BadRequest("请用 X-Player-Id 提交玩家 UUID");
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var campaign = Read(connection, id, transaction)
            ?? throw new CampaignException(StatusCodes.Status404NotFound, "找不到战役存档");
        if (sideDeckOnly && (campaign.Story?.Book.Preparation?.SideDeck is not { } config
            || config.Chosen.Length == config.ChooseCount))
            throw PreparationRules.Conflict("本存档不需要提前入座挑支线");
        if (campaign.Story is not { } story)
            throw PreparationRules.Conflict("本存档未启用故事书座位");
        var currentSeat = story.SeatOf(participant);
        if (currentSeat is not null && (!sideDeckOnly || currentSeat == "p2"))
            return campaign;

        var seat = !sideDeckOnly && !story.Players.ContainsKey("p1") ? "p1" : "p2";
        if (currentSeat is not null || story.Players.ContainsKey(seat))
            throw PreparationRules.Forbidden(sideDeckOnly ? "英雄方座位已绑定" : "战役座位已绑定");

        story.Players.Add(seat, participant);
        IssueCode(transaction, id, seat);
        campaign = Save(transaction, campaign with { UpdatedAt = DateTimeOffset.UtcNow });
        transaction.Commit();
        logger.LogInformation("战役存档 {CampaignId} 座位 {Seat} 执行 {Operation}", id, seat,
            sideDeckOnly ? "preparation.side-deck.join" : "campaign.join");
        return campaign;
    }

    public void Delete(string id, Guid? player, int? version)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        RequireIdle(transaction, id, player, version);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM campaigns WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public Campaign RegisterChoices(string id, SideChoicesRequest request, Guid? player)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var campaign = RequireIdle(transaction, id, player, request.Version);
        if (campaign.Story?.Book.Preparation?.SideDeck is not null)
            throw PreparationRules.Conflict("支线候选由支线牌堆决定，无需登记");
        if (campaign.Story is not { CanRegisterSideChoices: true } story)
            throw new CampaignException(StatusCodes.Status409Conflict, "当前没有可登记的支线任务");
        var (eligible, _) = (story with { SideChoices = null, AgendaSides = [] }).FlowAvailable(campaign.Tasks);
        if (request.MissionIds is null || request.MissionIds.Any(string.IsNullOrWhiteSpace))
            throw new CampaignException(StatusCodes.Status400BadRequest, "含有当前不可选的支线任务");
        // 空请求清掉筛选。非空请求即使没有交集，也保留已登记的空候选。
        var choices = request.MissionIds.Length == 0 ? null : request.MissionIds.Intersect(eligible).ToArray();
        campaign = campaign with
        {
            Story = story with { SideChoices = choices },
            UpdatedAt = DateTimeOffset.UtcNow
        };
        campaign = Save(transaction, campaign);
        transaction.Commit();
        return campaign;
    }

    public Campaign ReserveMission(string id, ChooseStoryBranch request, Guid? player)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var campaign = RequireIdle(transaction, id, player, request.Version);
        if (campaign.Story is not { NeedsReservation: true } story)
            throw PreparationRules.Conflict("关末选关已过期，请刷新战役");
        var branch = CampaignBranch.Require(campaign, request, player);
        story = request.OptionId == "skip"
            ? story.Skip(story.Step!, branch.Seat, campaign.Tasks.Length)
            : story with { Reservation = new(branch.StepId, request.OptionId["mission:".Length..]) };
        campaign = campaign with { Story = story, UpdatedAt = DateTimeOffset.UtcNow };
        // 跳过可选任务可能立刻需要选主线。所有关末选择完毕后只开一次原有整备。
        if (!story.NeedsReservation && story.Forced.Length == 0 && story.DeferredPreparation is { } round)
            campaign = PreparationRules.StartRound(campaign with { Story = story with { DeferredPreparation = null } }, round);
        campaign = Save(transaction, campaign);
        transaction.Commit();
        logger.LogInformation("战役存档 {CampaignId} 座位 {Seat} 关末选择节点 {StepId}", id, branch.Seat, branch.StepId);
        return campaign;
    }

    public Campaign SkipStep(string id, SkipStoryStepRequest request, Guid? player)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var campaign = RequireIdle(transaction, id, player, request.Version);
        PreparationRules.RequireReady(campaign);
        if (campaign.Story is not { SkippableStep: { } step } story || step.Id != request.StepId)
            throw new CampaignException(StatusCodes.Status409Conflict, "当前流程不能跳过这个节点");
        var seat = story.SkipSeat!;
        if (story.SeatOf(player) != seat)
            throw new CampaignException(StatusCodes.Status403Forbidden, "仅选择任务的座位可以跳过");
        campaign = campaign with
        {
            Story = story.Skip(step, seat, campaign.Tasks.Length),
            UpdatedAt = DateTimeOffset.UtcNow
        };
        campaign = Save(transaction, campaign);
        transaction.Commit();
        logger.LogInformation("战役存档 {CampaignId} 座位 {Seat} 执行 {Operation} 跳过节点 {StepId}", id, seat, "story.skip", step.Id);
        return campaign;
    }

    public void SetLoadoutEditing(string id, Guid? player, SetLoadoutEditing request)
    {
        if (request is not { Version: not null, Editing: { } editing })
            throw PreparationRules.BadRequest("请提交存档版本和整理状态");

        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var campaign = RequireIdle(transaction, id, player, request.Version);
        if (campaign.Story?.SeatOf(player) != "p2")
            throw PreparationRules.Forbidden("仅英雄方可以报告正在整理物品");
        if (campaign.Story.NeedsReservation)
            throw PreparationRules.Conflict(PreparationRules.ReservationBlock);
        if (!CampaignLoadout.HasFixedMission(campaign))
            throw PreparationRules.Conflict("当前没有可整理物品的固定任务");

        // 和开房使用同一个写事务。续期不改变存档版本或大厅排序。
        campaign = campaign with { LoadoutEditingUntil = editing ? DateTimeOffset.UtcNow.AddSeconds(30) : null };
        Save(transaction, campaign, incrementVersion: false);
        transaction.Commit();
        if (!editing)
            logger.LogInformation("战役存档 {CampaignId} 座位 {Seat} 执行 {Operation}", id, "p2", "preparation.loadoutEditing.clear");
    }

    public static Campaign? ForRoom(SqliteTransaction transaction, CreateRoom request, Guid? player)
    {
        if (request.CampaignId is null)
            return null;

        var campaign = RequireIdle(transaction, request.CampaignId, player, request.Version);
        PreparationRules.RequireReady(campaign);
        if (request.PackageId is not null && request.PackageId != campaign.PackageId)
            throw new CampaignException(StatusCodes.Status400BadRequest, "内容包与战役存档不一致");
        if (campaign.Story is { } story)
        {
            if (CampaignTask.IsSettled(campaign.Tasks, request.MissionId))
                throw PreparationRules.Conflict("该任务在本战役已经结算");
            var (next, chooseBy) = story.FlowAvailable(campaign.Tasks, campaign.Preparation?.SideDeck);
            if (!next.Contains(request.MissionId))
                throw new CampaignException(StatusCodes.Status409Conflict, "当前流程不能开启这个任务");
            if (story.IsAgendaSide(request.MissionId))
                chooseBy = "p2";
            if (chooseBy is not null && story.SeatOf(player) != chooseBy)
                throw new CampaignException(StatusCodes.Status403Forbidden, "请选择任务的座位开房");
            if (story.SeatOf(player) == "p1" && CampaignLoadout.EditingUntil(campaign) is not null)
                throw new CampaignException(StatusCodes.Status409Conflict, "英雄方正在整理物品，请稍后重新开始",
                    code: CampaignException.LoadoutEditing);
            var mission = story.Book.Missions.Single(mission => mission.Id == request.MissionId);
            if (request.ScenarioId is not null && request.ScenarioId != mission.ScenarioId)
                throw new CampaignException(StatusCodes.Status400BadRequest, "场景与故事书任务不一致");
        }
        return campaign;
    }

    public static Campaign Attach(SqliteTransaction transaction, Campaign campaign, RoomState room)
    {
        var story = campaign.Story is { } current ? current with
        {
            ActiveMissionId = room.MissionId,
            ActiveAgendaSide = false
        } : null;
        return Save(transaction, campaign with
        {
            ActiveRoomId = room.RoomId, Story = story, Loadout = null, LoadoutEditingUntil = null,
            UpdatedAt = room.UpdatedAt,
            LastLeftBehindCardIds = campaign.Loadout?.LeftBehindCardIds is { Length: > 0 } leftBehind ? leftBehind : null,
            TaskStart = new(campaign.Sides, campaign.OwnedCards, campaign.Preparation?.AgendaPool.ToArray())
        });
    }

    // 故事书房间绑定的存档。自由战役和已删的存档返回 null。
    public CampaignIndex? StoryForRoom(RoomState room) =>
        room.MissionId is not null && IndexForRoom(room) is { Players: not null } index ? index : null;

    private CampaignIndex? IndexForRoom(RoomState room)
    {
        if (room.CampaignId is not { } id)
            return null;
        using var connection = database.Open();
        return ReadIndex(connection, id).SingleOrDefault();
    }

    public Campaign? CampaignForRoom(RoomState room)
    {
        if (room.CampaignId is not { } id)
            return null;
        using var connection = database.Open();
        return Read(connection, id);
    }

    // 即使还没进房，也按存档绑定的座位判断。
    public bool IsActiveStorySeat(RoomState room, string seat, Guid player) =>
        StoryForRoom(room) is { } story && story.ActiveRoomId == room.RoomId && story.SeatOf(player) == seat;

    public int? CurrentVersion(RoomState room) => IndexForRoom(room)?.Version ?? room.CampaignVersion;

    public static int BindSeat(SqliteTransaction transaction, RoomState room, string seat, Guid player)
    {
        var campaign = Read(transaction.Connection!, room.CampaignId!, transaction);
        if (campaign?.Story is not { } story || campaign.ActiveRoomId != room.RoomId)
            throw new CampaignException(StatusCodes.Status409Conflict, "当前房间不能绑定座位");
        if (story.Players.ContainsKey(seat) || story.SeatOf(player) is not null)
            throw new CampaignException(StatusCodes.Status409Conflict, "座位已绑定");
        story.Players.Add(seat, player);
        IssueCode(transaction, campaign.Id, seat);
        return Save(transaction, campaign with { UpdatedAt = room.UpdatedAt }).Version;
    }

    public static void AuthorizeArchive(SqliteTransaction transaction, RoomState room, Guid? player)
    {
        if (room.MissionId is not null && Read(transaction.Connection!, room.CampaignId!, transaction) is { } campaign)
            RequireParticipant(campaign, player);
    }

    public static int ChangeAgenda(SqliteTransaction transaction, RoomState room, AgendaChange change)
    {
        var campaign = room.CampaignId is { } id ? Read(transaction.Connection!, id, transaction) : null;
        if (campaign is null || campaign.Preparation is null)
            throw PreparationRules.Conflict("此房间没有可用的战役议程");
        CheckVersion(campaign, change.Version, change.Player);
        if (campaign.ActiveRoomId != room.RoomId)
            throw PreparationRules.Conflict("战役存档的活跃房间已变更");

        var owned = change.Action switch
        {
            "reveal" => campaign.OwnedCards.Select(card => card.Id == change.Card.Id ? card with { Visibility = "all" } : card).ToArray(),
            "discard" => campaign.OwnedCards.Where(card => card.Id != change.Card.Id).ToArray(),
            _ => throw PreparationRules.Conflict("不支持的议程操作")
        };
        return Save(transaction, campaign with { OwnedCards = owned, UpdatedAt = room.UpdatedAt }).Version;
    }

    public static RoomState SyncCardEffects(SqliteTransaction transaction, RoomState room,
        IReadOnlyList<AgendaEffectChange> before, IReadOnlyList<int> previousCreditPayments,
        IReadOnlyList<OwnedCard>? restoredAgendas = null)
    {
        var after = room.Board.AgendaEffects;
        var creditPayments = room.Board.CampaignCreditPayments;
        if (before.Count == after.Count && previousCreditPayments.Count == creditPayments.Count && restoredAgendas is not { Count: > 0 })
            return room;

        var campaign = Read(transaction.Connection!, room.CampaignId!, transaction);
        if (campaign is not { Preparation: { } preparation } || campaign.ActiveRoomId != room.RoomId)
            throw PreparationRules.Conflict("战役存档的活跃房间已变更");

        var owned = campaign.OwnedCards.ToList();
        // 一段里可能先抽到议程再手动移除。先归还所有手动移除的牌，再逆推抽牌和费用。
        foreach (var card in restoredAgendas ?? [])
            if (owned.All(item => item.Id != card.Id))
                owned.Add(card);
        var story = campaign.Story!;
        var sides = campaign.Sides;
        var undoPayments = creditPayments.Count < previousCreditPayments.Count;
        var payments = undoPayments ? previousCreditPayments.Skip(creditPayments.Count)
            : creditPayments.Skip(previousCreditPayments.Count);
        foreach (var amount in payments)
            sides = PreparationRules.AddBalance(campaign, sides, "p2", "credits", null,
                undoPayments ? amount : -amount, checkFunds: !undoPayments);
        var undo = after.Count < before.Count;
        var changes = undo ? before.Skip(after.Count).Reverse() : after.Skip(before.Count);
        foreach (var change in changes)
        {
            var card = change.Card;
            var current = owned.FindIndex(item => item.Id == card.Id);
            if (change.Action is "grantInfluence" or "payInfluence")
            {
                sides = PreparationRules.AddBalance(campaign, sides, "p1", "influence", null,
                    undo ? change.Influence : -change.Influence, checkFunds: !undo && change.Influence > 0);
                continue;
            }
            if (change.Action == "draw")
            {
                if (undo)
                {
                    if (current >= 0)
                        owned.RemoveAt(current);
                    preparation.AgendaPool.Insert(0, card.CardDefId);
                    preparation.ResolvedAgendaCards.Remove(card.Id);
                    story = story.RemoveAgendaMission(card.Id);
                    continue;
                }
                if (current >= 0 || preparation.AgendaPool.FirstOrDefault() != card.CardDefId)
                    throw PreparationRules.Conflict("战役议程牌堆顶已变更");
                change.ApplyToPool(preparation.AgendaPool);
                owned.Add(card);
                var agenda = story.Package.Cards.Single(item => item.Id == card.CardDefId).Preparation;
                if (agenda is { AgendaKind: "sideMission", MissionId: { } side }
                    && !story.AgendaSides.Any(task => task.MissionId == side)
                    && !CampaignTask.IsSettled(campaign.Tasks, side))
                {
                    preparation.ResolvedAgendaCards.Add(card.Id);
                    story = story with { AgendaSides = [.. story.AgendaSides, new(side, card.Id)] };
                }
                else if (agenda is { AgendaKind: "forcedMission", MissionId: { } forced }
                    && !CampaignTask.IsSettled(campaign.Tasks, forced))
                    preparation.ResolvedAgendaCards.Add(card.Id);
                continue;
            }
            if (change.Action == "reveal")
            {
                // 已看过的牌在撤销后依然公开，只退还费用。
                if (current < 0)
                    throw PreparationRules.Conflict("议程已不在战役存档中");
                owned[current] = owned[current] with { Visibility = "all" };
                if (change.Influence > 0)
                    sides = PreparationRules.AddBalance(campaign, sides, "p1", "influence", null,
                        undo ? change.Influence : -change.Influence, checkFunds: !undo);
                continue;
            }
            if (undo)
            {
                if (current < 0)
                    owned.Add(card);
                if (change.Action == "shuffle")
                    preparation.AgendaPool.Remove(card.CardDefId);
                continue;
            }
            if (current < 0)
                throw PreparationRules.Conflict("议程已不在战役存档中");
            owned.RemoveAt(current);
            change.ApplyToPool(preparation.AgendaPool);
        }

        var saved = Save(transaction, campaign with { Story = story, OwnedCards = [.. owned], Sides = sides, UpdatedAt = room.UpdatedAt });
        return room with { CampaignVersion = saved.Version };
    }

    public static (RoomState Room, IReadOnlyList<StoryLog> Logs) Complete(SqliteTransaction transaction, RoomState room,
        CampaignSettlement? settlement, RuleHooks? hooks = null)
    {
        var campaign = Read(transaction.Connection!, room.CampaignId!, transaction);
        if (campaign is not null && settlement is not null)
            CheckVersion(campaign, settlement.Version, settlement.Player);
        if (campaign?.ActiveRoomId != room.RoomId)
            throw new CampaignException(StatusCodes.Status409Conflict, "战役存档的活跃房间已变更");

        IReadOnlyList<StoryLog> logs = [];
        var lastOrder = 0;
        if (settlement is not null && hooks is not null)
        {
            (room, logs, var removedRewards, lastOrder) = CampaignSettlementRules.Run(room, campaign, hooks);
            // 先移除任务前已有的实例，再发本次奖励。两步与房间快照一起提交。
            if (removedRewards is { Count: > 0 })
                campaign = campaign with { OwnedCards = campaign.OwnedCards.Where(card => !removedRewards.Contains(card.Id)).ToArray() };
        }

        if (settlement is not null && campaign.Story is not null
            && room.Board.Story is { Resolution: { } originalResolution } mission)
        {
            var resolved = originalResolution.ApplyEffectRoute(campaign, room.Board, mission.ResultId);
            if (!ReferenceEquals(resolved, originalResolution))
                room = room with { Board = room.Board with { Story = mission with { Resolution = resolved } } };
        }

        var abandonedStart = settlement is null ? campaign.TaskStart : null;
        var before = abandonedStart?.Sides ?? campaign.Sides;
        var after = settlement?.Sides ?? before;
        var round = default(PreparationAfter);
        var agendaSide = campaign.Story?.AgendaSides.Any(side => side.MissionId == room.MissionId) == true;
        if (campaign is { Preparation: { } preparation, Story: { } currentStory } && settlement is not null)
        {
            var resolution = room.Board.Story!.Resolution!;
            var ledger = new List<LogChange>();
            var confirmed = CampaignRewards.Confirm(campaign, settlement, resolution.RewardPreview, ledger);
            if (resolution is { NextStepId: null, Forced.Length: 0 })
                confirmed = CampaignRewards.ClaimFinalRewards(confirmed, ledger: ledger);
            // 领牌挂在原有的获得明细。收支和没有单独明细的移出留在结算行。
            var rewards = ledger.Select(change => change with { Order = lastOrder + change.Order }).ToArray();
            lastOrder += rewards.Length;
            logs = [.. logs, .. CampaignSettlementLog.Cards(rewards, confirmed, room)];
            var summary = rewards.Where(change => change.Kind != "cardMove").ToList();
            campaign = CampaignCards.SaveHeroChoices(room.Board, confirmed);
            campaign = CampaignCards.SaveHeroMarkers(room.Board, campaign);
            after = campaign.Sides;
            round = currentStory.DeferredPreparation;
            if (resolution.StepId is not null && resolution.NextStepId is not null && resolution.CampaignWinner is null)
            {
                round = currentStory.Step?.PreparationAfter;
                // 强制任务可能延后整备。先按触发节点的结局决定是否保留检索。
                if (round?.ShopSearch is { } search && !search.ResultIds.Contains(room.Board.Story.ResultId))
                    round = round with { ShopSearch = null };
            }
            var spent = resolution.CompletedAgendaCardIds.ToHashSet();
            if (currentStory.AgendaCardForMission(room.MissionId!) is { } used)
                spent.Add(used);
            if (spent.Count > 0)
            {
                foreach (var card in campaign.OwnedCards.Where(card => spent.Contains(card.Id)))
                    summary.Add(CampaignCardMoves.Move("owned", "removed", card, ++lastOrder));
                preparation.ResolvedAgendaCards.ExceptWith(spent);
                campaign = campaign with
                {
                    OwnedCards = campaign.OwnedCards.Where(card => !spent.Contains(card.Id)).ToArray(),
                    Story = campaign.Story! with
                    {
                        AgendaSides = campaign.Story.AgendaSides.Where(task => !spent.Contains(task.OwnedCardId)).ToArray()
                    }
                };
            }
            if (summary.Count > 0)
            {
                var entry = room.Log.Last();
                room.Log[^1] = entry with { Changes = [.. entry.Changes ?? [], .. summary] };
            }
            campaign = campaign with
            {
                Preparation = preparation with
                {
                    CollectedSupplies = resolution.CollectedSupplies ?? preparation.CollectedSupplies,
                    LastThreatLevel = EffectRuntime.TrackerValue(room.Board, "threat-level"),
                    PendingAgendaDraws = preparation.PendingAgendaDraws + resolution.RewardPreview.AgendaDraws,
                    PendingOptionalAgendaDraws = [.. preparation.PendingOptionalAgendaDraws,
                        .. resolution.RewardPreview.OptionalAgendaDraws ?? []]
                }
            };
        }
        if (settlement is not null)
            logs = [.. logs, .. CampaignSettlementLog.Balances(before, after, room, lastOrder)];
        var task = new CampaignTask(room.RoomId, room.ScenarioId, settlement is null ? "abandoned" : "settled",
            room.UpdatedAt, settlement?.Notes, before, after)
        {
            MissionId = room.MissionId,
            OpeningAllyUnitDefId = settlement is null ? null : room.Board.Story?.OpeningAllyUnitDefId
        };
        var story = campaign.Story is { } current ? current with { ActiveMissionId = null, ActiveAgendaSide = false } : null;
        if (settlement is null && story is not null && campaign.Preparation is { } abandoning)
        {
            foreach (var draw in room.Board.AgendaEffects.Where(change => change.Action == "draw"))
            {
                abandoning.ResolvedAgendaCards.Remove(draw.Card.Id);
                story = story.RemoveAgendaMission(draw.Card.Id);
            }
        }
        if (story is not null && settlement is not null)
        {
            var resolved = room.Board.Story?.Resolution
                ?? throw new CampaignException(StatusCodes.Status409Conflict, "任务结束后才能结算");
            // 奖励预览和任务撤销不改永久名单，确认结算时与流程推进一起入账。
            var earnedIds = story.EarnedVillains.Select(item => item.UnitDefId).ToHashSet();
            var newUnits = (resolved.RewardPreview.EarnedVillainUnitDefIds ?? []).Where(earnedIds.Add).ToArray();
            story = story with { EarnedVillains = [.. story.EarnedVillains,
                .. newUnits.Select(id => new CampaignEarnedVillain(null, 0, id))] };
            logs = [.. logs, .. story.Package.Units.Where(unit => newUnits.Contains(unit.Id))
                .Select(unit => new StoryLog("campaign.reward",
                    $"指挥官方永久取得单位「{ContentName.Display(unit.Name, unit.NameZh)}」。"))];
            task = task with
            {
                Winner = resolved.Winner, ResultId = room.Board.Story!.ResultId,
                StepId = resolved.StepId, NextStepId = resolved.NextStepId, RewardPreview = resolved.RewardPreview,
                Epilogue = resolved.Epilogue
            };
            if (story.StepId is null && resolved.NextStepId is not null)
                story = story with { PendingWinner = null, PendingEpilogue = null };
            story = story.Advance(resolved, campaign.Tasks, room.MissionId);
            story = story with { DeferredPreparation = story.NeedsReservation || resolved.Forced.Length > 0 ? round : null };
        }

        if (settlement is not null)
            campaign = CampaignSideDeck.AfterSettlement(campaign, task, story?.SeatOf(settlement.Player), agendaSide);

        campaign = campaign with
        {
            ActiveRoomId = null,
            TaskStart = null,
            Story = story,
            UpdatedAt = task.EndedAt,
            Sides = abandonedStart?.CorrectedSides ?? after,
            OwnedCards = abandonedStart?.CorrectedOwnedCards ?? abandonedStart?.OwnedCards ?? campaign.OwnedCards,
            Tasks = [.. campaign.Tasks, task]
        };
        if (abandonedStart?.AgendaPool is { } pool && campaign.Preparation is { } currentPreparation)
            campaign = campaign with { Preparation = currentPreparation with { AgendaPool = [.. pool] } };
        if (round is not null && story is { Forced.Length: 0, Finished: false, NeedsReservation: false }
            && campaign.Preparation?.Round is not { InProgress: true })
            campaign = PreparationRules.StartRound(campaign, round);
        if (settlement is null)
            campaign = RemovePlayedForcedMissions(campaign);
        room = CampaignSettlementRules.AppendLogs(room, logs);
        return (room with { CampaignVersion = Save(transaction, campaign).Version }, logs);
    }

    private static Campaign RemovePlayedForcedMissions(Campaign campaign)
    {
        if (campaign.Story is not { Forced.Length: > 0 } story)
            return campaign;
        var remaining = CampaignResolution.Unplayed(story.Forced, campaign.Tasks);
        if (remaining.Length == story.Forced.Length)
            return campaign;
        if (remaining.Length > 0)
            return campaign with { Story = story with { Forced = remaining } };

        return PreparationRules.FinishForcedQueue(campaign);
    }

    private static Campaign RequireIdle(SqliteTransaction transaction, string id, Guid? player, int? version)
    {
        var campaign = Read(transaction.Connection!, id, transaction)
            ?? throw new CampaignException(StatusCodes.Status404NotFound, "找不到战役存档");
        CheckVersion(campaign, version, player);
        if (campaign.ActiveRoomId is not null)
            throw new CampaignException(StatusCodes.Status409Conflict, "战役已有进行中的任务房间");
        return campaign;
    }

    public static void CheckVersion(Campaign campaign, int? version, Guid? player)
    {
        RequireParticipant(campaign, player);
        if (version is not null && version != campaign.Version)
            throw new CampaignException(StatusCodes.Status409Conflict, "战役存档已更新，请核对最新资料",
                CampaignView.Create(campaign, player));
    }

    private static void RequireParticipant(Campaign campaign, Guid? player)
    {
        if (campaign.Story is { } story && story.SeatOf(player) is null)
            throw new CampaignException(StatusCodes.Status403Forbidden, "仅存档参与者可访问");
    }

    internal static Campaign? Read(SqliteConnection connection, string id, SqliteTransaction? transaction = null)
    {
        // 存档里会变的只有几 KB，其余十几 MB 是建档时的内容包快照。快照不会再变，解析过就不再读那一段。
        var package = CampaignPackages.Find(id);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = package is null
            ? "SELECT document FROM campaigns WHERE id = $id"
            : "SELECT json_remove(document, '$.story.package') FROM campaigns WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        if (command.ExecuteScalar() is not string document)
            return null;
        var campaign = JsonSerializer.Deserialize<Campaign>(document, Database.Json)!;
        if (campaign.Story is not { } story)
            return campaign;
        if (package is not null)
            return campaign with { Story = story with { Package = package } };
        CampaignPackages.Remember(id, story.Package);
        return campaign;
    }

    private static Campaign Save(SqliteTransaction transaction, Campaign campaign, bool incrementVersion = true)
    {
        if (incrementVersion)
            campaign = campaign with { Version = checked(campaign.Version + 1) };
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        // 快照沿用库里那份，写回同一个位置，存档内容和整份重写一样。
        command.CommandText = campaign.Story is null
            ? "UPDATE campaigns SET updated_at = $updatedAt, document = $document WHERE id = $id"
            : """
                UPDATE campaigns SET updated_at = $updatedAt,
                    document = json_set($document, '$.story.package', json_extract(document, '$.story.package'))
                WHERE id = $id
                """;
        BindCampaign(command, campaign.Story is null ? campaign
            : campaign with { Story = campaign.Story with { Package = null! } });
        command.ExecuteNonQuery();
        SaveIndex(transaction.Connection!, campaign, transaction);
        return campaign;
    }

    internal static List<CampaignIndex> ReadIndex(SqliteConnection connection, string? id = null,
        string[]? activeIds = null)
    {
        var rows = new List<(string Id, CampaignIndex? Index)>();
        using (var command = connection.CreateCommand())
        {
            // document 是最后一列，只取前两列时不会读到它的内容。
            command.CommandText = $"""
                SELECT campaigns.id, campaign_index.document
                FROM campaigns LEFT JOIN campaign_index
                    ON campaign_index.id = campaigns.id AND campaign_index.updated_at = campaigns.updated_at
                {(activeIds is not null ? "WHERE campaigns.id IN (SELECT value FROM json_each($ids))"
                    : id is null ? "" : "WHERE campaigns.id = $id")}
                ORDER BY campaigns.updated_at DESC, campaigns.id
                """;
            if (activeIds is not null)
                command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(activeIds));
            else if (id is not null)
                command.Parameters.AddWithValue("$id", id);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null
                    : JsonSerializer.Deserialize<CampaignIndex>(reader.GetString(1), Database.Json)));
        }

        // 旧存档第一次读到时补上，之后不再读整份。
        var result = new List<CampaignIndex>();
        foreach (var (campaignId, index) in rows)
        {
            if (index is not null)
                result.Add(index);
            else
            {
                // 换席不改 updated_at，不能让并发补索引把旧编号写回来。
                using var transaction = connection.BeginTransaction();
                if (Read(connection, campaignId, transaction) is { } campaign)
                    result.Add(SaveIndex(connection, campaign, transaction));
                transaction.Commit();
            }
        }
        return result;
    }

    private static CampaignIndex SaveIndex(SqliteConnection connection, Campaign campaign, SqliteTransaction? transaction = null)
    {
        var index = CampaignIndex.From(campaign);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO campaign_index (id, updated_at, document)
            SELECT id, $updatedAt, $document FROM campaigns WHERE id = $id
            ON CONFLICT (id) DO UPDATE SET updated_at = excluded.updated_at, document = excluded.document
            """;
        command.Parameters.AddWithValue("$id", campaign.Id);
        command.Parameters.AddWithValue("$updatedAt", campaign.UpdatedAt);
        command.Parameters.AddWithValue("$document", JsonSerializer.Serialize(index, Database.Json));
        command.ExecuteNonQuery();
        return index;
    }

    private static void BindCampaign(SqliteCommand command, Campaign campaign)
    {
        command.Parameters.AddWithValue("$id", campaign.Id);
        command.Parameters.AddWithValue("$updatedAt", campaign.UpdatedAt);
        command.Parameters.AddWithValue("$document", JsonSerializer.Serialize(campaign, Database.Json));
    }

    private static void Validate(string? name, CampaignSides? sides)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new CampaignException(StatusCodes.Status400BadRequest, "请填写战役名称");
        if (!CampaignValidation.ValidSides(sides))
            throw new CampaignException(StatusCodes.Status400BadRequest, "请填写双方有效的数值和物品");
    }
}
