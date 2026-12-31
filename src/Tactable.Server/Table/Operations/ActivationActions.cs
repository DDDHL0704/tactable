using Tactable.Server.Stories;

using Tactable.Server.Table.Rules;
using Tactable.Geometry;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private int GroupIndex(string groupId) => Index(board.Groups, groupId, group => group.Id, "部署组");

    private int OwnGroupIndex(string groupId)
    {
        var index = GroupIndex(groupId);
        if (board.Groups[index].Owner != seat)
            throw new OperationError("只能操作本方部署组");
        return index;
    }

    internal static GroupView UpdateActivations(BoardState board, int index, int tokens, int used)
    {
        var group = board.Groups[index].WithActivations(tokens, Math.Clamp(used, 0, tokens));
        board.Groups[index] = group;
        if (group.Activated && board.Activation?.GroupId == group.Id)
            board.Activation = null;
        return group;
    }

    private string SetActivated()
    {
        var index = GroupIndex(input.Text("groupId"));
        var group = board.Groups[index];
        var delta = input.Bool("activated") ? 1 : -1;
        return UpdateActivations(board, index, group.ActivationTokens, group.ActivationsUsed + delta).ActivationCount(board);
    }

    private string SetActivationTokens()
    {
        var index = OwnGroupIndex(input.Text("groupId"));
        if (board.Groups[index].ActivationTokens == 0)
            throw new OperationError("英雄已退出任务");
        var tokens = input.Int("tokens");
        if (tokens is < 1 or > 3)
            throw new OperationError("激活标记必须为 1～3 个");
        var group = UpdateActivations(board, index, tokens, board.Groups[index].ActivationsUsed);
        return $"设置 {GroupDisplay.Group(board, group)} 的激活标记为 {tokens} 个，已用 {group.ActivationsUsed} 个";
    }

    private string StartActivation()
    {
        if (board.Phase == BoardState.StatusPhase)
            throw new OperationError("请先完成部署和增援");
        var group = board.Groups[OwnGroupIndex(input.Text("groupId"))];
        if (!StoryVisibility.CanSeeGroup(board, group.Id, null))
            throw new OperationError("请先公开部署组");
        if (board.Activation is not null)
            throw new OperationError("已有部署组正在激活");
        if (group.Activated)
            throw new OperationError("这组的激活标记用完了，换一组");
        var (activation, figures) = PrepareGroupActivation(board, group);
        if (figures.Length == 0)
            throw new OperationError("这个部署组没有可激活的棋子");
        var available = AvailableActivationGroups(board).ToArray();
        var turn = ActivationTurn(board, available);
        if (turn != seat)
            throw new OperationError(turn is null ? "本轮没有可激活的部署组" : $"现在轮到{room.Seats[turn].Label}激活");
        if (!available.Contains(group))
        {
            if (board.Story?.PendingRoundEndGroups is not null)
                throw new OperationError("请先完成轮末激活");
            if (board.Story?.InsertOnlyGroups.Contains(group.Id) == true || board.Story?.RoundEndGroups.Contains(group.Id) == true)
                throw new OperationError("这个部署组只能按任务规则行动");
            if (UsesAnotherGroupsActivation(board, group.Id))
                throw new OperationError("这个部署组从另一组的激活中行动");
            if (PriorityGroup(board, available) is not null)
                throw new OperationError("请先激活任务指定的部署组");
            if (board.Effects.FirstGroupsThisRound.TryGetValue(seat, out var first)
                && available.Any(candidate => candidate.Id == first))
                throw new OperationError("请先激活本轮指定的部署组");
            if (available.Any(candidate => candidate.Owner == seat && HasDeferredPriority(board, candidate)))
                throw new OperationError("请先激活暂缓击败的部署组");
            if (board.Effects.NextActivationGroups.TryGetValue(seat, out var nextGroupId)
                && available.Any(candidate => candidate.Id == nextGroupId))
                throw new OperationError("请先激活效果指定的部署组");
            throw new OperationError("请先让其他在场英雄完成第一次激活");
        }
        var figureId = input.OptionalText("figureId");
        var figure = figureId is not null ? Find(figures, figureId, item => item.Id, "本次可激活棋子")
            : activation.CompanionFigureIds is null ? figures[0] : null;
        // 旧客户端可以直接点激活。开场效果先单独结算，避免用布置前的棋子状态开始激活。
        if (rules is not null && SkirmishSetup.CanComplete(room, board) && SkirmishSetup.Complete(rules))
            return "完成遭遇战开场布置，请在效果结算后开始激活";
        if (rules is not null && ActionEngine.DeferGroupActivation(rules, new(group.Id, seat, figureId, null)))
            return $"准备激活 {GroupDisplay.Group(board, group)}";
        return BeginRegularActivation(room, board, group, activation, figures, figure, rules?.Story);
    }

    internal static string BeginRegularActivation(RoomState room, BoardState board, GroupView group, ActivationView activation,
        FigureView[] figures, FigureView? figure, StoryEngine? engine)
    {
        // 先手例外只用于这一轮的第一次常规激活。
        if (board.Story is { PriorityActivation: { } priority } story && priority.Round <= board.Round)
            story.PriorityActivation = null;
        // 同一座位成功开始常规激活时消耗约定，所选组已失效也一样。
        board.Effects.FirstGroupsThisRound.Remove(group.Owner);
        board.Effects.NextActivationGroups.Remove(group.Owner);
        board.NextActivationSeat = group.Owner;
        var ready = engine?.ReadyHeroCards(group.Id) == true ? "，复位个人卡牌" : "";
        if (figure is null)
        {
            board.Activation = activation;
            board.ActionState = new();
            return $"{GroupDisplay.Group(board, group)} 开始激活，选择先行动的棋子{ready}";
        }
        ActionEngine.StartFigure(board, activation, figure);
        return StartFigureLog(room, board, figure, 1, figures.Length) + ready;
    }

    internal static string ActingGroupId(BoardState board, string groupId) =>
        board.Story?.ActivationReplacements.GetValueOrDefault(groupId) ?? groupId;

    internal static bool UsesAnotherGroupsActivation(BoardState board, string groupId) =>
        board.Story?.ActivationReplacements.ContainsValue(groupId) == true;

    internal static IEnumerable<FigureView> DeployedActivationFigures(BoardState board, string groupId)
    {
        return ActivationFigures(board, ActingGroupId(board, groupId));
    }

    internal static (ActivationView Activation, FigureView[] Figures) PrepareGroupActivation(BoardState board, GroupView group)
    {
        var actingGroupId = ActingGroupId(board, group.Id);
        var figures = ActivationFigures(board, actingGroupId).ToArray();
        var actingGroup = board.Groups.Find(item => item.Id == actingGroupId);
        var companions = figures.Length == 0 || actingGroup is null ? [] : board.Groups
            .Where(companion => SharesActivation(companion, actingGroup))
            .SelectMany(companion => ActivationFigures(board, companion.Id)).ToArray();
        return (new(group.Id, group.Owner, null, 0, [])
        {
            ActingGroupId = actingGroupId == group.Id ? null : actingGroupId,
            // 只登记组开始时在场的同伴。中途部署的同伴等下一组开始。
            CompanionFigureIds = companions.Length == 0 ? null : companions.Select(figure => figure.Id).ToArray()
        }, [.. figures, .. companions]);
    }

    internal static IEnumerable<FigureView> ActiveGroupFigures(BoardState board, ActivationView active) =>
        board.Figures.Where(figure => CanAct(figure) && (figure.GroupId == (active.ActingGroupId ?? active.GroupId)
            || active.CompanionFigureIds?.Contains(figure.Id) == true));

    private static bool SharesActivation(GroupView companion, GroupView group) =>
        companion.Id != group.Id && companion.Owner == group.Owner
        && companion.SharedActivationWith?.Contains(group.UnitDefId) == true;

    internal static FigureView? CompanionSurgeProvider(BoardState board, FigureView attacker)
    {
        if (board.Activation is not { } active
            || board.Groups.Find(group => group.Id == (active.ActingGroupId ?? active.GroupId)) is not { } group
            || board.Groups.Find(group => group.Id == attacker.GroupId) is not { } companion
            || !SharesActivation(companion, group))
            return null;
        return board.Figures.Find(figure => figure.GroupId == group.Id && figure.Id == active.FigureId)
            ?? board.Figures.Find(figure => figure.GroupId == group.Id);
    }

    private static IEnumerable<FigureView> ActivationFigures(BoardState board, string groupId) =>
        board.Figures.Where(figure => figure.GroupId == groupId && CanAct(figure));

    private static bool CanAct(FigureView figure) =>
        figure.X is not null && figure.Y is not null && !figure.Defeated && !figure.IsWithdrawn;

    internal static GroupView[] ReadyRegularActivationGroups(BoardState board) => ReadyGroups(board, roundEnd: false);

    internal static GroupView[] ReadyGroups(BoardState board, bool roundEnd)
    {
        var deployedGroups = board.Figures.Where(CanAct).Select(figure => figure.GroupId).ToHashSet();
        return board.Groups.Where(group => group.Owner is "p1" or "p2"
            && !group.Activated && !group.IsCompanion && group.SharedActivationWith is null
            && (board.Story?.RoundEndGroups.Contains(group.Id) == true) == roundEnd
            && !UsesAnotherGroupsActivation(board, group.Id)
            && deployedGroups.Contains(ActingGroupId(board, group.Id))
            && board.Story?.InsertOnlyGroups.Contains(group.Id) != true
            && StoryVisibility.CanSeeGroup(board, group.Id, null)).ToArray();
    }

    // 比较的是未横置的部署牌，指定下一组或暂缓激活都不减少计数。
    internal static void ReleaseActivationWaits(BoardState board)
    {
        var waiting = board.Effects.WaitingForReadyLead;
        if (waiting.Count == 0)
            return;
        var groups = ReadyRegularActivationGroups(board);
        waiting.RemoveWhere(seat => groups.Count(g => g.Owner == seat) > groups.Count(g => g.Owner != seat));
    }

    internal static bool CanActivateThisRound(BoardState board, GroupView group, GroupView[]? ready = null)
    {
        if (board.Effects.WaitingForReadyLead.Contains(group.Owner))
            return false;
        return !board.Effects.FirstGroupsThisRound.TryGetValue(group.Owner, out var first)
            || group.Id == first || !(ready ?? ReadyRegularActivationGroups(board)).Any(g => g.Id == first);
    }

    internal static IEnumerable<GroupView> AvailableActivationGroups(BoardState board)
    {
        if (board.Story?.PendingRoundEndGroups is { } pending)
            return ReadyGroups(board, roundEnd: true).Where(group => pending.Contains(group.Id));
        var ready = ReadyRegularActivationGroups(board);
        if (PriorityGroup(board, ready) is { } priority)
            return [priority];

        if (board.Effects.WaitingForReadyLead.Count > 0 || board.Effects.FirstGroupsThisRound.Count > 0)
            ready = ready.Where(group => CanActivateThisRound(board, group, ready)).ToArray();
        var heroGroups = board.Story?.HeroGroups;
        var firstHeroActivation = heroGroups is not null
            && ready.Any(group => group.ActivationsUsed == 0 && heroGroups.Contains(group.Id));
        var eligible = firstHeroActivation
            ? ready.Where(group => group.ActivationsUsed == 0 || !heroGroups!.Contains(group.Id)).ToArray()
            : ready;
        // 暂缓击败只限制本方常规激活。按当前可用组判断，恢复伤害或用完激活标记后自动解除。
        if (board.Effects.DeferredDefeats.Count > 0)
        {
            var urgent = eligible.Where(group => HasDeferredPriority(board, group)).ToArray();
            eligible = eligible.Where(group => !urgent.Any(other => other.Owner == group.Owner) || urgent.Contains(group)).ToArray();
        }
        // 只筛所选组的控制方，双方交棒仍按原规则计算。
        var selected = eligible.Where(group => board.Effects.NextActivationGroups.GetValueOrDefault(group.Owner) == group.Id)
            .ToDictionary(group => group.Owner);
        return eligible.Where(group => !selected.TryGetValue(group.Owner, out var forced) || group == forced);
    }

    private static bool HasDeferredPriority(BoardState board, GroupView group) =>
        board.Effects.DeferredDefeats.Count > 0 && ActivationFigures(board, ActingGroupId(board, group.Id))
            .Any(figure => board.Effects.DeferredDefeats.ContainsKey(figure.Id)
                && board.Effects.ActivationLimits.GetValueOrDefault(figure.Id)?.PriorityWhileDefeatDeferred == true);

    private static GroupView? PriorityGroup(BoardState board, IEnumerable<GroupView> ready) =>
        board.Story?.PriorityActivation is { } priority && priority.Round == board.Round
            ? ready.FirstOrDefault(group => group.Id == priority.GroupId)
            : null;

    internal static string? ActivationTurn(BoardState board, IReadOnlyList<GroupView>? available = null)
    {
        if (board.Phase == BoardState.StatusPhase || board.Story?.ResultId is not null)
            return null;
        if (board.Activation is { } current)
            return current.Seat;

        // 备战区落子或恢复标记后重新看可激活的组。旧快照从先手方找起。
        available ??= AvailableActivationGroups(board).ToArray();
        var preferred = board.NextActivationSeat ?? board.Initiative;
        if (available.Any(group => group.Owner == preferred))
            return preferred;
        return available.FirstOrDefault()?.Owner;
    }

    internal static bool CanPassActivation(RoomState room, BoardState board, string seat)
    {
        // 剧本允许某方让回时不比组数。对方须有组可激活，否则无人接手。
        if (board.Story is not null && board.Activation is null && ActivationTurn(board) == seat
            && room.Package.Scenarios.Single(item => item.Id == room.ScenarioId).Script?.PassActivationSeat == seat)
            return AvailableActivationGroups(board).Any(group => group.Owner != seat);
        if (room.Mode != "skirmish" || !board.SkirmishSetupCompleted || board.Activation is not null
            || ActivationTurn(board) != seat || board.Effects.WaitingForReadyLead.Any(owner => owner != seat))
            return false;
        // 比较待激活的部署卡数。下一组受限时，未被指定的组仍是未横置的组。
        var groups = ReadyRegularActivationGroups(board);
        return groups.Count(g => g.Owner == seat) < groups.Count(g => g.Owner != seat);
    }

    private string PassActivation()
    {
        if (!CanPassActivation(room, board, seat))
            throw new OperationError("现在不能让过");
        var next = seat == "p1" ? "p2" : "p1";
        board.NextActivationSeat = next;
        return $"让过，轮到{room.Seats[next].Label}激活";
    }

    private string SetActivationTurn()
    {
        if (board.Phase == BoardState.StatusPhase)
            throw new OperationError("请先完成部署和增援");
        if (board.Activation is not null)
            throw new OperationError("请先结束当前部署组的激活");
        var next = Seat(input.Text("seat"))!;
        if (!AvailableActivationGroups(board).Any(group => group.Owner == next))
            throw new OperationError("该方没有可激活的部署组");
        var reason = input.OptionalText("reason");
        if (string.IsNullOrWhiteSpace(reason))
            throw new OperationError("手动交棒须填写理由");
        board.NextActivationSeat = next;
        return $"手动交棒，轮到{room.Seats[next].Label}激活，理由：{reason}";
    }

    private string ChangeActivationFigure()
    {
        var activation = CurrentActivation();
        var figures = ActiveGroupFigures(board, activation).ToArray();
        var figureId = input.Text("figureId");
        if (figureId == activation.FigureId || activation.DoneFigureIds.Contains(figureId))
            throw new OperationError("这个棋子已在本次激活中行动");
        var figure = Find(figures, figureId, item => item.Id, "组内可激活棋子");
        board.ActionState = board.ActionState with { NextFigureId = figure.Id };
        return $"接着激活{GroupDisplay.InSentence(room, board, figure)}";
    }

    internal static IEnumerable<FigureView> RemainingActivationFigures(BoardState board, ActivationView active) =>
        ActiveGroupFigures(board, active)
            .Where(figure => figure.Id != active.FigureId && !active.DoneFigureIds.Contains(figure.Id));

    internal static string StartFigureLog(RoomState room, BoardState board, FigureView figure, int index, int total) =>
        $"{GroupDisplay.InSentence(room, board, figure)}开始行动" + FigureProgress(index, total);

    internal static string FigureProgress(int index, int total) =>
        total > 1 ? $"（本组第 {index}/{total} 个）" : "";

    private ActivationView CurrentActivation()
    {
        var activation = board.Activation ?? throw new OperationError("当前没有激活中的部署组");
        if (activation.Seat != seat)
            throw new OperationError("只能操作本方当前激活");
        return activation;
    }

    private string SetActions()
    {
        var activation = CurrentActivation();
        var figure = ActiveGroupFigures(board, activation).FirstOrDefault(item => item.Id == activation.FigureId)
            ?? throw new OperationError("当前没有可行动的棋子");
        var actionsLeft = input.Int("actionsLeft");
        if (actionsLeft is < 0 or > 2)
            throw new OperationError("剩余行动必须为 0～2");
        board.Activation = activation with { ActionsLeft = actionsLeft };
        board.ActionState = board.ActionState with { ActionsSpent = false };
        return $"调整 {GroupDisplay.InSentence(room, board, figure)}的剩余行动为 {actionsLeft}";
    }

    private string EndActivation()
    {
        var active = CurrentActivation();
        var group = board.Groups[GroupIndex(active.GroupId)];
        if (input.OptionalBool("endRemaining") == true)
        {
            board.ActionState = board.ActionState with { EndRemaining = true };
            return $"{GroupDisplay.Group(board, group)}结束本组激活，其余留守";
        }
        if (active.FigureId is null)
            throw new OperationError("请先选择下一枚激活棋子");
        return RemainingActivationFigures(board, active).Any() ? "结束当前棋子的激活" : $"结束激活，{GroupDisplay.Group(board, group)}";
    }
}
