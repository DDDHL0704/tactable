using Tactable.Geometry;
using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal static class StoryVisibility
{
    public static bool Allows(string? audience, string? seat) => audience switch
    {
        "none" => false,
        "only:p1" => seat == "p1",
        "only:p2" => seat == "p2",
        _ => audience is null or "all" || seat == "p1" || seat == audience
    };

    // 暗牌只对该座位公开。剧本主持人权限不跨过暗牌的可见范围。
    internal static string Only(string seat) => $"only:{seat}";

    // 事件写了只给一方看时，选择和效果也归这一方。
    internal static string? SeatOf(string? audience) => audience switch
    {
        "p1" or "only:p1" => "p1",
        "p2" or "only:p2" => "p2",
        _ => null
    };

    public static string? Intersect(string? first, string? second)
    {
        if (first is null or "all")
            return second;
        if (second is null or "all" || first == second)
            return first;
        if (first == "none" || second == "none")
            return "none";
        if (first is "only:p1" or "only:p2")
            return Allows(second, first[5..]) ? first : "none";
        if (second is "only:p1" or "only:p2")
            return Allows(first, second[5..]) ? second : "none";
        return "p1";
    }

    // 标题本身也会透露内容。英雄方只收到有正文、有本方待选、或至少有一条看得见的动作的事件。
    // 明写给英雄方看的事件照发。剧本由指挥官方主持，指挥官方照常看到触发记录。
    internal static StoryEventView[] VisibleEvents(StoryState story, Dictionary<string, StoryEventDef> definitions, string? seat) =>
        story.Events.Where(item => CanSeeEvent(definitions[item.Id], item.Actions, seat)).Select(item =>
        {
            var definition = definitions[item.Id];
            return new StoryEventView(item.Id, item.Seq, new(definition.Name, definition.NameZh), definition.Story,
                item.Actions.Where(action => Allows(action.Audience, seat))
                    .Select(action => seat == "p1" ? action.CommanderText ?? action.Text : action.Text).ToArray())
                { OnlySeat = definition.Audience switch { "p1" or "only:p1" => "p1", "only:p2" => "p2", _ => null } };
        }).ToArray();

    public static bool CanSeeEvent(StoryEventDef definition, IReadOnlyCollection<StoryLog> actions, string? seat) =>
        Allows(definition.Audience, seat) && (seat == "p1" || definition.Audience is "p2" or "only:p2"
            || definition.Story is not null || definition.Choice is { } choice && choice.Seat == seat
            || actions.Any(action => Allows(action.Audience, seat)));

    // 剧本里写了归属的计数器是那一方的私下记录。公开的计数器不写归属，预设的威胁和胜利分照发。
    // 标了内部用的，两边都不发。
    public static bool CanSeeTracker(RoomState room, TrackerView tracker, string? seat) =>
        !tracker.Hidden && (tracker.Owner is null || Allows(tracker.Owner, seat) || room.Board.Story is null
        || ModePreset.IsPresetTracker(tracker.Id)
        || room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId).Script!.Setup?.Trackers?
            .Any(item => item.Id == tracker.Id) != true);

    // 归属决定谁付款。公开计数器的扣款双方可见，私有费用只向归属席报数。
    public static string? PaymentAudience(RoomState room, TrackerView tracker) =>
        CanSeeTracker(room, tracker, null) ? null : tracker.Hidden ? "none" : Only(tracker.Owner!);

    public static bool CanSeeToken(StoryState story, string tokenId, string? seat) =>
        Allows(story.Tokens.GetValueOrDefault(tokenId)?.Audience, seat);

    public static bool CanSeeTokenFace(StoryState story, TokenView token, string? seat) =>
        token.FaceUp || (seat switch
        {
            "p1" => story.Tokens.GetValueOrDefault(token.Id)?.RevealOnAttackOrDamage != true,
            "p2" => story.Tokens.GetValueOrDefault(token.Id)?.FaceKnownToHeroes == true,
            _ => false
        });

    public static bool CanSeeGroup(BoardState board, string groupId, string? seat) =>
        seat == "p1" || board.Story?.UnrevealedReserveGroups.ContainsKey(groupId) != true;

    public static bool CanSeeFigure(BoardState board, string figureId, string? seat) =>
        seat == "p1" || board.Story?.UnrevealedReserveGroups.Values.Any(ids => ids.Contains(figureId)) != true;

    public static bool CanSeeRoll(BoardState board, RollView roll, string? seat) =>
        Allows(roll.TargetAudience, seat)
        && (roll.AttackerFigureId is null || CanSeeFigure(board, roll.AttackerFigureId, seat))
        && (roll.TargetFigureId is null || CanSeeFigure(board, roll.TargetFigureId, seat));

    public static TokenView RequireToken(BoardState board, string tokenId, string seat)
    {
        var token = board.Tokens.Find(token => token.Id == tokenId);
        if (token is null || !CanSeeToken(board.Story!, tokenId, seat))
            throw new OperationError("找不到标记物");
        return token;
    }

    // 摘要和续答共用批号。私有文字不参与投影，公开的结果每批至多补一行。
    private static IEnumerable<LogEntry> VisibleLines(RoomState room, List<LogEntry> log, string? seat)
    {
        for (var start = 0; start < log.Count;)
        {
            var first = log[start];
            var end = start;
            var trigger = -1;
            var story = false;
            List<LogChange>? extra = null;
            while (end < log.Count && log[end].BatchId == first.BatchId && log[end].Seq == first.Seq
                && log[end].Undone == first.Undone)
            {
                var entry = log[end++];
                story |= entry.Kind == "story.trigger";
                if (Allows(entry.Audience, seat))
                {
                    if (entry.Kind == "story.trigger" && trigger < 0)
                        trigger = end - 1;
                    continue;
                }
                if (entry.Changes is null)
                    continue;
                foreach (var change in entry.Changes)
                    if (PublicResult(room, change, seat) is { } result)
                        (extra ??= []).Add(result);
            }
            for (; start < end; start++)
            {
                var entry = log[start];
                if (Allows(entry.Audience, seat))
                    yield return start == trigger && extra is not null
                        ? entry with { Changes = [.. entry.Changes ?? [], .. extra] } : entry;
            }
            if (extra is not null && trigger < 0)
                yield return new LogEntry(first.Seq, first.At, null, story ? "任务效果生效" : "效果生效", first.Undone)
                    { BatchId = first.BatchId, Changes = [.. extra] };
        }
    }

    private static LogChange? PublicResult(RoomState room, LogChange c, string? seat)
    {
        if (!Allows(c.Audience, seat))
            return null;
        var board = room.Board;
        if (c.Kind == "cardMove" && c.Event is null && c.Amount > 0
            && board.Zones.Find(z => z.Id == c.FromZoneId) is { Kind: "deck", Owner: not null } deck
            && board.Zones.Find(z => z.Id == c.ToZoneId) is { Kind: "hand" } hand && deck.Owner == hand.Owner)
            return new("cardMove", Amount: c.Amount, Order: c.Order) { FromZoneId = deck.Id, ToZoneId = hand.Id };

        var visible = c.Kind switch
        {
            "damage" or "heal" or "strain" or "condition.add" or "condition.remove" or "wound" or "defeat"
                when c.FigureId is { } id => CanSeeFigure(board, id, seat),
            "damage" or "token.remove" or "token.destroy" when c.TokenId is { } id =>
                c.FaceAudience is not null && Allows(c.FaceAudience, seat)
                && (board.Story is not { } story || CanSeeToken(story, id, seat)),
            "damage" or "door.destroy" when c.DoorId is { } id =>
                DoorObjects.Groups(room, board).Any(d => d.Id == id)
                || board.Map.Edges.Any(edge => edge.Id == id && edge.Kind == "door"),
            _ => false
        };
        if (!visible)
            return null;
        // 只重建结果，不能连带公开施加者、路径、能力名或私有伤害来路。
        var cause = c.Kind == "damage" && Allows(c.SourceAudience, seat) && c.Reason is not ("ability" or "rule");
        return new(c.Kind, c.FigureId, c.TokenId, c.DoorId, c.Amount,
            c.Kind != "damage" || cause ? c.ConditionId : null, Order: c.Order) { Reason = cause ? c.Reason : null };
    }

    public static IReadOnlyList<LogEntry> Log(RoomState room, string? seat, HashSet<string> visibleRolls)
    {
        var reported = new HashSet<(string?, int)>();
        var log = room.Log;
        // 开箱席先看到触发待选的牌。只改本次投影，真实去向仍等响应结束再写回原条目。
        if (seat == "p2" && room.PendingBatch is { PendingSupplies.Count: > 0 } pending)
        {
            log = [.. room.Log];
            CampaignSupply.AttachClaims(log, pending.Id, pending.PendingSupplies);
        }
        var visible = VisibleLines(room, log, seat).Select(entry =>
        {
            var roll = entry.RollId is { } id && visibleRolls.Contains(id) ? id : null;
            var movement = entry.Movement is { } move && CanSeeFigure(room.Board, move.FigureId, seat) ? move : null;
            var changes = LogChange.ForSeat(entry.Changes, seat);
            if (seat == "p1" && entry.CommanderSummary is { } privateSummary)
                entry = entry with { Summary = privateSummary };
            var summary = BattleReport.ForSeat(entry, changes, movement, reported);
            return entry with
            {
                Text = seat == "p1" ? entry.CommanderText ?? entry.Text : entry.Text,
                CommanderText = null,
                CommanderSummary = null,
                Audience = null,
                Changes = changes,
                Summary = summary,
                ResultOrder = null,
                Prompt = null,
                RollId = roll,
                Movement = movement,
                Order = roll is null && movement is null ? null : entry.Order
            };
        }).ToArray();

        // 只给本席留下的项重新排号。摘要仍在最前面，缺号不会暴露私有变化。
        foreach (var batch in Enumerable.Range(0, visible.Length)
            .Where(i => visible[i].Order.HasValue || visible[i].Changes is not null)
            .GroupBy(i => visible[i].BatchId))
        {
            var next = 0;
            (int Line, int Index)? stack = null;
            HashSet<int>? merged = null;
            foreach (var (order, line, index) in batch.SelectMany(Items).OrderBy(item => item.Order))
            {
                // 同一条里连续的暗牌只报合计。先过滤再合并，不能从分组看出中间有私有动作。
                if (index is int i && visible[line].Changes![i] is { Kind: "cardMove", CardId: null, Event: null } back)
                {
                    if (stack is { } top && top.Line == line && visible[line].Changes![top.Index] is { } first
                        && first.FromZoneId == back.FromZoneId && first.ToZoneId == back.ToZoneId)
                    {
                        visible[line].Changes![top.Index] = first with { Amount = first.Amount + back.Amount };
                        visible[line].Changes![i] = back with { Order = null };
                        (merged ??= []).Add(line);
                        continue;
                    }
                    stack = (line, i);
                }
                else
                    stack = null;
                ++next;
                if (order == next)
                    continue;
                if (index is null)
                    visible[line] = visible[line] with { Order = next };
                else
                {
                    var changes = visible[line].Changes!;
                    changes[index.Value] = changes[index.Value] with { Order = next };
                }
            }
            if (merged is not null)
                foreach (var line in merged)
                    visible[line] = visible[line] with
                    {
                        Changes = visible[line].Changes!.Where(c => c.Kind != "cardMove" || c.Order.HasValue).ToArray()
                    };
        }
        return visible;

        IEnumerable<(int Order, int Line, int? Index)> Items(int line)
        {
            if (visible[line].Order is int order)
                yield return (order, line, null);
            if (visible[line].Changes is { } changes)
                for (var i = 0; i < changes.Length; i++)
                    if (changes[i].Order is int n)
                        yield return (n, line, i);
        }
    }

    private static StoryPending PendingView(BoardState board, StoryState story, StoryEventDef item)
    {
        var pending = new StoryPending(item.Id, new(item.Name, item.NameZh), item.Hint!);
        if (item.Actions is not [{ Type: "map.switch", TokenLandings.Count: > 0 } transition, ..])
            return pending;

        var landings = new Dictionary<string, Cell>();
        foreach (var token in board.Tokens)
        {
            if (CanSeeToken(story, token.Id, "p1")
                && StoryEngine.ScriptedTokenLanding(story, transition, token.Id) is { } landing)
                landings.Add(token.Id, new(landing[0], landing[1]));
        }
        return landings.Count == 0 ? pending : pending with { TokenLandings = landings };
    }

    public static StoryView? View(RoomState room, string? seat)
    {
        if (room.Board.Story is not { } story)
            return null;
        var scenario = room.Package.Scenarios.Single(item => item.Id == room.ScenarioId);
        var script = scenario.Script!;
        string[]? RosterExclusions()
        {
            var excluded = seat is null ? null : script.RosterExclusions?.GetValueOrDefault(seat);
            if (seat != "p1")
                return excluded;
            if (story.IgnoreOpenDeploymentRosterExclusions)
                excluded = null;
            if (story.UnearnedUniqueUnits is not { Count: > 0 } && story.SetAsideAllies.Count == 0
                && script.OpenDeploymentExcludedTags is null
                && script.OpenDeploymentExcludedFactions is null)
                return excluded;

            var ids = (excluded ?? []).Concat(story.UnearnedUniqueUnits ?? []).Concat(room.Package.Units.Where(unit => unit.Side is null or "p1"
                && (unit.Mode is null || unit.Mode == room.Mode)
                && StoryEngine.ExcludedByOpenDeploymentRules(unit, script, story)).Select(unit => unit.Id))
                .Distinct().ToArray();
            return ids.Length > 0 ? ids : null;
        }

        var definitions = script.Events.ToDictionary(item => item.Id);
        var events = VisibleEvents(story, definitions, seat);
        var objectives = story.Objectives.Where(objective => Allows(objective.Audience ?? objective.Seat, seat)).ToArray();
        var engine = new StoryEngine(room, room.Board, room.Seq);
        var counts = objectives.ToDictionary(o => o.Id, _ => new List<ObjectiveCount>());
        var (limit, progress) = engine.VisibleGoals(seat, objectives, events, counts);
        var woundedEnding = engine.HasWoundedEnding(objectives);
        static Objective WithoutHints(Objective o) => o with
        {
            PublicCounts = null, InteractionIds = null, TokenRefs = null, DoorIds = null, Finishes = null,
            ProgressKinds = o.ProgressKinds?.Where(k => k is not ("nearby" or "inside")).ToArray() is { Length: > 0 } kinds
                ? kinds : null
        };
        static StoryAction[]? WithoutLinks(StoryAction[]? actions) => actions?.Select(a =>
            a.Objective is null ? a : a with { Objective = WithoutHints(a.Objective) }).ToArray();
        var goalViews = objectives.Select(o => engine.ObjectiveViewFor(o, counts[o.Id])).ToArray();
        var result = script.Results.FirstOrDefault(result => result.Id == story.ResultId);
        var stage = StoryDeploymentCells.CurrentStage(room, room.Board)!;
        return new(story.StorybookId, story.MissionId, story.MissionNo, script.Briefing, goalViews, events, DoorObjects.Groups(room, room.Board).Where(door => !DoorObjects.Replaced(room.Board, door)).Select(door => DoorObjects.View(room.Board, door)).ToArray())
        {
            MapStageId = script.MapStages is { Length: > 0 } ? story.MapStageId : null,
            Opening = story.Opening,
            SupplyCrates = room.Board.ClaimedSupplyCrates > 0 || room.Board.OpenedSupplies.Count > 0
                ? new(room.Board.ClaimedSupplyCrates, room.Board.SupplyCratesByHero, room.Board.OpenedSupplies) : null,
            DoorPlacement = script.DoorPlacement is not null
                ? engine.DoorPlacementView(seat) : null,
            Result = result is null ? null : new(result.Id, result.Winner, result.Story,
                story.Resolution?.Epilogue, story.Resolution?.After, story.Resolution?.RewardPreview.ForSeat(seat)) { Reason = story.ResultReason, ReasonText = story.ResultReasonText },
            HasAllHeroesWoundedEnding = woundedEnding,
            ProtectedFigureId = engine.ProtectedFigure()?.Id,
            RoundLimit = limit,
            Progress = progress,
            Script = seat == "p1" ? script with
            {
                Objectives = script.Objectives.Select(WithoutHints).ToArray(),
                Events = script.Events.Select(e => e with { Actions = WithoutLinks(e.Actions) }).ToArray(),
                Setup = script.Setup is null ? null : script.Setup with { Actions = WithoutLinks(script.Setup.Actions) },
                Tokens = scenario.Tokens.Where(t => t.Ref is not null).Select(t =>
                {
                    var def = room.Package.Tokens.First(item => item.Id == t.DefId);
                    return new StoryScriptToken(t.Ref!, t.DefId, t.Name ?? def.Name,
                        t.NameZh ?? (t.Name is null ? def.NameZh : null));
                }).ToArray()
            } : null,
            Pending = seat == "p1" ? StoryEngine.Pending(room)
                .Select(item => PendingView(room.Board, story, item)).ToArray() : null,
            RevealedEvents = story.EarlyRevealedEvents.Count == 0 ? null : story.EarlyRevealedEvents.Select(item =>
            {
                var definition = definitions[item.Key];
                return new StoryRevealedEventView(item.Key, item.Value, new(definition.Name, definition.NameZh),
                    definition.EarlyReveal!);
            }).ToArray(),
            RosterExclusions = RosterExclusions(),
            SetupNotes = seat == "p1" ? story.SetupNotes.ToArray() : null,
            ActiveRegions = seat == "p1" ? story.ActiveRegions.Where(id =>
                stage.Regions?.Any(region => region.Id == id && StoryMapReveal.IsVisible(region, story)) == true).ToArray() : null,
            RevealedRegions = stage.Regions?.Any(region => region.Hidden) == true ? story.RevealedRegions
                .Where(id => seat == "p1" || !stage.Regions.Any(r => r.Id == id && r.PrivateLocation)).ToArray() : null,
            DeployRegions = StoryDeploymentCells.ResolveRegions(stage, room.Board)
                .Where(region => region.Deployment is not null && (seat == "p1" || region.Deployment.Seat != "p1")
                    && (story.ActiveRegions.Contains(region.Id)
                        || seat == "p1" && story.DeploymentWindow?.AllowsInactiveRegion(region.Id) == true)
                    && (seat != "p1" || region.Deployment.Seat != "p1"
                        || story.DeploymentWindow?.RegionId is not { } required || region.Id == required))
                .Select(region => seat == "p1" && story.DeploymentWindow is { } window
                    ? window.DeploymentArea(region) : region).ToArray()
        };
    }

    public static TokenView[] Tokens(RoomState room, string? seat) => room.Board.Tokens
        .Where(token => CanSeeToken(room.Board.Story!, token.Id, seat))
        .Select(token =>
        {
            var canSeeFace = CanSeeTokenFace(room.Board.Story!, token, seat);
            return token with
            {
                FaceUp = token.FaceUp || seat == "p2" && canSeeFace,
                Kind = CampaignSupply.IsCrate(room.Package, token) ? "crate" : null,
                Damage = token.Health is null ? null : token.Damage,
                DefId = canSeeFace ? token.DefId : null,
                Label = canSeeFace ? token.Label : token.PublicKind ?? "暗面标记",
                Color = canSeeFace ? token.Color : null
            };
        })
        .ToArray();
}
