using System.Text.Json;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private IEnumerable<GroupView> UsedDeploymentGroups(bool includeHeroTokens = false) =>
        Board.Groups.Where(group => group.Owner is "p1" or "p2" && group.ActivationsUsed > 0
            && Board.Activation?.GroupId != group.Id && Board.Activation?.ActingGroupId != group.Id
            && Board.Figures.Any(figure => figure.GroupId == group.Id && EffectRuntime.InPlay(figure)
                && (FigureDamage.IsHero(rules.Room, Board, figure) ? includeHeroTokens : group.Activated))
            && StoryVisibility.CanSeeGroup(Board, group.Id, null));

    private IEnumerable<GroupView> ReadyDeploymentGroups()
    {
        var deployed = Board.Figures.Where(figure => EffectRuntime.InPlay(figure) && !FigureDamage.IsHero(rules.Room, Board, figure))
            .Select(figure => figure.GroupId).ToHashSet();
        return Board.Groups.Where(group => group.Owner is "p1" or "p2" && !group.Activated
            && Board.Activation?.GroupId != group.Id && Board.Activation?.ActingGroupId != group.Id
            && (rules.Room.Mode != "skirmish" || !group.IsCompanion)
            && deployed.Contains(group.Id) && StoryVisibility.CanSeeGroup(Board, group.Id, null));
    }

    private void ClaimInitiative()
    {
        if (rules.Room.Mode != "skirmish")
            return;
        if (ArgText("first") == "user")
        {
            var user = Board.Figures.Find(f => f.Id == Source.FigureId && f.Owner == Seat && EffectRuntime.InPlay(f));
            if (user is null)
                return;
            Board.Effects.FirstGroupsThisRound[Seat] = user.GroupId;
        }
        Board.Initiative = Seat;
        if (Board.Activation is null)
            Board.NextActivationSeat = Seat;
        state.Details.Add($"{rules.Room.Seats[Seat].Label}取得先手。");
        state.Changed = true;
    }

    private void WaitForReadyLead()
    {
        if (rules.Room.Mode != "skirmish")
            return;
        Board.Effects.WaitingForReadyLead.Add(Seat);
        BoardActions.ReleaseActivationWaits(Board);
        state.Changed = true;
    }

    private void PassActivationTurn()
    {
        if (Board.PendingGroupActivation is not { ChoosingTurn: true } pending || pending.Seat != Seat)
            return;
        Board.PendingGroupActivation = null;
        Board.NextActivationSeat = EffectRuntime.Opponent(Seat);
        state.Details.Add("让过本次激活机会，保留部署组的激活标记。");
        state.Changed = true;
    }

    private void ChooseNextActivationGroup()
    {
        if (ResolveChoiceSeat() is not { } chooser)
            return;

        var options = BoardActions.ReadyRegularActivationGroups(Board)
            .Where(group => group.Owner == chooser && group.Id != Board.Activation?.GroupId)
            .Select(group => new ChoiceOptionView(group.Id, GroupDisplay.Group(Board, group)))
            .ToArray();
        if (Pick("chooseNextActivationGroup", options, ArgText("prompt")!, choosingSeat: chooser) is not { } groupId)
            return;

        Board.Effects.NextActivationGroups[chooser] = groupId;
        var groupLabel = options.Single(option => option.Id == groupId).Label;
        state.Details.Add($"下次优先激活「{groupLabel}」。");
        state.Changed = true;
    }

    private void SetNextActivationGroup()
    {
        var ready = BoardActions.ReadyRegularActivationGroups(Board)
            .Where(group => group.Id != Board.Activation?.GroupId).ToDictionary(group => group.Id);
        var target = Target(legal: item => ready.ContainsKey(item.Figure?.GroupId ?? item.Id));
        if (target is null)
            return;

        var group = ready[target.Figure?.GroupId ?? target.Id];
        Board.Effects.NextActivationGroups[group.Owner] = group.Id;
        state.Details.Add($"下次优先激活「{GroupDisplay.Group(Board, group)}」。");
        state.Changed = true;
    }

    internal const string RoundStartActivationContinuationId = "content.effect.resumeAfterRoundStartActivation";

    internal static void StoreGroupActivationResult(EffectContinuation effect, string storeAs, string? groupId, string status)
    {
        effect.Values[$"{storeAs}.groupId"] = JsonSerializer.SerializeToElement(groupId);
        effect.Values[$"{storeAs}.status"] = JsonSerializer.SerializeToElement(status);
    }

    private bool HasGroupResponseCandidate()
    {
        var unitInsertion = Definition.Source.Kind == "unit" && state.Trigger.Timing == RuleTiming.ActivationGroupEnd
            && state.Steps is [{ Operation.Type: "insertGroupActivation" }, ..];
        if (!unitInsertion && Definition.Source.CommandResponse != "groupEnd")
            return true;
        if (Step.Operation.Type == "exchangeGroupReadiness")
            return GroupExchanges().Any();
        return GroupActivationFilter() is { } legal && TargetCandidates(TargetSpecFor("target"), legal).Length > 0;
    }

    private IEnumerable<(GroupView Ready, GroupView Used)> GroupExchanges()
    {
        // 只比较指定的牌面特性，忽略备注和内容包用于分类的辅助标签。
        var allowed = Read<string[]>("sharedTags")!.ToHashSet();
        var units = rules.Room.Package.Units.ToDictionary(unit => unit.Id);
        var spent = UsedDeploymentGroups().Where(group => group.Owner == Seat && !group.IsCompanion).ToArray();
        foreach (var ready in ReadyDeploymentGroups().Where(group => group.Owner == Seat))
        {
            var source = units[ready.UnitDefId];
            var tags = SkirmishAttachments.GroupTags(rules.Room, Board, ready.Owner, ready.Id, source.Tags ?? [])
                .Where(allowed.Contains).ToHashSet();
            foreach (var used in spent)
            {
                var target = units[used.UnitDefId];
                if (target.Cost <= source.Cost
                    && tags.Overlaps(SkirmishAttachments.GroupTags(rules.Room, Board, used.Owner, used.Id, target.Tags ?? [])))
                    yield return (ready, used);
            }
        }
    }

    private void ExchangeGroupReadiness()
    {
        ChoiceOptionView Option(GroupView group) => new(group.Id, GroupDisplay.Group(Board, group));
        var pairs = GroupExchanges().ToArray();
        var choices = pairs.Select(pair => pair.Ready).DistinctBy(group => group.Id).Select(Option).ToArray();
        if (Pick("exhaust", choices, "横置哪个己方就绪组？只能重置部署费用不高于该组且有共同特性的另一组", always: true) is not { } first)
            return;
        var matches = pairs.Where(pair => pair.Ready.Id == first).ToArray();
        if (Pick("restore", matches.Select(pair => Option(pair.Used)).ToArray(), "重置哪个己方已用组？部署费用不能更高，且须与刚横置的组有共同特性",
                always: true) is not { } second)
            return;

        // 取消或仍在选组时不改动任何一组。两项变更随本次激活结束一起撤销。
        var (ready, used) = matches.Single(pair => pair.Used.Id == second);
        BoardActions.UpdateActivations(Board, Board.Groups.IndexOf(ready), ready.ActivationTokens, ready.ActivationTokens);
        BoardActions.UpdateActivations(Board, Board.Groups.IndexOf(used), used.ActivationTokens, 0);
        state.Details.Add($"横置「{GroupDisplay.Group(Board, ready)}」，重置「{GroupDisplay.Group(Board, used)}」。");
        state.Changed = true;
    }

    // 排序、公开手牌和实际选择部署组时使用同一套条件。
    private Func<EffectTarget, bool>? GroupActivationFilter()
    {
        var endingGroup = Reference("activation.groupId");
        var roundStart = state.Trigger.Timing == RuleTiming.RoundStart;
        if (Board.Phase != BoardState.ActivationPhase || Board.ActionState.QueuedGroupActivation is not null
            || roundStart && (Board.Activation is not null || rules.PendingRoundStartGroupActivation is not null
                || Board.RoundStartActivation is not null)
            || !roundStart && (Board.ActionState.EndingSeat != Seat || endingGroup is null
                || Source.FigureId is { } sourceId && EffectRuntime.ActivationGroup(Board, sourceId)?.Id != endingGroup))
            return null;

        var sharedKey = ArgText("oncePerRoundKey");
        var groupKey = ArgText("suppressGroupKey");
        var period = Period("round");
        if ((sharedKey is not null && Board.Effects.Marks.Contains(new("insertGroupActivation:" + Seat, sharedKey, "round", period)))
            || (groupKey is not null && Board.Effects.Marks.Contains(new("insertGroupActivation", groupKey, "round", period, endingGroup))))
            return null;

        var maxCost = Arg("maxCost").ValueKind == JsonValueKind.Undefined ? (int?)null : Number("maxCost");
        var unitIds = Read<string[]>("unitIds");
        var tagsAny = Read<string[]>("tagsAny");
        var combined = Arg("maxCombinedCost");
        var sameName = Arg("samePrintedName").ValueKind == JsonValueKind.True;
        string? requiredName = null;
        if (sameName || combined.ValueKind != JsonValueKind.Undefined)
        {
            if (Board.Groups.Find(g => g.Id == endingGroup) is not { } previous)
                return null;
            var unit = rules.Room.Package.Units.Single(u => u.Id == previous.UnitDefId);
            if (sameName)
                requiredName = unit.PrintedName ?? unit.Name;
            if (combined.ValueKind != JsonValueKind.Undefined)
                maxCost = Math.Min(maxCost ?? int.MaxValue, combined.GetInt32() - unit.Cost);
        }
        var groups = ReadyDeploymentGroups()
            .Where(group => group.Id != endingGroup && ActionEngine.CanInsertGroup(Board, group, Seat))
            .Select(group => group.Id).ToHashSet();
        return item => groups.Contains(item.Id)
            && (requiredName is null || rules.Room.Package.Units.Any(u => u.Id == item.UnitDefId
                && (u.PrintedName ?? u.Name) == requiredName))
            && (maxCost is null || GroupCost(item.Id) is { } cost && cost <= maxCost)
            && (unitIds is null && tagsAny is null
                || item.UnitDefId is { } unitId && unitIds?.Contains(unitId) == true
                || tagsAny?.Any(item.Tags.Contains) == true);
    }

    private void InsertGroupActivation()
    {
        var roundStart = state.Trigger.Timing == RuleTiming.RoundStart;
        var storeAs = ArgText("storeAs");
        if (storeAs is not null)
            StoreGroupActivationResult(state, storeAs, null, "skipped");
        if (GroupActivationFilter() is not { } legal)
            return;
        var target = Target(legal: legal,
            prompt: "立即激活哪个部署组？", optional: Arg("optional").ValueKind == JsonValueKind.True);
        if (target is null)
            return;
        var sharedKey = ArgText("oncePerRoundKey");
        var groupKey = ArgText("suppressGroupKey");
        var queued = new QueuedGroupActivation(target.Id, sharedKey, groupKey, ChoiceSource.For(null)?.Label);
        if (roundStart)
            rules.PendingRoundStartGroupActivation = new(target.Id, Seat, null, queued);
        else
            Board.ActionState = Board.ActionState with { QueuedGroupActivation = queued };
        state.Changed = true;

        if (storeAs is not null)
        {
            RecordUse();
            CompleteStep();
            Board.RoundStartActivation = new(target.Id, storeAs, state);
            waitingForHooks = true;
        }
    }

    private void InsertCompanionActivation()
    {
        if (Board.Phase != BoardState.ActivationPhase
            || Reference("activation.groupId") is not { } activationGroupId
            || Board.Groups.Find(group => group.Id == activationGroupId) is not { } hostGroup
            || hostGroup.Owner != Seat || hostGroup.IsCompanion)
            return;

        var resume = state.Trigger.Timing switch
        {
            RuleTiming.ActivationStart when Board.Activation?.GroupId == hostGroup.Id => true,
            // 组内单枚结束时，先保存已完成棋子和待选的下一枚。
            RuleTiming.ActivationEnd when Board.Activation is { FigureId: null } active
                && active.GroupId == hostGroup.Id => true,
            RuleTiming.ActivationEnd or RuleTiming.ActivationGroupEnd when Board.ActionState.EndingSeat == Seat => false,
            _ => (bool?)null
        };
        if (resume is null)
            return;

        var source = Board.Figures.Find(figure => figure.Id == Source.FigureId && EffectRuntime.InPlay(figure));
        if (Source.FigureId is not null && source is null)
            return;
        var matchesHost = ArgText("hostScope") switch
        {
            "friendly" => true,
            "otherFriendly" => source is not null && source.GroupId != hostGroup.Id,
            _ => source?.GroupId == hostGroup.Id
        };
        if (!matchesHost)
            return;

        // 公共牌没有来源棋子，定义必须在己方唯一匹配。
        var unitDefId = ArgText("unitDefId");
        var companionId = unitDefId is null ? Reference("source.companion") : null;
        var groups = unitDefId is not null
            ? Board.Groups.Where(group => group.UnitDefId == unitDefId)
            : Board.Groups.Where(group => group.FigureIds.Contains(companionId));
        var candidates = groups.Where(group => group.Owner == Seat
                && (group.SeatCompanion ? group.SharedActivationWith is null && !group.Activated
                    : group.CompanionOfFigureId is { } ownerId && (source is null || ownerId == source.Id)
                    && Board.Figures.Any(figure => figure.Id == ownerId && figure.Owner == Seat
                        && EffectRuntime.InPlay(figure)))
                && BoardActions.DeployedActivationFigures(Board, group.Id).Count() == 1)
            .Take(2).ToArray();
        if (candidates is not [var companion])
            return;

        var queue = Board.ActionState.QueuedCompanionActivation;
        if (queue?.GroupId == companion.Id || queue?.Following.Any(item => item.GroupId == companion.Id) == true)
            return;
        var limitOwnerId = Arg("oncePerHostActivation").ValueKind == JsonValueKind.True
            ? companion.CompanionOfFigureId ?? companion.Id : null;
        // 旧快照可能只记了主人编号，此次宿主激活仍沿用原额度。
        if (limitOwnerId is not null && Board.ActionState.UsedCompanionLimits
            .Any(key => key == limitOwnerId || key == $"{limitOwnerId}:{companion.UnitDefId}"))
            return;
        if (Arg("optional").ValueKind == JsonValueKind.True
            && Pick("activate", [new("activate", "激活同伴")], "要不要激活同伴？", optional: true) is null)
            return;

        var inserted = new QueuedCompanionActivation(companion.Id, resume.Value, limitOwnerId);
        Board.ActionState = Board.ActionState with
        {
            QueuedCompanionActivation = queue is null ? inserted : queue with { Following = [.. queue.Following, inserted] }
        };
        state.Changed = true;
    }

    private void ExhaustGroup()
    {
        var id = Reference(ArgText("groupRef"));
        if (ReadyDeploymentGroups().FirstOrDefault(group => group.Id == id) is not { } group)
            return;
        BoardActions.UpdateActivations(Board, Board.Groups.IndexOf(group), group.ActivationTokens, group.ActivationTokens);
        state.Changed = true;
    }

    private void ReadyGroup()
    {
        var reference = ArgText("groupRef");
        var includeHeroTokens = reference is null && TargetSpecFor("target")?.DeploymentState == "spent";
        var eligibleGroups = UsedDeploymentGroups(includeHeroTokens).ToDictionary(group => group.Id);
        var byFigure = reference is null && TargetSpecFor("target")?.ObjectKind == "figure";
        // 距离与特性按棋子筛选，重置资格和消耗的激活标记仍按组判断。
        var id = reference is not null ? Reference(reference)
            : byFigure
                ? Target(legal: item => item.Figure is { } figure && eligibleGroups.ContainsKey(figure.GroupId),
                    prompt: "重置哪枚棋子所在的组？")?.Figure?.GroupId
                : Target(legal: item => item.Kind == "deploymentGroup" && eligibleGroups.ContainsKey(item.Id),
                    prompt: "重置哪个部署组？")?.Id;
        if (id is null || !eligibleGroups.TryGetValue(id, out var group))
            return;
        var restoreOne = includeHeroTokens && Board.Figures.Any(figure => figure.GroupId == group.Id
            && EffectRuntime.InPlay(figure) && FigureDamage.IsHero(rules.Room, Board, figure));
        var used = restoreOne ? group.ActivationsUsed - 1 : 0;
        BoardActions.UpdateActivations(Board, Board.Groups.IndexOf(group), group.ActivationTokens, used);
        state.Changed = true;
    }

    private void SetGroupController()
    {
        var story = Board.Story ?? throw new OperationError("当前房间没有剧本部署组");
        var group = ResolveStoryGroup(story, ArgText("groupRef")!);
        var seat = ArgText("seat")!;
        if (group.Owner == seat)
            return;
        if (story.HeroGroups.Contains(group.Id))
            throw new OperationError("不能改变英雄部署组的控制方");
        if (!StoryVisibility.CanSeeGroup(Board, group.Id, null))
            throw new OperationError("改变控制方前须先公开部署组");
        if (story.ActivationReplacements.ContainsKey(group.Id) || story.ActivationReplacements.ContainsValue(group.Id))
            throw new OperationError("请先取消这个部署组的激活替换");
        if (Board.Activation is { } active && (active.GroupId == group.Id || active.ActingGroupId == group.Id)
            || Board.Attack is { } attack && (group.FigureIds.Contains(attack.AttackerId)
                || attack.Position is { Target.Kind: "figure" } position && group.FigureIds.Contains(position.Target.Id)))
            throw new OperationError("请等部署组的激活或攻击结算完毕再改变控制方");

        GroupAttachments.SetOwner(Board, group, seat, rules);
        state.Changed = true;
    }

    private void ReplaceActivation()
    {
        var story = Board.Story ?? throw new OperationError("当前房间没有剧本部署组");
        var source = ResolveStoryGroup(story, ArgText("from")!);
        var target = ArgText("groupRef") is { } reference ? ResolveStoryGroup(story, reference) : null;
        var replacements = story.ActivationReplacements;
        if (target is null)
        {
            state.Changed |= replacements.Remove(source.Id);
            return;
        }

        // 清除关系时，本次激活继续使用开始时记录的行动组。
        if (Board.Activation is { } current && (current.GroupId == source.Id
            || current.GroupId == target.Id || current.ActingGroupId == target.Id))
            throw new OperationError("请等当前激活结束再替换");
        if (target.Id == source.Id || target.Owner != source.Owner || story.HeroGroups.Contains(target.Id)
            || !StoryVisibility.CanSeeGroup(Board, target.Id, null))
            throw new OperationError("替换激活须选择同方已公开的非英雄部署组");
        if (replacements.ContainsValue(source.Id) || replacements.ContainsKey(target.Id)
            || replacements.Any(pair => pair.Key != source.Id && pair.Value == target.Id))
            throw new OperationError("这个部署组已有激活替换");
        replacements[source.Id] = target.Id;
        state.Changed = true;
    }

    internal IEnumerable<string> OpeningReturns(StoryState story)
    {
        if (Definition is not { Mode: "script", Cost: null, Choices: null or [], Target: null }
            || !Definition.Operations.Any(op => op.Type == "returnGroup") || !Matches(Definition.Conditions))
            yield break;
        foreach (var op in Definition.Operations.Where(op => op.Type == "returnGroup"))
            if (op.Arguments?["groupRef"].GetString() is { } value)
                yield return StoryGroupId(story, value);
    }

    private string StoryGroupId(StoryState story, string value)
    {
        var reference = Reference(value)!;
        return story.Groups.GetValueOrDefault(reference) ??
            story.HeroIdsByGroup.FirstOrDefault(pair => pair.Value == reference).Key ?? reference;
    }

    private GroupView ResolveStoryGroup(StoryState story, string value)
    {
        var id = StoryGroupId(story, value);
        return Board.Groups.Find(item => item.Id == id)
            ?? throw new OperationError($"找不到剧本部署组「{value}」");
    }
}
