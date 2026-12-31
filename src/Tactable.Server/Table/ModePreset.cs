using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal static class ModePreset
{
    private const string RedScore = "vp-p1";
    private const string BlueScore = "vp-p2";
    public const string Threat = "threat";
    internal const int ThreatLimit = 20;
    internal const string StatusContinuation = "round.status.continue";
    internal const string AllyThreatContinuation = "round.status.ally";
    internal const string StatusReadyContinuation = "round.status.ready";
    internal const string ThreatLevel = "threat-level";

    public static List<TrackerView> Trackers(string mode) => mode == "campaign"
        ? [new(Threat, "威胁值", "p1", 0), new(ThreatLevel, "威胁等级", "p1", 1)]
        : [new(RedScore, "胜利分", "p1", 0), new(BlueScore, "胜利分", "p2", 0)];

    public static bool IsPresetTracker(string id) => IsScoreTracker(id) || id is Threat or ThreatLevel;

    internal static bool IsScoreTracker(string id) => id is RedScore or BlueScore;

    public static TrackerView WithTrackerValue(TrackerView tracker, long value) =>
        tracker with { Value = tracker.Id == Threat ? (int)Math.Clamp(value, 0, ThreatLimit) : checked((int)value) };

    public static RoomState EnsureTrackers(RoomState room)
    {
        // 模式预设上线以前的房间可能已有自定义计数器，保留它们。
        var board = room.Board;
        var missing = Trackers(room.Mode).Where(preset => board.Trackers.All(tracker => tracker.Id != preset.Id));
        board.Trackers.InsertRange(0, missing.ToArray());
        if (room.Mode == "campaign")
        {
            board.Initiative = board.Story?.RoundInitiative ?? "p2";
            var index = board.Trackers.FindIndex(tracker => tracker.Id == Threat);
            var tracker = board.Trackers[index];
            board.Trackers[index] = WithTrackerValue(tracker, tracker.Value);
        }
        return room;
    }

    private static TrackerView NextValue(BoardState board, TrackerView before, long value) =>
        value > before.Value && board.Story?.TrackersWithIncreaseBlocked.Contains(before.Id) == true
            ? before : WithTrackerValue(before, value);

    internal static int? ThreatPerRound(RoomState room)
    {
        var board = room.Board;
        var story = board.Story;
        if (room.Mode != "campaign" || story?.ResultId is not null || board.PreparingStatusDeployment
            || story?.StatusStartPending == true || board.Trackers.Find(t => t.Id == Threat && !t.Hidden) is not { } before
            || !board.Trackers.Any(t => t.Id == ThreatLevel && !t.Hidden))
            return null;

        // 按剧本有没有私下改变增量的规则统一省略，不能让字段的出现暴露事件是否触发。
        var script = room.Package.Scenarios.FirstOrDefault(s => s.Id == room.ScenarioId)?.Script;
        if (script?.Events.Any(e => e.Actions?.Any(a =>
            a is { Type: "status.setRules", IncreaseThreat: not null } or { Type: "tracker.blockIncrease", Id: Threat }
            && (!StoryVisibility.Allows(e.Audience, null) || !StoryVisibility.Allows(a.Audience, null))) == true) == true)
            return null;

        // 增长前还能响应，不能预判玩家会不会使用。只查公开牌区，不查手牌。
        if (room.Package.Effects?.Any(e => e.Timing.Any(RuleTiming.IsResourceResponse)
            && (e.Source.Kind != "card" || board.Zones.Any(z => z.Kind == "play" && z.Cards.Any(c =>
                c.FaceUp && c.SecretOwner is null && c.DefId == e.Source.Ref)))) == true)
            return null;

        var level = EffectRuntime.TrackerValue(board, ThreatLevel);
        var after = story?.SkipStatusThreatIncrease == true ? before : NextValue(board, before, (long)before.Value + level);
        if (story?.AllyThreatPayments > 0)
            after = NextValue(board, after, (long)after.Value + 2);
        return after.Value >= before.Value ? after.Value - before.Value : null;
    }

    internal static TrackerView SetTracker(RoomState room, BoardState board, int index, long value,
        RuleBatchContext? rules = null, string? sourceLabel = null, string? audience = null,
        string? sourceAudience = null)
    {
        var before = board.Trackers[index];
        var updated = NextValue(board, before, value);
        board.Trackers[index] = updated;
        if (rules is { IsPreview: false } && before.Value != value
            && LogChange.TrackerBalance(room, before, updated, sourceLabel, audience, sourceAudience) is { } change)
            rules.Note(change);
        if (updated.Value != before.Value)
            MissionValues.RefreshHealth(room, board, updated.Id);
        return updated;
    }

    public static string StartStatus(RuleBatchContext rules)
    {
        rules.Board.PreparingStatusDeployment = true;
        if (rules.Enqueue(RuleTiming.RoundBeforeStatus, $"status-start:{rules.Board.Round}", continuation: StatusContinuation))
            return $"第 {rules.Board.Round} 回合准备进入状态阶段";
        return FinishStatusStart(rules);
    }

    internal static void ContinueStatus(RuleBatchContext rules, RuleTrigger trigger)
    {
        if (rules.Story?.IsEnded != true)
            rules.Log(RuleTiming.RoundStatus, FinishStatusStart(rules));
    }

    private static string FinishStatusStart(RuleBatchContext rules)
    {
        var board = rules.Board;
        var threat = board.Trackers.Single(tracker => tracker.Id == Threat);
        var level = EffectRuntime.TrackerValue(board, ThreatLevel);
        if (board.Story?.SkipStatusThreatIncrease != true && ResourceIncrease.CanRespond(rules, threat, level, "status"))
        {
            ResourceIncrease.Begin(rules, threat, level, "status", AllyThreatContinuation);
            return $"第 {board.Round} 回合开始发放威胁";
        }

        return StartStatus(rules.Room, board, rules);
    }

    internal static void AfterRegularThreat(RuleBatchContext rules, RuleTrigger trigger)
    {
        if (!GrantAllyThreat(rules.Room, rules.Board, rules))
            ReadyAfterStatusThreat(rules, trigger);
    }

    // 盟友的追加威胁有独立的响应窗口，常规威胁结算后再消耗一次。
    private static bool GrantAllyThreat(RoomState room, BoardState board, RuleBatchContext? rules)
    {
        if (board.Story is not { AllyThreatPayments: > 0 } story)
            return false;
        story.AllyThreatPayments--;
        var index = board.Trackers.FindIndex(tracker => tracker.Id == Threat);
        var tracker = board.Trackers[index];
        if (rules is not null && ResourceIncrease.CanRespond(rules, tracker, 2, "allyStatus"))
        {
            rules.Log(RuleTiming.RoundStatus, $"结算盟友威胁，剩余 {story.AllyThreatPayments} 次。");
            ResourceIncrease.Begin(rules, tracker, 2, "allyStatus", StatusReadyContinuation);
            return true;
        }
        var updated = SetTracker(room, board, index, (long)tracker.Value + 2, rules, "盟友");
        rules?.Log(RuleTiming.RoundStatus,
            $"盟友威胁结算，{ThreatChange(board, tracker.Value, updated.Value)}，剩余 {story.AllyThreatPayments} 次。");
        return false;
    }

    internal static void ReadyAfterStatusThreat(RuleBatchContext rules, RuleTrigger trigger)
    {
        rules.Log(RuleTiming.RoundStatus, EnterDeploymentPhase(rules.Board) + "。");
        EnqueueStatusForStandaloneRoom(rules);
    }

    private static void EnqueueStatusForStandaloneRoom(RuleBatchContext rules)
    {
        if (rules.Story is null)
            rules.Enqueue(RuleTiming.RoundStatus, $"round:{rules.Board.Round}");
    }

    public static string StartStatus(RoomState room, BoardState board, RuleBatchContext? rules = null)
    {
        var threatLog = "本阶段跳过威胁增长";
        if (board.Story?.SkipStatusThreatIncrease != true)
        {
            var level = EffectRuntime.TrackerValue(board, ThreatLevel);
            var index = board.Trackers.FindIndex(tracker => tracker.Id == Threat);
            var threat = board.Trackers[index];
            var updated = SetTracker(room, board, index, (long)threat.Value + level, rules, "威胁等级");
            // 原定不增长时，公开文字不能区分剧情是否私下禁止了增长。
            threatLog = level == 0 ? $"威胁保持 {updated.Value} 点"
                : ThreatChange(board, threat.Value, updated.Value, "按威胁等级");
        }
        if (rules is not null && board.Story is { AllyThreatPayments: > 0 })
        {
            rules.Log(RuleTiming.RoundStatus, threatLog + "。");
            threatLog = "";
        }
        if (GrantAllyThreat(room, board, rules))
            return $"第 {board.Round} 回合等待盟友威胁结算";
        var text = EnterDeploymentPhase(board) + (threatLog.Length == 0 ? "。" : $"，{threatLog}。");
        if (rules is not null)
            EnqueueStatusForStandaloneRoom(rules);
        return text;
    }

    internal static string ThreatChange(BoardState board, int before, int after, string source = "")
    {
        if (after < before)
            return $"威胁减少 {before - after} 点，{before} → {after}";
        // 已经封顶时，公开战报不能透露私下剧情是否暂停了增长。
        if (before == ThreatLimit && after == before)
            return $"威胁已到上限，保持 {after} 点";
        if (board.Story?.TrackersWithIncreaseBlocked.Contains(Threat) == true)
            return "剧情禁止威胁增长";
        if (after == before)
            return $"威胁保持 {after} 点";
        var limit = after == ThreatLimit ? "，已到上限" : "";
        return $"{source}增加 {after - before} 点威胁，{before} → {after}{limit}";
    }

    private static string EnterDeploymentPhase(BoardState board)
    {
        ReadyGroups(board);
        foreach (var zone in board.Zones.Where(zone => zone.Owner == "p1"))
            ReadyCards(zone);
        board.PreparingStatusDeployment = false;
        board.Phase = BoardState.StatusPhase;
        return $"第 {board.Round} 回合进入部署和增援，复位指挥官方卡牌和激活标记";
    }

    public static string AdvanceCampaignRound(BoardState board, string? nextHeroGroupId = null)
    {
        var rotated = RotateExtraActivation(board, nextHeroGroupId);
        board.Round = checked(board.Round + 1);
        ClearPreviousActionHistory(board);
        board.Phase = BoardState.ActivationPhase;
        board.Initiative = board.Story?.RoundInitiative ?? "p2";
        var first = board.Initiative == "p1" ? "指挥官方" : "英雄方";
        return $"部署和增援完成，进入第 {board.Round} 回合，{first}先手{rotated}";
    }

    internal static void ReadySkirmish(BoardState board)
    {
        ReadyGroups(board);
        foreach (var zone in board.Zones)
            ReadyCards(zone);
    }

    public static string EndSkirmishRound(BoardState board, Dictionary<string, SeatState> seats)
    {
        board.Round = checked(board.Round + 1);
        ClearPreviousActionHistory(board);

        board.Effects.TerminalController = null;
        board.Effects.ControlReductions.Clear();
        board.Effects.RoundCommands.Clear();
        board.Effects.CommandLoans.Clear();
        board.Effects.AttackProhibitions.Clear();
        board.Effects.FirstGroupsThisRound.Clear();
        board.Effects.WaitingForReadyLead.Clear();
        board.Initiative = board.Initiative == "p1" ? "p2" : "p1";
        return $"结束回合，进入第 {board.Round} 回合，复位部署组和卡牌，{seats[board.Initiative].Label} 先手";
    }

    private static void ReadyGroups(BoardState board)
    {
        board.Activation = null;
        board.NextActivationSeat = null;
        for (var i = 0; i < board.Groups.Count; i++)
        {
            var group = board.Groups[i];
            board.Groups[i] = group.WithActivations(group.ActivationTokens, 0);
        }
    }

    private static void ClearPreviousActionHistory(BoardState board)
    {
        // 回合结束和下一回合开始是两个独立的推离时段。
        board.ActionState = board.ActionState with { DisplacingFigures = [] };
        board.Effects.ActionHistory.RemoveAll(item => item.Round < board.Round);
        board.Effects.Activations.RemoveAll(item => item.Round < board.Round);
    }

    public static bool ReadyCards(ZoneState zone)
    {
        var changed = false;
        for (var i = 0; i < zone.Cards.Count; i++)
        {
            // 补给牌与职业、装备共用英雄区，仍按各自牌面使用。
            if (zone.Cards[i] is { Exhausted: true, Supply: not true, Disabled: false } card)
            {
                zone.Cards[i] = card with { Exhausted = false };
                changed = true;
            }
        }
        return changed;
    }

    internal static GroupView[] ExtraActivationCandidates(BoardState board)
    {
        if (board.Story is not { RotatingExtraGroupId: { } holderId } story)
            return [];
        return board.Groups.Where(group => group.Id != holderId && story.HeroGroups.Contains(group.Id)
            && group.ActivationTokens == 1 && board.Figures.Any(figure => figure.GroupId == group.Id
                && !figure.IsWithdrawn && !figure.Evacuated && !figure.Defeated)).ToArray();
    }

    private static string RotateExtraActivation(BoardState board, string? nextHeroGroupId)
    {
        if (board.Story is not { RotatingExtraGroupId: { } holderId } story)
            return "";
        var holder = board.Groups.FindIndex(group => group.Id == holderId);
        var candidates = ExtraActivationCandidates(board);
        var next = nextHeroGroupId is null ? candidates.FirstOrDefault()
            : candidates.Single(group => group.Id == nextHeroGroupId);
        if (next is null)
            return "";

        if (holder >= 0 && board.Groups[holder].ActivationTokens > 1)
        {
            var previous = board.Groups[holder];
            board.Groups[holder] =
                previous.WithActivations(previous.ActivationTokens - 1, 0);
        }
        board.Groups[board.Groups.IndexOf(next)] = next.WithActivations(2, 0);
        story.RotatingExtraGroupId = next.Id;
        return $"，额外激活标记交给 {next.Label}";
    }
}
