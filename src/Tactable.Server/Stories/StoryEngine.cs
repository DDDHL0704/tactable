using System.Text.Json;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine(RoomState room, BoardState board, long seq, Func<Campaign?>? loadCampaign = null)
{
    private readonly MissionScript script = room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId).Script!;
    private readonly StoryState state = board.Story!;
    private StoryMapStage CurrentStage => script.FindMapStage(state.MapStageId, room.Package.Maps.Single(map =>
        map.Id == room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId).MapId))!;
    private StoryRegion[] Regions => CurrentStage.Regions ?? [];
    private StoryDoor[] Doors => CurrentStage.Doors ?? [];
    private readonly List<StoryLog> logs = [];
    private readonly HashSet<string> opened = [];
    private readonly Dictionary<string, string?> flipped = [];
    private BoardState? before;
    private string? interacted;
    private string? interactionSeat;

    public IReadOnlyList<StoryLog> Logs => logs;

    public static RoomState Initialize(RoomState room, Campaign campaign)
    {
        var flow = campaign.Story!;
        var board = room.Board with
        {
            Story = new(flow.StorybookId, room.MissionId!, campaign.Tasks.Count(task => task.Status == "settled") + 1)
        };
        room = room with { Board = board };
        if (!campaign.Tasks.Any(task => task.Status == "settled"))
            board.Story!.Opening = flow.Book.Opening?.Text;
        CampaignCards.Initialize(board, campaign);
        var engine = new StoryEngine(room, board, 0, () => campaign);
        engine.Setup(campaign);
        var log = engine.Logs.TakeLast(200).Select(entry => new LogEntry(0, room.UpdatedAt, null, entry.Text, false)
        {
            Audience = entry.Audience
        }).ToList();
        return room with { Log = log, InitialStoryLogs = engine.Logs.ToArray() };
    }

    private void Setup(Campaign campaign)
    {
        var story = campaign.Story!;
        var scenario = room.Package.Scenarios.Single(item => item.Id == room.ScenarioId);
        DoorObjects.Initialize(board, Doors);
        board.Tokens.Clear();
        foreach (var token in scenario.Tokens)
            PlaceToken(token.Ref, token.DefId, token.X, token.Y, token.FaceUp ?? true, token.Audience, token.Attackable);
        state.Objectives.AddRange(script.Objectives);
        foreach (var region in Regions)
        {
            if (region.Deployment?.Active == true)
                state.ActiveRegions.Add(region.Id);
        }

        if (script.Setup is { } setup)
        {
            board.Round = setup.Round ?? board.Round;
            foreach (var tracker in setup.Trackers ?? [])
            {
                board.Trackers.RemoveAll(item => item.Id == tracker.Id);
                var entry = new TrackerView(tracker.Id, ContentName.Display(tracker.Name, tracker.NameZh), tracker.Owner, tracker.Value);
                board.Trackers.Add(ModePreset.WithTrackerValue(entry, entry.Value));
            }
            foreach (var group in setup.Groups.Where(group => !group.Reserve))
                logs.Add(Deploy(group.Ref));
        }

        var level = story.Forced.FirstOrDefault()?.ThreatLevel ?? story.Step?.ThreatLevel;
        if (level is { } threatLevel)
            SetTracker("threat-level", threatLevel, false);
        var heroCells = Regions.Where(region => region.Deployment?.Seat == "p2" && state.ActiveRegions.Contains(region.Id))
            .SelectMany(region => region.Cells).ToArray();
        if (heroCells.Length == 0)
            heroCells = scenario.Zones.Where(zone => zone.Seat == "p2").SelectMany(zone => zone.Cells).ToArray();
        var modifiers = (from owned in campaign.OwnedCards
                         join card in room.Package.Cards on owned.CardDefId equals card.Id
                         where owned.HeroId is not null && card.Preparation?.HeroMods is not null
                         select (owned.HeroId, Mods: card.Preparation!.HeroMods!)).ToLookup(item => item.HeroId, item => item.Mods);
        var rotating = false;
        foreach (var hero in story.Heroes)
        {
            var mods = modifiers[hero.Id];
            var name = ContentName.Display(hero.Name, hero.NameZh);
            var group = BoardActions.AddGroup(board, room.Package.Units.Single(unit => unit.Id == hero.UnitDefId), "p2",
                name, mods.Sum(mod => mod.Health ?? 0), mods.Any(mod => mod.Activation == "extra") ? 2 : 1);
            rotating |= mods.Any(mod => mod.Activation == "rotatingExtra");
            state.HeroGroups.Add(group.Id);
            if (story.Book.Preparation?.Supply is not null)
                board.Groups[^1] = group with { HeroId = hero.Id };
            state.HeroIdsByGroup.Add(group.Id, hero.Id);
            logs.Add(PlaceGroup(group, heroCells, "英雄方部署区"));
        }

        if (rotating)
        {
            var index = board.Groups.FindIndex(group => state.HeroGroups.Contains(group.Id) && group.ActivationTokens == 1);
            if (index >= 0)
            {
                var group = board.Groups[index];
                board.Groups[index] = group.WithActivations(2, 0);
                state.RotatingExtraGroupId = group.Id;
            }
        }

        RunActions(script.Setup?.Actions, null, logs);
        Check(RuleTiming.RoundStart);
    }

    public static StoryEventDef[] Pending(RoomState room) => new StoryEngine(room, room.Board, room.Seq).Pending().ToArray();

    public bool ReadyHeroCards(string groupId)
    {
        if (!state.HeroGroups.Contains(groupId))
            return false;

        var heroId = state.HeroIdsByGroup.GetValueOrDefault(groupId);
        if (heroId is null && loadCampaign?.Invoke()?.Story is { } story)
        {
            // 旧快照依开局英雄名单顺序保存英雄组 ID。
            var index = Array.IndexOf(state.HeroGroups.ToArray(), groupId);
            heroId = story.Heroes.ElementAtOrDefault(index)?.Id;
        }

        var zone = board.Zones.Find(zone => zone.Id == $"p2-hero-{heroId}");
        return zone is not null && ModePreset.ReadyCards(zone);
    }

    public string StartStatus()
    {
        Check(RuleTiming.RoundStatus);
        if (state.ResultId is not null)
            return $"结束第 {board.Round} 回合";

        ClearSignals();
        var text = ModePreset.StartStatus(board);
        Check();
        return text;
    }

    public string FinishStatus()
    {
        Check(RuleTiming.RoundEnd);
        if (state.ResultId is not null)
            return "部署和增援完成";

        var text = ModePreset.AdvanceCampaignRound(board);
        ClearSignals();
        Check(RuleTiming.RoundStart);
        return text;
    }

    private void ClearSignals()
    {
        opened.Clear();
        firstOpenCounts.Clear();
        flipped.Clear();
        before = null;
    }

    public void AfterOperation(BoardState previous, string? seat, string? tokenId = null, string? reason = null, string? destroyedDoor = null)
    {
        before = previous;
        if (destroyedDoor is not null)
            Opened(destroyedDoor);
        foreach (var edge in board.Map.Edges.Where(edge => edge.Kind == "door" && edge.Open
            && !Doors.Any(door => door.EdgeIds.Contains(edge.Id))))
        {
            if (previous.Map.Edges.Any(old => old.Id == edge.Id && !old.Open))
                Opened(edge.Id);
        }
        // 自动布置放不下时，指挥官可以手动部署。首个棋子进场后整组公开。
        foreach (var figure in board.Figures.Where(IsDeployed))
            state.UnrevealedReserveGroups.Remove(figure.GroupId);
        foreach (var door in Doors)
        {
            if (DoorOpen(door, board) && !DoorOpen(door, previous))
                Opened(door.Id);
        }
        foreach (var token in previous.Tokens)
        {
            var current = board.Tokens.Find(item => item.Id == token.Id);
            if (current is null)
                RecordRemoval(token.Id, token.Id == tokenId ? reason ?? "removed" : "removed", seat);
            else if (current.FaceUp != token.FaceUp)
                flipped[token.Id] = seat;
        }
        Check();
    }

    public string Interact(string tokenId, string figureId, string seat)
    {
        var token = StoryVisibility.RequireToken(board, tokenId, seat);
        var figure = board.Figures.Find(item => item.Id == figureId && item.Owner == seat)
            ?? throw new OperationError("找不到本座位的棋子");
        interacted = tokenId;
        interactionSeat = seat;
        var label = token.FaceUp ? token.Label : "暗面标记";
        Check();
        return $"{figure.Label} 与 {label} 互动";
    }

    public string ClaimSupplyCrate(string tokenId, string figureId, string seat)
    {
        if (seat != "p2")
            throw new OperationError("仅英雄方可领取补给箱");
        if (!board.Zones.Any(zone => zone.Id == CampaignSupply.ZoneId))
            throw new OperationError("此任务未配置补给牌堆");
        var token = StoryVisibility.RequireToken(board, tokenId, seat);
        if (!CampaignSupply.IsCrate(room.Package, token))
            throw new OperationError("请选择补给箱");
        var figure = board.Figures.Find(item => item.Id == figureId && item.Owner == seat && IsDeployed(item));
        var group = board.Groups.Find(item => item.Id == figure?.GroupId);
        if (group?.HeroId is not { } heroId)
            throw new OperationError("请选择在场的英雄");

        var card = CampaignSupply.Draw(board, heroId);
        board.Tokens.Remove(token);
        board.ClaimedSupplyCrates++;
        interacted = tokenId;
        interactionSeat = seat;
        AfterOperation(room.Board, seat, tokenId, "claimed");
        var definition = room.Package.Cards.Single(item => item.Id == card.DefId);
        return $"{group.Label} 领取补给箱，抽到「{ContentName.Display(definition.Name, definition.NameZh)}」";
    }

    public string ToggleDoor(string id)
    {
        var door = Doors.FirstOrDefault(item => item.Id == id && DoorExists(item, board))
            ?? throw new OperationError("找不到门");
        var open = DoorOpen(door, board);
        if (!open && board.DoorObjects.GetValueOrDefault(id)?.Locked == true)
            throw new OperationError("门已锁");
        var entry = SetDoor(id, open ? "closed" : "open");
        Check();
        return entry.Text;
    }

    public IEnumerable<StoryEventDef> Pending() => script.Events.Where(item =>
        state.ResultId is null && item.Mode == "manual" && CanRun(item) && (state.Queued.Contains(item.Id) || Matches(item.When, null, manual: true)));

    public void Trigger(string id, JsonElement mapMoves)
    {
        var item = Pending().FirstOrDefault(item => item.Id == id && Matches(item.When, null, manual: true)) ?? throw new OperationError("没有可触发的事件");
        if (mapMoves.ValueKind != JsonValueKind.Undefined && item.Actions is not [{ Type: "map.switch" }, ..])
            throw new OperationError("只有换图事件可指定落点");
        RunEvent(item, mapMoves);
        Check();
    }

    public void End(string id)
    {
        var result = script.Results.FirstOrDefault(result => result.Id == id) ?? throw new OperationError("找不到任务结果");
        var entry = EndMission(result);
        logs.Add(entry);
    }

    private void Check(string? timing = null)
    {
        while (state.ResultId is null && !CheckResult(timing))
        {
            var match = script.Events.FirstOrDefault(item => item.Mode != "manual" && CanRun(item)
                && Matches(item.When, timing) && (!Matches(item.When, null, includeSignals: false) || !state.Matched.Contains(item.Id)));
            if (match is null)
                break;

            // 保留已有的持续匹配，让同批新满足的其他事件也能依次触发。
            state.Matched.IntersectWith(PersistentMatches());
            RunEvent(match);
        }

        state.Matched = PersistentMatches();
    }

    private bool CheckResult(string? timing)
    {
        if (state.ResultId is null && script.Results.FirstOrDefault(result =>
                result.Mode != "manual" && Matches(result.When, timing)) is { } result)
            logs.Add(EndMission(result));
        return state.ResultId is not null;
    }

    private bool TriggeredThisBatch(string id) => state.Events.Any(entry => entry.Seq == seq && entry.Id == id);

    private HashSet<string> PersistentMatches() => script.Events
        .Where(item => Matches(item.When, null, includeSignals: false)).Select(item => item.Id).ToHashSet();

    private bool CanRun(StoryEventDef item) => !TriggeredThisBatch(item.Id) && !state.Skipped.Contains(item.Id)
        && (!state.LastTriggered.TryGetValue(item.Id, out var round) || item.Repeat == "eachMatch"
            || item.Repeat == "perRound" && round != board.Round);

    private void RunEvent(StoryEventDef item, JsonElement mapMoves = default)
    {
        state.Queued.Remove(item.Id);
        state.LastTriggered[item.Id] = board.Round;
        var details = new List<StoryLog>();
        state.Events.Add(new(item.Id, seq, details));
        logs.Add(new("event", $"触发剧情「{ContentName.Display(item.Name, item.NameZh)}」", item.Audience));
        RunActions(item.Actions, item.Audience, details, mapMoves);
    }

    private void RunActions(StoryAction[]? actions, string? audience, List<StoryLog> details,
        JsonElement mapMoves = default)
    {
        foreach (var action in actions ?? [])
        {
            if (state.ResultId is not null)
                break;
            var entry = Apply(action, mapMoves);
            // 当前地图和换图日志同时公开。事件正文和其他动作仍按受众投影。
            if (action.Type != "map.switch")
                entry = entry with { Audience = StoryVisibility.Intersect(entry.Audience, audience) };
            logs.Add(entry);
            if (!ReferenceEquals(details, logs))
                details.Add(entry);
        }
    }

    public CampaignResolution Resolve(string resultId) => Resolve(script.Results.Single(result => result.Id == resultId));

    private CampaignResolution Resolve(StoryResultDef result)
    {
        var active = loadCampaign?.Invoke() ?? throw new OperationError("找不到任务存档");
        return CampaignResolution.Build(active, board, result, rewards =>
            (rewards ?? []).Where(reward => reward.When is null || Matches(reward.When, timing: null)));
    }

    private StoryLog EndMission(StoryResultDef result)
    {
        state.ResultId = result.Id;
        state.Resolution = Resolve(result);
        var winner = result.Winner is null ? "共同结局" : $"{room.Seats[result.Winner].Label}获胜";
        return new("mission.end", $"任务结束，{winner}");
    }
}
