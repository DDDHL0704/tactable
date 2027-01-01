using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private FigureView? FigureTarget() => Target(legal: item => item.Figure is not null)?.Figure;

    private void LogFigureResult(FigureView figure, string detail, string type = "effect.result", MovementView? movement = null)
    {
        var name = GroupDisplay.InSentence(rules.Room, Board, figure);
        var changes = rules.TakeChanges(figure.Id);
        var summary = Step.Operation.Type switch
        {
            "extraMovement" when movement is not null => BattleReport.Walk(name, movement),
            "damage" or "strain" or "recover" or "applyCondition" or "removeCondition" or "move" or "place"
                when type == "effect.result" => BattleReport.Figure(name, figure, ActionEngine.Unit(rules.Room, figure),
                    changes, movement, ConditionLogName),
            _ => null
        };
        if (Step.Operation.Type == "recover" && summary is null && changes is null)
            summary = name + (ArgText("resource") switch
            {
                "damage" => "伤害未变", "strain" => "疲劳未变", _ => "疲劳和伤害未变"
            });
        rules.Log(type, $"{EffectLabel}，{name}{detail}", StoryVisibility.Intersect(Audience, FigureDamage.Audience(Board, figure.Id)),
            movement, changes: changes, summary: summary, resultOrder: ResultOrder(summary));
    }

    private string ConditionLogName(string id)
    {
        var name = FigureConditionHooks.ConditionName(rules.Room.Package, id);
        return name is [.., '！' or '？' or '。' or '!' or '?' or '.'] ? $"「{name}」" : name;
    }

    private void Damage()
    {
        var area = TargetSpecFor("target")?.AttackTargetRadius is not null;
        if (Target(legal: item => item.Figure is not null || item.Kind is "damageable" or "door") is not { } target)
            return;
        var amount = Number("amount");
        // 后续操作（例如按控制计分）要看到击败响应结束后的棋盘。
        var resolveHooks = Arg("resolveDamageHooks").ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => state.Steps.Count > 1
        };
        // 一次范围伤害要先命中全部目标，再一起处理响应。否则首个目标就可能提前触发判胜。
        if (Step.DamageStep is { } shared && state.Steps.Count > 1 && state.Steps[1].DamageStep == shared)
            resolveHooks = false;
        var start = Step.DamageHookStart ?? rules.AppendedHookIndex;
        if (area || target.Kind == "door")
            new BoardActions(rules.Room, Board, Seat, default, rules)
                .ApplyAreaTargetDamage(AsAttackTarget(target)!, amount, Audience, Source.FigureId, "effect", state.Window.AttackId, DamageOrigin);
        else if (target.Figure is { } figure)
            ApplyFigureDamage(figure, amount);
        else
            new BoardActions(rules.Room, Board, Seat, default, rules).ApplyEffectTokenDamage(
                target.Id, amount, Audience, Source.FigureId, state.Window.AttackId, DamageOrigin);
        state.Changed = true;
        if (resolveHooks)
            WaitForAppendedHooks(start, EffectRuntime.DamageContinuationId);
    }

    private void DistributeDamage() => DistributeToHeroes("伤害", ApplyFigureDamage);

    private void DistributeStrain() => DistributeToHeroes("疲劳",
        (figure, amount) => ApplyFigureStrain(figure, amount));

    private void DistributeToHeroes(string label, Action<FigureView, int> apply)
    {
        var amount = Number("amount");
        if (amount == 0)
            return;

        var tokensByGroup = Board.Groups.ToDictionary(group => group.Id, group => group.ActivationTokens);
        var recipients = TargetCandidates(TargetSpecFor("target"), item =>
                item.Figure is { IsIncapacitated: false } figure && EffectRuntime.InPlay(figure)
                && FigureDamage.IsHero(rules.Room, Board, figure))
            .Select(item => (Figure: item.Figure!, Capacity: tokensByGroup.GetValueOrDefault(item.Figure!.GroupId)))
            .Where(recipient => recipient.Capacity > 0)
            .ToArray();
        amount = (int)Math.Min(amount, recipients.Sum(recipient => (long)recipient.Capacity));

        // 待选会从本步开头恢复，先确认完整分配，再为每名英雄结算一笔。
        var assigned = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < amount; index++)
        {
            var options = recipients.Where(recipient => assigned.GetValueOrDefault(recipient.Figure.Id) < recipient.Capacity)
                .Select(recipient => new ChoiceOptionView(recipient.Figure.Id, GroupDisplay.InSentence(rules.Room, Board, recipient.Figure, Seat)))
                .ToArray();
            var selected = Pick($"damage.distribute.{index}", options, $"第{index + 1}/{amount}点{label}由哪名英雄承受？");
            if (selected is null)
                return;
            assigned[selected] = assigned.GetValueOrDefault(selected) + 1;
        }

        foreach (var (id, points) in assigned)
            apply(FigureDamage.RequireFigure(Board, id), points);
        state.Changed |= assigned.Count > 0;
    }

    private void ApplyFigureDamage(FigureView figure, int amount)
    {
        var suffered = FigureDamage.SufferedDamage(Board, figure, rules.Room.Package, amount);
        FigureDamage.ApplyDamage(rules, figure.Id, amount, Audience, sourceFigureId: Source.FigureId,
            attackId: state.Window.AttackId, cause: DamageOrigin);
        LogFigureResult(figure, $"结算 {amount} 点伤害，实际承受 {suffered} 点。");
    }

    private void RestoreHeroFace()
    {
        var allowDamaged = Arg("allowDamaged").ValueKind == JsonValueKind.True;
        if (Target(legal: item => item.Figure is { IsWounded: true, IsIncapacitated: false, Defeated: false } candidate
            && (allowDamaged || candidate.Damage == 0)
            && FigureDamage.IsHero(rules.Room, Board, candidate))?.Figure is not { } figure)
            return;

        var remainingHealth = Arg("remainingHealth").ValueKind != System.Text.Json.JsonValueKind.Undefined
            ? Number("remainingHealth", minimum: 1)
            : (int?)null;

        var restored = FigureDamage.RestoreHeroFace(rules, figure, remainingHealth, Audience);
        LogFigureResult(restored, $"翻回健康面，承受 {restored.Damage} 点伤害。");
        state.Changed = true;
    }

    private void SufferStrain()
    {
        if (FigureTarget() is not { IsIncapacitated: false } figure)
            return;
        SufferStrain(figure, Number("amount"));
    }

    private void SufferStrain(FigureView figure, int amount)
    {
        if (rules.Room.Mode == "skirmish" && amount > 0)
        {
            amount = ReplaceEnemyStrain(figure, amount);
            if (rules.IsPaused || amount == 0)
                return;
            figure = FigureDamage.RequireFigure(Board, figure.Id);
            if (figure.IsIncapacitated)
                return;
        }
        var prevented = rules.Room.Mode == "skirmish" ? PreventSkirmishStrain(figure, amount) : 0;
        if (rules.IsPaused)
            return;
        ApplyFigureStrain(figure, amount, prevented);
        state.Changed = true;
    }

    private void ApplyFigureStrain(FigureView figure, int amount, int prevented = 0)
    {
        var changed = FigureDamage.ChangeStrain(rules, figure.Id, StrainMode.Suffer, amount - prevented,
            out var damageSuffered, Audience, sourceFigureId: Source.FigureId, cause: DamageOrigin);
        LogFigureResult(figure, $"结算 {amount} 点疲劳，疲劳 {figure.Strain} → {changed.Strain}，实际承受 {damageSuffered} 点伤害。");
    }

    private void RemoveToken(string reason, string action)
    {
        if (Target(legal: item => (item.Kind is "token" or "damageable") && Board.Tokens.Any(token => token.Id == item.Id))
            is not { } target)
            return;
        var token = Board.Tokens.Single(item => item.Id == target.Id);
        var audience = StoryVisibility.Intersect(Audience,
            Board.Story is { } storyState && !StoryVisibility.CanSeeToken(storyState, token.Id, null) ? StoryVisibility.Only(Seat) : null);
        // 移除后同格编号会变。战报只按移除前双方都看得见的标记编号。
        var label = TokenFaces.ChoiceLabel(Board, null, token.Id, target.Label, twoSidedRoom: rules.Room);
        if (rules.Story is { } story)
            story.RemoveStoryToken(token, reason, Seat);
        else
            new BoardActions(rules.Room, Board, Seat, default).RemoveBoardToken(token);
        if (reason != "removed" || !LiftForPlacement(token))
            rules.Log("token.remove", $"{action}标记物 {label}", audience,
                changes: [new(reason == "destroyed" ? "token.destroy" : "token.remove", TokenId: token.Id, SourceFigureId: Source.FigureId)]);
        if (reason == "destroyed")
            EffectRuntime.TokenDestroyed(rules, token, Seat, Source.FigureId, 0);
        state.Changed = true;
    }

    private int ReplaceEnemyStrain(FigureView figure, int amount)
    {
        // 余下疲劳还可用牌堆抵消。恢复这一步时不能再次横置或随机弃牌。
        if (state.Selections.ContainsKey("strainReplaced"))
            return amount - 1;
        if (ActionEngine.ActivatingFigureId(Board) is not { } actorId
            || Board.Figures.Find(f => f.Id == actorId) is not { } actor
            || actor.Owner != EffectRuntime.Opponent(figure.Owner)
            || SkirmishAttachments.AttachedCard(rules.Room, Board, actor.Owner, actor.GroupId) is not { } entry
            || entry.Definition.SkirmishUpgrade?.Attachment?.ReplaceEnemyStrainWithDiscard != true)
            return amount;

        var card = CampaignCards.Lifecycle(Board, entry.Zone, entry.Card);
        if (CardLifecycle.UnavailableReason(card) is not null)
            return amount;
        var label = ContentName.Display(entry.Definition.Name, entry.Definition.NameZh);
        var target = GroupDisplay.InSentence(rules.Room, Board, figure);
        if (Pick("replaceStrain", [new("exhaust", $"横置「{label}」")],
            $"{target}将受{amount}疲劳，要不要横置少受1点？对方随机弃一张指令手牌，没牌则该单位受1伤害",
            optional: true, choosingSeat: actor.Owner) is null)
            return amount;

        entry.Zone.Cards[entry.Zone.Cards.IndexOf(entry.Card)] = CardLifecycle.Exhaust(card).Card;
        state.Selections["strainReplaced"] = entry.Card.Id;
        state.Changed = true;
        var discarded = TryDiscardRandomCommands(figure.Owner, 1);
        rules.Log("strain.replace", $"横置「{label}」，{target}少受 1 点疲劳。" +
            (discarded ? "对方随机弃置 1 张指令牌。" : "对方无法弃牌，改为结算 1 点伤害。"), Audience);
        if (!discarded)
            FigureDamage.ApplyDamage(rules, figure.Id, 1, Audience, sourceFigureId: actor.Id, cause: DamageOrigin);
        return amount - 1;
    }

    private int PreventSkirmishStrain(FigureView figure, int amount)
    {
        if (Pick("preventStrain", SkirmishStrain.Options(rules, figure, amount), SkirmishStrain.Prompt(rules, figure, amount),
            optional: true, choosingSeat: figure.Owner, figureId: figure.Id) is not { } option)
            return 0;

        var count = int.Parse(option);
        var prevented = SkirmishStrain.Discard(rules, figure, count);
        LogFigureResult(figure, $"从牌堆顶弃置 {count} 张指令牌，抵消 {prevented} 点疲劳。");
        return prevented;
    }

    private void Recover()
    {
        var resource = ArgText("resource");
        var requiresEndurance = resource is "strain" or "strainThenDamage";
        var target = Target(legal: item => item.Figure is { } figure &&
            (!requiresEndurance || FigureDamage.Endurance(rules.Room, Board, figure) is not null));
        if (target?.Figure is not { } figure)
            return;
        var amount = Number("amount");
        var changed = ApplyRecovery(rules, figure, resource, amount, Source);
        LogFigureResult(figure, $"恢复上限 {amount}，疲劳 {figure.Strain} → {changed.Strain}，伤害 {figure.Damage} → {changed.Damage}。");
        state.LoggedUnitRecovery = Definition.Source.Kind == "unit" && Source.AbilityName is not null
            && Definition.Operations is [{ Type: "recover" }]
            && StoryVisibility.Intersect(Audience, FigureDamage.Audience(Board, figure.Id)) == Audience;
        state.Changed = true;
    }

    internal static FigureView ApplyRecovery(RuleBatchContext rules, FigureView figure, string? resource,
        int amount, ActiveEffect source)
    {
        if (resource is "strain" or "strainThenDamage" or "both" && FigureDamage.Endurance(rules.Room, rules.Board, figure) is not null)
        {
            // 疲劳恢复入口会把剩余额度转成伤害恢复，仅 strainThenDamage 传入完整额度。
            var strainAmount = resource == "strainThenDamage" ? amount : Math.Min(figure.Strain, amount);
            FigureDamage.ChangeStrain(rules, figure.Id, StrainMode.Recover, strainAmount);
        }
        if (resource is "damage" or "both")
            FigureDamage.RecoverDamage(rules, figure.Id, amount,
                source.Definition.Source is { Kind: "card", Ref: var cardDefId } ? cardDefId : null);
        return FigureDamage.RequireFigure(rules.Board, figure.Id);
    }

    private void SetConditionImmunity()
    {
        if (FigureTarget() is not { } figure)
            return;
        var enabled = Read<bool>("enabled");
        var immune = Board.FigureConditions.ImmuneFigureIds;
        if (ArgText("category") is { } category)
        {
            var categories = Board.FigureConditions.ImmuneByCategory;
            if (!categories.TryGetValue(category, out immune))
            {
                if (!enabled)
                    return;
                categories[category] = immune = [];
            }
        }
        state.Changed |= enabled ? immune.Add(figure.Id) : immune.Remove(figure.Id);
    }

    private void SetDamageImmunity()
    {
        if (FigureTarget() is not { } figure)
            return;
        var immune = Board.FigureConditions.DamageImmuneFigureIds;
        state.Changed |= Read<bool>("enabled") ? immune.Add(figure.Id) : immune.Remove(figure.Id);
    }

    private IEnumerable<ChoiceOptionView> AvailableConditions(FigureView figure, string category) =>
        rules.Room.Package.Conditions
            .Where(c => c.Category == category && !figure.Conditions.Contains(c.Id)
                && !FigureDamage.ConditionBlocked(rules.Room, Board, figure, c.Id))
            .Select(c => new ChoiceOptionView(c.Id, FigureConditionHooks.ConditionName(rules.Room.Package, c.Id)));

    internal (FigureView Figure, string Previous, ChoiceOptionView[] Options)? ConditionReplacement()
    {
        var category = ArgText("category")!;
        if (EffectRuntime.Text(Value("condition.instance")) is not { } instance
            || EffectRuntime.Text(Value("condition.id")) is not { } id
            || !rules.Room.Package.Conditions.Any(c => c.Id == id && c.Category == category)
            || Board.Figures.Find(f => f.Id == state.Window.FigureId && EffectRuntime.InPlay(f)) is not { IsIncapacitated: false } figure
            || !StoryVisibility.CanSeeFigure(Board, figure.Id, Seat) || !CanReceiveCardEffect(figure)
            || !FigureDamage.Conditions(Board, figure).Any(c => c.Id == id && c.InstanceId == instance)
            || FigureConditionHooks.Retained(Board, rules.Room.Package, figure, id))
            return null;
        var options = AvailableConditions(figure, category).ToArray();
        return options.Length == 0 ? null : (figure, id, options);
    }

    private void ReplaceAppliedCondition()
    {
        if (ConditionReplacement() is not { } change)
            return;
        var (figure, previous, options) = change;
        var label = FigureConditionHooks.ConditionName(rules.Room.Package, previous);
        if (Pick("replaceCondition", options, $"{GroupDisplay.InSentence(rules.Room, Board, figure, Seat)}把{label}换成哪种状态？", figureId: figure.Id) is not { } id)
            return;

        FigureDamage.RemoveCondition(rules, figure.Id, previous);
        var changed = FigureDamage.AddCondition(rules, figure.Id, id);
        // 替换由牌本身执行，不再作为原棋子的又一次施加。
        FigureConditionHooks.NotifyConditionChanges(rules, changed, figure.Conditions, changed.Conditions);
        LogFigureResult(changed, $"弃置{label}，获得{ConditionLogName(id)}。");
        state.Changed = true;
    }

    private void GainConditions()
    {
        var count = Number("count");
        if (count == 0 || ResolveChoiceSeat() is not { } chooser
            || FigureTarget() is not { IsIncapacitated: false } figure
            || !StoryVisibility.CanSeeFigure(Board, figure.Id, chooser))
            return;

        var options = AvailableConditions(figure, ArgText("category")!).ToList();
        var grants = new List<EffectOp>();
        var total = Math.Min(options.Count, count);
        for (var i = 0; i < total; i++)
        {
            var id = Pick($"gainCondition:{i}", options.ToArray(),
                $"{GroupDisplay.InSentence(rules.Room, Board, figure, chooser)}的第{i + 1}/{total}个状态选哪种？", choosingSeat: chooser);
            if (id is null)
                return;
            options.RemoveAll(option => option.Id == id);
            grants.Add(new("applyCondition") { Arguments = EffectRuntime.Fields(("conditionId", id)) });
        }
        Insert(grants, figure.Id);
    }

    private void ApplyCondition()
    {
        if (FigureTarget() is not { IsIncapacitated: false } figure)
            return;
        var id = ArgText("conditionId")!;
        var requiresAttackDamage = Read<bool?>("requiresAttackDamage");
        var targetIsDefender = figure.Id == Reference("attack.target") && Reference("attack.targetKind") == "figure";
        if (requiresAttackDamage == true && !targetIsDefender && figure.Id != Reference("attack.attacker"))
            return;
        // 防守方的花电关键词默认等实伤。攻击方只有明确标记的关键词才等，直接获得状态的效果照常结算。
        if (requiresAttackDamage == true || targetIsDefender && requiresAttackDamage is null
                && state.Trigger.Timing is RuleTiming.AttackSurgeSpend or RuleTiming.AttackSurgeResolve)
        {
            var attackDuration = Read<DurationSpec>("duration");
            Output("attackCondition", ("targetId", figure.Id), ("conditionId", id),
                ("scope", attackDuration?.Type), ("period", attackDuration is null ? null : Period(attackDuration.Type)));
            return;
        }
        var previous = FigureDamage.Conditions(Board, figure);
        var changed = FigureDamage.AddCondition(rules, figure.Id, id);
        if (ReferenceEquals(changed, figure))
            return;
        FigureConditionHooks.NotifyConditionChange(rules, changed, id, applied: true, Source.FigureId, state.Window.AttackId);
        LogFigureResult(figure, $"获得{ConditionLogName(id)}。");
        if (Read<DurationSpec>("duration") is { } duration && previous.All(condition => condition.Id != id))
        {
            if (duration.Amount is > 1)
                throw new OperationError("状态只支持持续一个周期");
            var applied = FigureDamage.Conditions(Board, changed).Single(condition => condition.Id == id);
            Board.Effects.TimedConditions.Add(new(figure.Id, applied.InstanceId, duration.Type, Period(duration.Type)));
        }
        state.Changed = true;
    }

    private void RemoveCondition()
    {
        if (FigureTarget() is not { } figure)
            return;
        var id = ArgText("conditionId");
        if (id is null)
        {
            var chooser = Seat;
            if (ArgText("chooser") == "targetOwner")
            {
                chooser = figure.Owner;
                if (chooser is not ("p1" or "p2") || !StoryVisibility.Allows(Audience, chooser)
                    || !StoryVisibility.CanSeeFigure(Board, figure.Id, chooser))
                    return;
            }

            var options = RemovableConditions(rules, figure, ArgText("category"));
            id = Pick("removeCondition", options,
                $"{GroupDisplay.InSentence(rules.Room, Board, figure, Seat)}弃掉哪种状态？",
                optional: Arg("optional").ValueKind == JsonValueKind.True, choosingSeat: chooser);
        }
        if (id is not null)
            DiscardCondition(figure, id);
    }

    internal static ChoiceOptionView[] RemovableConditions(RuleBatchContext rules, FigureView figure, string? category) =>
        FigureDamage.Conditions(rules.Board, figure)
        .Where(condition => !FigureConditionHooks.Retained(rules.Board, rules.Room.Package, figure, condition.Id))
        .Where(condition => category is null || rules.Room.Package.Conditions.Any(
            definition => definition.Id == condition.Id && definition.Category == category))
        .Select(condition => new ChoiceOptionView(condition.Id,
            FigureConditionHooks.ConditionName(rules.Room.Package, condition.Id))).ToArray();

    private void DiscardConditionOrPower()
    {
        IEnumerable<ChoiceOptionView> Options(FigureView figure)
        {
            foreach (var condition in FigureDamage.Conditions(Board, figure))
                if (!FigureConditionHooks.Retained(Board, rules.Room.Package, figure, condition.Id))
                    yield return new("condition:" + condition.Id, FigureConditionHooks.ConditionName(rules.Room.Package, condition.Id));
            foreach (var marker in InstanceMarkers.Power)
                if (InstanceMarkers.Count(figure.Markers, marker.Id) > 0)
                    yield return new(marker.Id, marker.Label);
        }

        var target = Target(legal: item => item.Figure is { } f && CanReceiveCardEffect(f) && Options(f).Any(),
            prompt: $"用{PromptEffectLabel}让哪枚棋子弃掉状态或强化标记？", optional: Read<bool>("optional"));
        if (target?.Figure is not { } figure)
            return;
        var selected = Pick("discardItem", Options(figure).ToArray(),
            $"{GroupDisplay.InSentence(rules.Room, Board, figure, Seat)}弃掉哪种状态或强化标记？");
        if (selected is null)
            return;
        if (selected.StartsWith("condition:", StringComparison.Ordinal))
            DiscardCondition(figure, selected["condition:".Length..]);
        else if (FindMarkerFigure(figure.Id) is { } holder)
        {
            RemoveMarker(holder, selected, InstanceMarkers.Label(holder.Markers, selected), 1, "effect.result");
            state.Changed = true;
        }
    }

    private void DiscardCondition(FigureView figure, string id)
    {
        var changed = FigureDamage.RemoveCondition(rules, figure.Id, id);
        if (!ReferenceEquals(changed, figure))
        {
            FigureConditionHooks.NotifyConditionChange(rules, changed, id, applied: false, attackId: state.Window.AttackId);
            LogFigureResult(figure, $"弃置{ConditionLogName(id)}。");
        }
        state.Changed = true;
    }

    private void RemoveAllConditions()
    {
        state.Values["removedConditions.count"] = JsonSerializer.SerializeToElement(0);
        if (FigureTarget() is not { } figure)
            return;
        var category = ArgText("category");
        var conditions = FigureDamage.Conditions(Board, figure);
        var ids = rules.Room.Package.Conditions.Where(definition => definition.Category == category)
            .Select(definition => definition.Id).ToHashSet(StringComparer.Ordinal);
        var removed = conditions.Where(condition => (category is null || ids.Contains(condition.Id))
            && !FigureConditionHooks.Retained(Board, rules.Room.Package, figure, condition.Id)).ToArray();
        var removedInstances = removed.Select(condition => condition.InstanceId).ToHashSet(StringComparer.Ordinal);
        // 按实例清理到期记录。保留类别外的状态及其原有到期时间。
        Board.Effects.TimedConditions.RemoveAll(item => item.FigureId == figure.Id
            && removedInstances.Contains(item.InstanceId));
        if (removed.Length == 0)
            return;

        state.Values["removedConditions.count"] = JsonSerializer.SerializeToElement(removed.Length);
        var remaining = conditions.Where(condition => !removedInstances.Contains(condition.InstanceId)).ToArray();
        var changed = FigureDamage.SetConditions(Board, figure, remaining);
        rules.NoteFigure(figure, changed, Audience, Source.FigureId);
        foreach (var condition in removed)
            FigureConditionHooks.NotifyConditionChange(rules, changed, condition.Id, applied: false, attackId: state.Window.AttackId);
        var scope = category switch
        {
            "harmful" => "有害状态",
            "beneficial" => "有益状态",
            null => "状态",
            _ => "指定类别的状态"
        };
        LogFigureResult(figure, $"移除 {removed.Length} 项{scope}。");
        state.Changed = true;
    }

    private void ReduceDefeatPoints()
    {
        var groupId = Reference("defeat.groupId")!;
        var reductions = rules.DefeatPointReductions;
        reductions[groupId] = reductions.GetValueOrDefault(groupId) + Number("amount", 1);
        state.Changed = true;
    }

    private void Defeat()
    {
        if (FigureTarget() is not { } figure)
            return;
        var health = FigureRules.CurrentHealth(figure, FigureDamage.Unit(rules.Room.Package, figure));
        if (health <= 0)
            throw new OperationError("没有生命值的棋子不能被击败");
        FigureDamage.ApplyDamage(rules, figure.Id, Math.Max(1, health - figure.Damage), Audience,
            sourceFigureId: Source.FigureId, halfVictoryPoints: Read<bool>("halfVictoryPoints"), directDefeat: true);
        state.Changed = true;
    }
}

internal static partial class EffectRuntime
{
    private static void ExpireConditions(BoardState board)
    {
        var expired = board.Effects.TimedConditions.Where(item => !IsCurrentPeriod(board, item.Scope, item.Period)).ToArray();
        foreach (var item in expired)
        {
            if (board.Figures.Find(figure => figure.Id == item.FigureId) is { } figure)
            {
                var conditions = FigureDamage.Conditions(board, figure);
                var remaining = conditions.Where(condition => condition.InstanceId != item.InstanceId).ToArray();
                if (remaining.Length != conditions.Length)
                    FigureDamage.SetConditions(board, figure, remaining);
            }
            board.Effects.TimedConditions.Remove(item);
        }
    }
}
