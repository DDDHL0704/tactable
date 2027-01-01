using System.Globalization;
using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private RollView CurrentAttackRoll => board.Rolls.Single(roll => roll.Id == CurrentAttack.Id);

    private void UpdateAttackRoll(RollView roll, AttackResolution? resolution = null, SpentSurge[]? purchases = null)
    {
        if (roll.Steps is not null)
            roll = roll with { Steps = DescribeAttack(roll, resolution, purchases) };
        board.Rolls[board.Rolls.FindIndex(existing => existing.Id == roll.Id)] = roll;
    }

    private void ContinueAfterRoll(RuleBatchContext rules)
    {
        if (FinishIfParticipantLeft(rules, ContinueAfterRollAfterDefeat)
            || !RefreshRolledTarget(rules, ContinueAfterRollAfterDefeat))
            return;
        if (!PauseForAttackRerolls(rules, RuleTiming.AttackRoll))
            OfferReroll(rules);
    }

    private bool RefreshRolledTarget(RuleBatchContext rules, string resume)
    {
        var position = CurrentAttack.Position!;
        var attacker = board.Figures.Find(figure => figure.Id == CurrentAttack.AttackerId);
        var legal = false;
        if (attacker is not null && IsAttackFigure(attacker))
        {
            try
            {
                var geometry = TableGeometry.For(board, room.Package, attacker);
                var candidate = AssessTarget(geometry, attacker, CurrentAttackDefinition(attacker), position.Target,
                    weapon: CurrentAttack.Weapon, sight: CurrentAttack.Sight,
                    ignoreRange: CurrentAttack.TargetReplacementIgnoreRange);
                if (!RefreshPosition(rules, candidate, resume, out var updated))
                    return false;
                legal = updated is not null;
                if (updated is not null && updated != position)
                    SetAttackPosition(updated);
                if (position.Target.Kind == "door")
                    legal &= board.DoorObjects.GetValueOrDefault(position.Target.Id)?.InstanceId == CurrentAttackRoll.TargetInstanceId;
            }
            catch (OperationError)
            {
                // 掷骰时点的效果可能移除或替换目标，此时保留掷骰和可恢复效果。
            }
        }
        board.Attack = CurrentAttack with { TargetStillLegal = legal };
        return true;
    }

    private void OfferReroll(RuleBatchContext rules)
    {
        var roll = CurrentAttackRoll;
        var available = roll.Dice.Select((die, index) => (die, index))
            .Where(item => item.die.Pool == "attack" && !item.die.Rerolled).ToArray();
        if (CurrentAttack.Rerolls == 0 || available.Length == 0)
        {
            OfferModifierResponse(rules);
            return;
        }

        var maximum = CurrentMaxDamage(rules, seat, roll);
        rules.Ask(seat, RerollChoice, $"还可重掷{CurrentAttack.Rerolls}次，重掷哪颗攻击骰？",
            [.. available.SelectMany(item => RerollOptions(item.index, item.die, seat, false))
                .Select(option => option with { MaxDamage = maximum }),
                new(Pass, "结束重掷")], RerollChoice);
    }

    private IEnumerable<ChoiceOptionView> RerollOptions(int index, RollDie die, string chooser, bool showResult,
        bool allowReplacement = true)
    {
        var label = $"第 {index + 1} 颗，{DiceText([die], showResult: showResult)}";
        var original = Option(index, label) with { DieIndex = index };
        yield return original;
        if (!allowReplacement)
            yield break;
        var id = die.Pool == "attack" ? CurrentAttack.AttackerId
            : CurrentAttack.Position?.Target is { Kind: "figure" } target ? target.Id : null;
        if (board.Figures.Find(f => f.Id == id && f.Owner == chooser) is not { } owner)
            yield break;
        if (die.Pool == "attack" && StoryVisibility.CanSeeRoll(board, CurrentAttackRoll, chooser))
        {
            foreach (var zone in board.Zones.Where(zone => zone.Owner == chooser && zone.Kind == "play" && zone.Visibility == "all"))
            foreach (var card in zone.Cards)
            {
                if (!card.FaceUp || card.SecretOwner is not null
                    || CardLifecycle.UnavailableReason(CampaignCards.Lifecycle(board, zone, card)) is not null
                    || room.Package.Cards.FirstOrDefault(def => def.Id == card.DefId) is not { CanSetAttackRerollFace: true } source)
                    continue;
                foreach (var face in AttackDieFaces(index, includeCurrent: false))
                    yield return new($"face:{index}:{face.Id}:{card.Id}",
                        $"{label}，横置「{ContentName.Display(source.Name, source.NameZh)}」改为{face.Label}")
                        { DieIndex = index, DieId = die.DieId, Face = face.Face };
            }
        }
        if (ActionEngine.Unit(room, owner).CanReplaceRerollDie != true)
            yield break;
        foreach (var other in room.Package.Dice.Where(d => d.Pool == die.Pool && d.Id != die.DieId))
            yield return new($"{original.Id}:{other.Id}", $"{label}，换成{ContentName.Display(other.Name, other.NameZh)}重掷")
                { DieIndex = index, DieId = other.Id };
    }

    private (int Index, string? Replacement, int? Face) RerollSelection(string option)
    {
        if (option.StartsWith("face:", StringComparison.Ordinal))
        {
            // 选项已由当前待选限定。立即横置，连选多骰时不能再用同一张牌。
            var fields = option.Split(':', 4);
            var zone = board.Zones.Single(item => item.Cards.Any(card => card.Id == fields[3]));
            var index = zone.Cards.FindIndex(card => card.Id == fields[3]);
            zone.Cards[index] = CardLifecycle.Exhaust(CampaignCards.Lifecycle(board, zone, zone.Cards[index])).Card;
            return (ChoiceIndex(fields[1]), null, ChoiceIndex(fields[2]));
        }
        var parts = option.Split(':', 2);
        return (ChoiceIndex(parts[0]), parts.Length == 2 ? parts[1] : null, null);
    }

    private void ResolveReroll(RuleBatchContext rules, string option)
    {
        if (option == Pass)
        {
            OfferModifierResponse(rules);
            return;
        }

        var roll = CurrentAttackRoll;
        var (index, replacement, face) = RerollSelection(option);
        var die = roll.Dice[index];
        if (die.Rerolled || die.Pool != "attack" || CurrentAttack.Rerolls <= 0)
            throw new OperationError("这颗骰不能再重掷，换一颗");

        var dice = roll.Dice.ToArray();
        RerollAttackDie(rules, roll, dice, die, index, replacement, face);
        NoteReroll(index, seat, CurrentAttack.Weapon?.Label ?? "攻击重掷", die.Face, dice[index].Face);
        UpdateAttackRoll(roll with { Dice = dice });
        board.Attack = CurrentAttack with { Rerolls = CurrentAttack.Rerolls - 1 };
        if (!OfferRerollResponse(rules, roll, seat, [index], RerollChoice,
            replacements: replacement is null ? null : [index]))
            OfferReroll(rules);
    }

    private void RerollAttackDie(RuleBatchContext rules, RollView roll, RollDie[] dice, RollDie die, int index,
        string? replacement = null, int? face = null)
    {
        if (face is { } chosen)
        {
            dice[index] = die with { Face = chosen, Rerolled = true };
            rules.Log("effect.chooseDieFace",
                $"指定 {roll.Label} 的第 {index + 1} 颗重掷骰，{DiceText([die], showResult: true)} → {DiceText([dice[index]], showResult: true)}",
                roll.TargetAudience, summary: BattleReport.Die("指定", index, DiceText([die], true), DiceText([dice[index]], true)));
            return;
        }
        var draw = dice.Length + dice.Count(candidate => candidate.Rerolled);
        var rerolled = CastAttackDie(replacement ?? die.DieId, die.Pool, CurrentAttack.Seed, draw) with { Rerolled = true };
        dice[index] = rerolled;
        rules.Log(RerollChoice, $"重掷 {roll.Label} 的第 {index + 1} 颗骰，{DiceText([die], showResult: true)} → {DiceText([rerolled], showResult: true)}",
            roll.TargetAudience, summary: BattleReport.Die("重掷", index, DiceText([die], true), DiceText([rerolled], true)));
    }

    private const string AfterModifierResponse = "attack.pipeline.afterModifierResponse";

    private void OfferModifierResponse(RuleBatchContext rules)
    {
        // 规则参考手册第 5 页。重掷全部完成后，先结算插入移动，再应用修正。
        if (room.Mode == "skirmish" && CurrentAttack.TargetStillLegal && CurrentAttack.Position!.Target.Kind == "figure"
            && rules.Enqueue(RuleTiming.AttackBeforeModifiers, CurrentAttack.Id,
                JsonSerializer.SerializeToElement(AttackWindow(), Database.Json), AfterModifierResponse))
            return;
        BeginBeforeSurges(rules);
    }

    private void ResumeBeforeModifiers(RuleBatchContext rules)
    {
        // 沿用掷骰后的目标复核，保留原骰面和花费。重新选格也不能回到重掷阶段。
        if (!FinishIfParticipantLeft(rules, AfterModifierResponse) && RefreshRolledTarget(rules, AfterModifierResponse))
            BeginBeforeSurges(rules);
    }

    private void BeginBeforeSurges(RuleBatchContext rules)
    {
        ApplyAttackResultModifiers(rules);
        UpdateAttackRoll(RefreshResultConditions(rules, CurrentAttackRoll));
        EnqueueAttackWindow(rules, RuleTiming.AttackBeforeSurges);
    }

    private RollView RefreshResultConditions(RuleBatchContext rules, RollView roll)
    {
        if (CurrentAttack.ResultsLocked)
            return roll;

        // 重掷结束后按当前状态汇总，掷骰时已经确定的骰池照常保留。
        var offense = AttackResultModifier(rules, roll.AttackerFigureId, ConditionRollRole.Attack);
        var defense = AttackResultModifier(rules, roll.TargetFigureId, ConditionRollRole.Defense);
        var effects = CurrentAttack.EffectModifiers;
        board.Attack = CurrentAttack with
        {
            ResultSources = ResultSources(CurrentAttack.AttackerId, roll.TargetFigureId, CurrentAttack.Position!,
                roll.Modifiers.Block - (effects?.Block ?? 0), includeOffenseAccuracy: true)
        };
        return roll with
        {
            Modifiers = roll.Modifiers with
            {
                Surge = checked(offense.Surge + (effects?.Surge ?? 0)),
                Accuracy = checked(defense.Accuracy + offense.Accuracy + (effects?.Accuracy ?? 0)
                    + (CurrentAttack.Position?.Borrowed?.Accuracy ?? 0)
                    + (roll.AttackerFigureId is { } attackerId
                        ? EffectRuntime.AdjustStat(board, attackerId, "accuracy", 0) : 0)),
                Evade = checked(defense.Evade + (effects?.Evade ?? 0))
            }
        };
    }

    private SurgeDef[] TakeAddedSurges(RuleBatchContext rules) =>
        TakeAttackOutputs(rules, "addSurge")
            .Select(output => output.Arguments["ability"].Deserialize<SurgeDef>(Database.Json)!).ToArray();

    private void BeginSurgeChoices(RuleBatchContext rules)
    {
        ApplyGrantedSurges(rules);
        OfferSurge(rules);
    }

    private void ApplyGrantedSurges(RuleBatchContext rules)
    {
        // 重掷后的效果可以加能力。只在首次列出待选前写入，购买后按原编号继续结算。
        var added = TakeAddedSurges(rules);
        // 不同时点授予的次数上限只取最高值，额外次数才相加。
        var uses = TakeAttackOutputs(rules, "modifySurgeUses");
        if (added.Length > 0 || uses.Length > 0)
            board.Attack = CurrentAttack with
            {
                Surges = [.. CurrentAttack.Surges, .. added],
                GrantedSurgeUses = uses.Select(o => o.Arguments.TryGetValue("maxUses", out var max) ? max.GetInt32() : 0)
                    .DefaultIfEmpty().Max(),
                SurgeUseBonus = checked(CurrentAttack.SurgeUseBonus
                    + uses.Sum(o => o.Arguments.TryGetValue("amount", out var amount) ? amount.GetInt32() : 0))
            };
    }

    private bool SurgesPrevented() => CurrentAttack.SuppressAttackerAbilities && CurrentAttack.AddedSurges is not { Length: > 0 }
            || FigureConditionHooks.PreventsSurgeAbilities(room.Package, board.Figures.Find(f => f.Id == CurrentAttack.AttackerId));

    private void OfferSurge(RuleBatchContext rules)
    {
        ApplyAttackResultModifiers(rules);
        var roll = RefreshResultConditions(rules, CurrentAttackRoll);
        var prevented = SurgesPrevented();
        if (rules.PreviewAttack is { } run)
        {
            run.Result = Forecast(rules, roll, prevented);
            return;
        }
        var rest = CurrentAttack.NextSurgeIds;
        var abilities = SurgeAbilities(roll.Target!.Kind == "figure");
        var resolution = ResolveAttack(roll, abilities, CurrentAttack.Purchases);
        if (prevented || rest is [])
        {
            UpdateAttackTally(roll, resolution, abilities);
            CloseSurges(rules, resolution.Surges);
            return;
        }

        var contentSurges = FindContentSurges(rules, resolution.Surges.Remaining);
        bool Available(SurgeOption option) => option.CanSelect
            && !(CurrentAttack.ContentSurges?.TryGetValue(option.Ability.Id, out var effectId) == true
                && !contentSurges.ContainsKey(effectId));

        if (rest is [var nextId, ..] && resolution.Options.Any(o => o.Ability.Id == nextId && Available(o)))
        {
            // 上一项的响应、选人和重掷都已结束。续扣只认原单，不替玩家加项。
            UpdateAttackTally(roll, resolution, abilities);
            board.Attack = CurrentAttack with { NextSurgeIds = rest[1..] };
            ResolveSurge(rules, nextId);
            return;
        }

        // 逐项续问或余单失效重问。增援等操作可能让原来没有目标的能力刚好能用。
        if (RegisterContentSurges(contentSurges.Values, resolution.Surges.Remaining))
        {
            abilities = SurgeAbilities(roll.Target.Kind == "figure");
            resolution = ResolveAttack(roll, abilities, CurrentAttack.Purchases);
        }
        UpdateAttackTally(roll, resolution, abilities);
        var options = resolution.Options.Where(Available).ToArray();
        if (options.Length == 0)
        {
            CloseSurges(rules, resolution.Surges);
            return;
        }
        if (rest is null && CanSkipSurges(rules, roll, resolution, abilities, options))
        {
            board.Attack = CurrentAttack with { SkippedSurges = true };
            CloseSurges(rules, resolution.Surges);
            return;
        }

        var prompt = rest is null ? $"剩 {resolution.Surges.Remaining} 电，按什么顺序花？"
            : $"下一项已不能用，剩 {resolution.Surges.Remaining} 电怎么花？";
        var buttons = options.Select(option =>
        {
            var ability = option.Ability;
            var source = CurrentAttack.ContentSurges!.TryGetValue(ability.Id, out var effectId)
                ? contentSurges.GetValueOrDefault(effectId) : null;
            var previewRoll = effectId is null ? roll : source is null ? null : PreviewContentSurge(roll, source.Definition);
            var next = previewRoll is null ? null : ResolveAttack(previewRoll, abilities,
                [.. CurrentAttack.Purchases, ability.Id], resolution.Surges with { Spent = 0 });
            var label = SurgeLabel(CurrentAttack, ChoiceIndex(ability.Id), publicOnly: false);
            return new ChoiceOptionView(ability.Id, $"花 {ability.Cost} 点：{label}")
            {
                SurgeCost = ability.Cost,
                NoEffectReason = SurgeWarning(rules, ability, source, next),
                SurgeUsesLeft = ability.MaxUses - CurrentAttack.Purchases.Count(id => id == ability.Id),
                SurgeLabel = label,
                SurgeOnly = effectId is null ? SoleSurgeBenefit(ability.Effects) : null,
                Preview = next?.SummaryZh,
                Source = source is null ? null : ChoiceSource.Of(rules, source, seat)
            };
        }).Append(new(Pass, "跳过"));
        // 只排按钮，不改能力编号、购买资格或玩家指定的结算顺序。
        rules.Ask(seat, SurgeChoice, prompt, buttons.OrderBy(o => o.NoEffect ? 2 : o.Id == Pass ? 1 : 0).ToArray(), SurgeChoice);
    }

    // 只有这两种收益才可用当前骰卡判断是否白花。脚本效果或附带其他收益的不能这样推断。
    internal static string? SoleSurgeBenefit(SurgeEffects effects)
    {
        if ((effects with { Accuracy = 0, Pierce = 0 }) != new SurgeEffects())
            return null;
        return (effects.Accuracy, effects.Pierce) switch
        {
            (> 0, 0) => "accuracy",
            (0, > 0) => "pierce",
            (> 0, > 0) => "accuracyPierce",
            _ => null
        };
    }

    private string SurgeLabel(AttackState state, int index, bool publicOnly)
    {
        bool Visible(int position)
        {
            if (!publicOnly)
                return true;
            var id = position.ToString(CultureInfo.InvariantCulture);
            return state.ContentSurges?.ContainsKey(id) != true || state.PublicContentSurges.Contains(id);
        }

        // 公开明细既不能写出暗牌名称，也不能通过编号透露还有同名暗牌。
        if (!Visible(index))
            return "电能力";

        var definition = state.Surges[index];
        var label = SurgeName(definition, index);
        var matches = 0;
        var ordinal = 0;
        for (var i = 0; i < state.Surges.Length; i++)
        {
            if (state.Surges[i] != definition || !Visible(i))
                continue;
            matches++;
            if (i == index)
                ordinal = matches;
        }
        return matches > 1 ? $"{label}（第 {ordinal} 项）" : label;
    }

    private string SurgeName(SurgeDef definition, int index)
    {
        var text = (definition.TextZh ?? definition.Text)?.Trim().TrimEnd('。', '.', '，', ',').TrimEnd();
        if (!string.IsNullOrWhiteSpace(text))
            return text;

        var benefits = new List<string>();
        if (definition.Damage != 0) benefits.Add($"{definition.Damage:+0;-0}【伤害】");
        if (definition.Pierce != 0) benefits.Add($"穿透 {definition.Pierce}");
        if (definition.Accuracy != 0) benefits.Add($"{definition.Accuracy:+0;-0}【距离】");
        if (definition.Blast != 0) benefits.Add($"爆炸 {definition.Blast}");
        if (definition.Cleave != 0) benefits.Add($"顺劈 {definition.Cleave}");
        if (definition.RecoverDamage != 0) benefits.Add($"恢复 {definition.RecoverDamage} 点伤害");
        if (definition.RecoverStrain != 0) benefits.Add($"恢复 {definition.RecoverStrain} 点疲劳");
        if (definition.Condition is { } condition)
            benefits.Add($"{(definition.ConditionOnAttacker ? "自身获得" : "目标获得")}{FigureConditionHooks.ConditionName(room.Package, condition)}");
        return benefits.Count == 0 ? $"效果 {index + 1}" : string.Join("，", benefits);
    }

    private ConditionModifier AttackResultModifier(RuleBatchContext rules, string? figureId, ConditionRollRole role)
    {
        if (board.Figures.Find(figure => figure.Id == figureId) is not { Defeated: false, IsWithdrawn: false } figure)
            return new(role);
        var modifier = FigureConditionHooks.ResultModifiers(rules, figure.Id, role);
        return modifier.Accuracy < 0 && AttackScenario?.Script?.IgnoreAccuracyPenalties == true
            ? modifier with { Accuracy = 0 } : modifier;
    }

    private bool CanSkipSurges(RuleBatchContext rules, RollView roll, AttackResolution resolution,
        SurgeAbility[] abilities, SurgeOption[] options)
    {
        if (!StoryVisibility.CanSeeRoll(board, roll, null) || CurrentAttack.ContentSurges is { Count: > 0 }
            || CurrentAttack.DamageReplacement is not null || resolution.Outcome is not { } baseline
            || options.Any(o => (o.Ability.Effects with { Damage = 0, Accuracy = 0, Pierce = 0 }) != new SurgeEffects())
            || rules.HasExtraAttackHooks || EffectRuntime.MayChangeSurgeResult(rules,
                baseline.MissReason == AttackMissReason.Dodge, roll.Modifiers.Pierce != 0 || abilities.Any(a => a.Effects.Pierce != 0)))
            return false;

        // 只剩可交换的数值项。按编号不降枚举，保留重复购买，不重复排列。
        // 两项单买都没用，合起来也可能刚好够距离或破防。算不完就照问。
        var selected = CurrentAttack.Purchases.ToList();
        var budget = 128;
        return Unchanged(0, resolution);

        bool Unchanged(int start, AttackResolution current)
        {
            for (var i = start; i < options.Length; i++)
            {
                var id = options[i].Ability.Id;
                if (!current.Options.Any(o => o.Ability.Id == id && o.CanSelect))
                    continue;
                if (--budget < 0)
                    return false;
                selected.Add(id);
                var next = ResolveAttack(roll, abilities, [.. selected]);
                if (next.Outcome is not { } result || result.Hit != baseline.Hit || result.Damage != baseline.Damage
                    || !Unchanged(i, next))
                    return false;
                selected.RemoveAt(selected.Count - 1);
            }
            return true;
        }
    }

    internal void SetSurgeOrder(RuleBatchContext rules, PendingChoice choice, string first, string[]? rest)
    {
        if (first == Pass && rest is { Length: > 0 })
            throw new OperationError("结束花电后不能再选能力");
        if (first != Pass)
            ValidateSurgeOrder(rules, choice, [first, .. rest ?? []]);
        board.Attack = CurrentAttack with { NextSurgeIds = rest };
    }

    // 交单和只读预计共用同一份选项、次数、费用和目标校验。旧待选也要按当前桌面复核。
    private (AttackResolution Total, Dictionary<string, (ActiveEffect Source, int Extra)> Scripts) ValidateSurgeOrder(
        RuleBatchContext rules, PendingChoice choice, string[] order, bool includeOptions = false)
    {
        var offered = choice.Options.Select(option => option.Id).ToHashSet(StringComparer.Ordinal);
        if (order.Any(id => id == Pass || !offered.Contains(id)))
            throw new OperationError("请只选本次可用的电能力");
        var roll = CurrentAttackRoll;
        var abilities = SurgeAbilities(roll.Target!.Kind == "figure");
        string[] purchases = [.. CurrentAttack.Purchases, .. order];
        var total = ResolveAttack(roll, abilities, purchases);
        if (CurrentAttack.ContentSurges is not { Count: > 0 } ids || !includeOptions && !order.Any(ids.ContainsKey))
            return (total, []);

        // 只发现一次来源。每次选购都用排到该项时的余额筛选合法目标，已付项不重复计价。
        var candidates = ContentSurgeCandidates(rules).DistinctBy(c => c.Source.Id).ToDictionary(c => c.Source.Id);
        var scripts = new Dictionary<string, (ActiveEffect Source, int Extra)>();
        var initial = total.Surges.Remaining + order.Sum(id => CurrentAttack.Surges[ChoiceIndex(id)].Cost);
        var remaining = initial;
        foreach (var id in order)
        {
            if (Check(id, remaining, out var cost) is { } reason)
                throw new OperationError(reason);
            remaining -= cost;
        }
        if (includeOptions)
        {
            // 每个追加项独立试算，不消耗同一排其他按钮的预算。
            total = total with { Options = total.Options.Select(AfterOrder).ToArray() };
        }
        return (total, scripts);

        SurgeOption AfterOrder(SurgeOption option)
        {
            var ability = option.Ability;
            if (!offered.Contains(ability.Id) || !option.CanSelect && purchases.Count(id => id == ability.Id) >= ability.MaxUses)
                return option;
            return option with { Reason = Check(ability.Id, remaining, out _) };
        }

        string? Check(string id, int balance, out int cost)
        {
            cost = CurrentAttack.Surges[ChoiceIndex(id)].Cost;
            if (!ids.TryGetValue(id, out var sourceId))
                return cost > balance ? $"还差{cost - balance}电" : null;
            if (candidates.TryGetValue(sourceId, out var candidate))
            {
                if (candidate.ExtraCost(balance) is { } extra)
                {
                    cost += extra;
                    scripts[id] = (candidate.Source, extra);
                    return null;
                }
                // 开单余额只用于说明差额，不能据此放行。
                if (balance < initial && candidate.ExtraCost(initial) is { } minimum && cost + minimum > balance)
                    return minimum > 0 ? $"部署或增援还差{cost + minimum - balance}电" : $"还差{cost - balance}电";
            }
            return "这项电能力已没有合法目标或不能使用，请重新选择";
        }
    }

    private void ResolveSurge(RuleBatchContext rules, string option)
    {
        if (option == Pass)
        {
            CloseSurges(rules, FinalAttackResolution().Surges);
            return;
        }

        var surges = FinalAttackResolution().Surges;
        var attack = CurrentAttack;
        var definition = attack.Surges[ChoiceIndex(option)];
        var effectId = attack.ContentSurges?.GetValueOrDefault(option);
        // 效果可以暂停。先保存本次花费，后续窗口沿用确认时的电预算。
        board.Attack = attack with
        {
            Purchases = [.. attack.Purchases, option],
            // 花费期间骰面已定。后置效果仍用购买时的数据，即使原骰已离开历史。
            SurgePurchaseIcons = attack.SurgePurchaseIcons ?? (effectId is null ? null : SnapshotAttackDieIcons()),
            ClosedSurges = surges with { Spent = 0 }
        };
        // 购买效果可能先问目标。此时只有费用已确定，不提前改写结算结果。
        if (CurrentAttackRoll is { Steps: { } steps } roll)
        {
            var label = SurgeLabel(attack, ChoiceIndex(option), publicOnly: true);
            var benefit = SurgeAbilities(roll.Target!.Kind == "figure").Single(a => a.Id == option).Effects;
            UpdateAttackRoll(roll, purchases: [.. steps.SurgesSpent,
                new(label, definition.Cost, benefit.Damage, benefit.Pierce, benefit.Accuracy)]);
        }
        var window = AttackWindow() with { PurchasedEffectId = effectId };
        window.Values!.Add("attack.surgeCost", JsonSerializer.SerializeToElement(definition.Cost));
        window.Values.Add("attack.cleaveCandidates", JsonSerializer.SerializeToElement(CleaveCandidates()
            .Where(item => item.Target.Kind == "figure").Select(item => item.Target.Id).ToArray()));
        EffectRuntime.Enqueue(rules, RuleTiming.AttackSurgeSpend,
            $"{CurrentAttack.Id}:surge:{CurrentAttack.Purchases.Length}:{option}", window);
    }

    private Dictionary<string, JsonElement> SnapshotAttackDieIcons()
    {
        var values = new Dictionary<string, JsonElement>();
        var dice = CurrentAttackRoll.Dice;
        foreach (var pool in new[] { "attack", "defense" })
        {
            var faces = dice.Where(die => die.Pool == pool).Select(Face).ToArray();
            foreach (var icon in new[] { "accuracy", "damage", "surge", "block", "evade", "dodge" })
                values.Add($"attack.rolled.{pool}.{icon}", JsonSerializer.SerializeToElement(faces.Sum(face => IconCount(face, icon))));
        }
        return values;
    }

    private Dictionary<string, ActiveEffect> FindContentSurges(RuleBatchContext rules, int remainingSurges) =>
        ContentSurgeCandidates(rules).Where(c => c.ExtraCost(remainingSurges) is not null)
            .Select(c => c.Source).DistinctBy(s => s.Id).ToDictionary(s => s.Id);

    private IEnumerable<(ActiveEffect Source, Func<int, int?> ExtraCost)> ContentSurgeCandidates(RuleBatchContext rules)
    {
        if (CurrentAttack.SuppressAttackerAbilities)
            yield break;
        var data = JsonSerializer.SerializeToElement(AttackWindow(), Database.Json);
        foreach (var timing in new[] { RuleTiming.AttackSurgeSpend, RuleTiming.AttackSurgeResolve,
                     RuleTiming.AttackSurgeAfter })
        {
            var trigger = new RuleTrigger(timing, CurrentAttack.Id, data, seat);
            foreach (var candidate in EffectRuntime.AttackSurgeOptions(rules, trigger))
                yield return candidate;
        }
    }

    private bool RegisterContentSurges(IEnumerable<ActiveEffect> sources, int remainingSurges)
    {
        var attack = CurrentAttack;
        var ids = new Dictionary<string, string>(attack.ContentSurges ?? []);
        var known = ids.Values.ToHashSet(StringComparer.Ordinal);
        var definitions = attack.Surges.ToList();
        var shown = attack.PublicContentSurges.ToList();
        foreach (var source in sources)
        {
            // 有些能力暂时失效后还会回来，原编号还被已购项、攻击后效果和余单引用。
            if (!known.Add(source.Id))
                continue;
            var effect = source.Definition;
            var id = definitions.Count.ToString(CultureInfo.InvariantCulture);
            ids.Add(id, source.Id);
            if (!source.Hidden && source.Definition.Visibility is null or "all")
                shown.Add(id);
            definitions.Add(new(effect.Cost!.Amount, 0, 0, effect.Text)
            {
                // 攻击结算后的效果不能回补本次购买预算。只放开该项，不改变其他能力的上限。
                MaxUses = effect.Cost.Repeatable ? Math.Max(1, remainingSurges / effect.Cost.Amount) : 1,
                TextZh = source.AbilityName ?? effect.TextZh ?? effect.Text ?? source.Label
            });
        }
        if (attack.ContentSurges is not null && definitions.Count == attack.Surges.Length)
            return false;
        board.Attack = attack with { Surges = [.. definitions], ContentSurges = ids, PublicContentSurges = [.. shown] };
        return definitions.Count != attack.Surges.Length;
    }

    private void EnqueueSurgeResolution(RuleBatchContext rules, RuleTrigger trigger) =>
        EffectRuntime.Enqueue(rules, RuleTiming.AttackSurgeResolve, trigger.Key,
            EffectRuntime.ReadWindow(rules, trigger));

    private void ContinueAfterSurge(RuleBatchContext rules)
    {
        if (!PauseForAttackRerolls(rules, RuleTiming.AttackSurgeResolve))
            OfferSurge(rules);
    }

    private void CloseSurges(RuleBatchContext rules, SurgeTally surges)
    {
        // 后续攻防窗口还能改骰面或结果，已支付的电仍按支付时的结果结算。
        board.Attack = CurrentAttack with { ClosedSurges = surges with { Spent = 0 }, NextSurgeIds = null };
        EnqueueAttackWindow(rules, RuleTiming.DefenseResolve);
    }

    private void ContinueAfterDefense(RuleBatchContext rules)
    {
        if (PauseForAttackRerolls(rules, RuleTiming.DefenseResolve))
            return;
        ApplyAttackResultModifiers(rules);
        var window = AttackWindow();
        rules.ApplyAccuracyRequirements(new(RuleTiming.AttackResolve, CurrentAttack.Id,
            JsonSerializer.SerializeToElement(window, Database.Json), rules.Seat));
        // 穿透和电已定。只给这一轮询问算净伤害，后续效果和伤害替代仍由正式结算处理。
        var roll = CurrentAttackRoll;
        var outcome = ResolveAttack(roll, SurgeAbilities(roll.Target!.Kind == "figure"), CurrentAttack.Purchases).Outcome!;
        window.Values!["attack.netDamage"] = JsonSerializer.SerializeToElement(HarmsPrimary(outcome) ? outcome.Damage : 0);
        EffectRuntime.Enqueue(rules, RuleTiming.AttackResolve, CurrentAttack.Id, window);
    }

    private void ContinueAfterAttackResolve(RuleBatchContext rules)
    {
        // 重掷后的攻防效果也可能移动防守者，伤害结算前再核对一次。
        if (PauseForAttackRerolls(rules, RuleTiming.AttackResolve)
            || CurrentAttack.TargetStillLegal && CurrentAttack.Position!.Target.Kind == "figure"
                && !RefreshRolledTarget(rules, RuleTiming.AttackResolve))
            return;
        ApplyAttackResultModifiers(rules);
        var roll = CurrentAttackRoll;
        var abilities = SurgeAbilities(roll.Target!.Kind == "figure");
        var resolution = ResolveAttack(roll, abilities, CurrentAttack.Purchases);
        UpdateAttackTally(roll, resolution, abilities);
        // 电和攻防修正已定，后续效果共享可扣减的爆炸值。
        board.Attack = CurrentAttack with { RemainingBlast = resolution.Outcome!.Blast?.DamagePerTarget ?? 0 };
        EnqueueAttackWindow(rules, RuleTiming.AttackDamage);
    }

    private void ContinueAfterAttackDamage(RuleBatchContext rules)
    {
        var replacement = TakeAttackOutputs(rules, "replaceDamage").FirstOrDefault();
        if (replacement is not null)
            board.Attack = CurrentAttack with
            {
                DamageReplacement = replacement.Arguments["resource"].GetString(),
                DamageReplacementLabel = replacement.Source?.AttackLabel(CurrentAttack)
            };
        // 承伤响应也能移动防守者。只续跑测量和结算，保留已消费的替代与爆炸扣减。
        if (CurrentAttack.TargetStillLegal && CurrentAttack.Position!.Target.Kind == "figure"
            && !RefreshRolledTarget(rules, RuleTiming.AttackDamage))
            return;
        var resolution = FinalAttackResolution();
        var roll = CurrentAttackRoll;
        UpdateAttackTally(roll, resolution, SurgeAbilities(roll.Target!.Kind == "figure"));
        // 相邻英雄可能把物件伤害完全抵消。先检定，再决定是否询问顺劈和结算爆破。
        var state = CurrentAttack;
        var target = state.Position!.Target;
        if (target.Kind != "figure" && state.DamageReplacement is null && resolution.Outcome!.Damage > 0)
        {
            var token = target.Kind == "token" ? board.Tokens.Find(t => t.Id == target.Id) : null;
            var door = target.Kind == "door" ? DoorObjects.Find(board, DoorObjects.Groups(room, board), target.Id) : null;
            var defense = (token?.AttackRules ?? board.DoorObjects.GetValueOrDefault(target.Id)?.AttackRules)?.Defense;
            if (defense?.AdjacentHeroTest is { } attribute
                && QueueObjectGuard(rules, token, door, target, resolution.Outcome.Damage, "attack",
                    StoryVisibility.Intersect(roll.TargetAudience, AttackAudience(state.AttackerId, target)),
                    state.AttackerId, state.Id, attribute))
                return;
        }
        OfferCleave(rules, resolution);
    }

    private AttackResolution FinalAttackResolution()
    {
        var roll = CurrentAttackRoll;
        var result = ResolveAttack(roll, SurgeAbilities(roll.Target!.Kind == "figure"), CurrentAttack.Purchases);
        if (result.Outcome is not { } outcome)
            return result;
        outcome = outcome with
        {
            RecoverStrain = checked(outcome.RecoverStrain + CurrentAttack.RecoverStrain)
        };
        if (CurrentAttack.RemainingBlast is not { } remaining || outcome.Blast is not { } blast
            || remaining >= blast.DamagePerTarget)
            return result with { Outcome = outcome };

        outcome = outcome with { Blast = remaining > 0 ? blast with { DamagePerTarget = remaining } : null };
        return result with
        {
            Outcome = outcome, SummaryZh = AttackResolver.Describe(outcome, result.Surges)
        };
    }

    private SurgeAbility[] SurgeAbilities(bool figureTarget) =>
        CurrentAttack.Surges.Select((definition, index) => new SurgeAbility(
            index.ToString(CultureInfo.InvariantCulture), definition.Cost,
            new(definition.Damage, definition.Pierce, definition.Accuracy,
                definition.Condition is { } condition && (figureTarget || definition.ConditionOnAttacker)
                    ? new(condition, definition.ConditionOnAttacker ? AttackConditionTarget.Attacker : AttackConditionTarget.Defender) : null,
                definition.RecoverDamage, definition.RecoverStrain, definition.Blast, definition.Cleave),
            checked(Math.Max(definition.MaxUses, CurrentAttack.GrantedSurgeUses) + CurrentAttack.SurgeUseBonus)))
            .Select(ability => CurrentAttack.ResultsLocked
                ? ability with { Effects = ability.Effects with { Damage = 0, Accuracy = 0, Pierce = 0 } }
                : ability)
            .Where(ability => ability.Effects != new SurgeEffects()
                || CurrentAttack.ContentSurges?.ContainsKey(ability.Id) == true)
            // 关键词被取消后保留原能力和费用，已购买的电仍能正常结算。
            .Select(ability => ability with { Effects = WithoutSuppressedKeywords(ability.Effects) }).ToArray();

    private SurgeEffects WithoutSuppressedKeywords(SurgeEffects effects)
    {
        var suppressed = CurrentAttack.SuppressedKeywords;
        return suppressed.Length == 0 ? effects : effects with
        {
            Pierce = suppressed.Contains("pierce") ? 0 : effects.Pierce,
            Blast = suppressed.Contains("blast") ? 0 : effects.Blast,
            Cleave = suppressed.Contains("cleave") ? 0 : effects.Cleave,
            Condition = effects.Condition is { } condition && suppressed.Contains($"condition.{condition.Id}")
                ? null : effects.Condition
        };
    }

    private int EffectivePierce(RollModifiers modifiers) =>
        CurrentAttack.SuppressedKeywords.Contains("pierce") ? 0 : modifiers.Pierce;

    private AttackResolution ResolveAttack(RollView roll, SurgeAbility[] abilities, string[] purchases,
        SurgeTally? closedSurges = null)
    {
        var modifiers = roll.Modifiers;
        var measure = roll.Measure!;
        var fundedSurges = closedSurges ?? CurrentAttack.ClosedSurges;
        fundedSurges = fundedSurges is { } tally
            ? tally with { Spent = checked(tally.Spent + CurrentAttack.SurgeFundedDeploymentSpent) }
            : CurrentAttack.SurgeFundedDeploymentSpent > 0
                ? new SurgeTally(0, 0, CurrentAttack.SurgeFundedDeploymentSpent)
                : null;
        var blast = CurrentAttack.SuppressedKeywords.Contains("blast") ? 0 : CurrentAttack.AddedBlast;
        var result = AttackResolver.Resolve(roll.Dice.Where(die => die.Pool == "attack").Select(Face).ToArray(),
            roll.Dice.Where(die => die.Pool == "defense").Select(Face).ToArray(),
            new(modifiers.Damage, modifiers.Surge, modifiers.Accuracy, modifiers.Block, modifiers.Evade,
                EffectivePierce(modifiers), modifiers.Dodge, blast),
            abilities, purchases, measure.Ranged && CurrentAttack.FixedAccuracy is { } fixedAccuracy
                ? fixedAccuracy : measure.Distance!.Value, measure.Ranged,
            closedSurges: fundedSurges, additionalCleave: CurrentAttack.Cleave,
            suppressCleave: CurrentAttack.SuppressedKeywords.Contains("cleave", StringComparer.Ordinal),
            forcedMiss: CurrentAttack.ForcedMiss, minimumAccuracy: CurrentAttack.MinimumAccuracy);
        if (result.Rejection is { } rejection)
            throw new OperationError(rejection.Reason);
        if (CurrentAttack.TargetStillLegal)
            return result;

        var missed = result.Outcome! with
        {
            MissReason = AttackMissReason.InvalidTarget, Damage = 0, Conditions = [], Blast = null, Cleave = null
        };
        return result with { Outcome = missed, SummaryZh = AttackResolver.Describe(missed, result.Surges) };
    }

    private void UpdateAttackTally(RollView roll, AttackResolution resolution, SurgeAbility[] abilities)
    {
        var state = CurrentAttack;
        var purchased = state.Purchases.Select(id => abilities.Single(ability => ability.Id == id)).ToArray();
        var effects = purchased.Select(ability => ability.Effects).ToArray();
        var attack = roll.Dice.Where(die => die.Pool == "attack").Select(Face).ToArray();
        var defense = roll.Dice.Where(die => die.Pool == "defense").Select(Face).ToArray();
        var modifiers = roll.Modifiers;
        var outcome = resolution.Outcome!;
        var surges = resolution.Surges;
        var details = new List<string>();
        if (state.ClosedSurges is null)
        {
            // 保存确认花费前的骰面和修正。防御窗口之后的重掷只影响攻击的其余结果。
            board.Attack = state with
            {
                SurgeSources = $"攻击骰电 {attack.Sum(face => face.Surge)}，修正{Signed(modifiers.Surge)}。"
                    + $"防御骰抗电 {defense.Sum(face => face.Evade)}，修正{Signed(modifiers.Evade)}。"
            };
        }
        details.Add($"{CurrentAttack.SurgeSources}电 {surges.Total}，抗电抵掉 {surges.Evaded}，"
            + $"花费 {surges.Spent}，剩余 {surges.Remaining}。");
        if (state.SkippedSurges)
            details.Add($"剩 {surges.Remaining} 电，花了也不改变结果");
        foreach (var ability in purchased)
        {
            var label = SurgeLabel(state, ChoiceIndex(ability.Id), publicOnly: true);
            details.Add($"花 {ability.Cost} 点电，使用「{label}」。");
        }
        if (outcome.RequiredAccuracy is { } requiredAccuracy)
        {
            details.Add($"距离 {attack.Sum(face => face.Accuracy)}（骰面）{Signed(modifiers.Accuracy)}（修正）"
                + $"{Signed(effects.Sum(effect => effect.Accuracy))}（电能力）= {outcome.Accuracy}，需要 {requiredAccuracy}。");
        }
        if (outcome.Hit)
        {
            details.Add($"伤害 {attack.Sum(face => face.Damage)}（骰面）{Signed(modifiers.Damage)}（修正）"
                + $"{Signed(effects.Sum(effect => effect.Damage))}（电能力）。"
                + $"格挡 {defense.Sum(face => face.Block)}（骰面）{Signed(modifiers.Block)}（修正）。"
                + $"穿透 {EffectivePierce(modifiers)}（修正）{Signed(effects.Sum(effect => effect.Pierce))}（电能力）抵消格挡。"
                + $"结算 {outcome.Damage} 点伤害。");
        }
        else
            details.Add(resolution.SummaryZh.Split('。', 2)[0] + "。");
        UpdateAttackRoll(roll with
        {
            AttackDetails = [.. details],
            MissReason = outcome.MissReason == AttackMissReason.ForcedMiss ? "effect" : null,
            RequiredAccuracy = state.FixedAccuracy.HasValue && roll.Measure is { Ranged: true }
                || state.MinimumAccuracy > 0
                && (roll.Measure is not { Ranged: true } measure || state.MinimumAccuracy > measure.Distance)
                    ? outcome.RequiredAccuracy : null,
            Modifiers = modifiers with { SurgeSpent = surges.Spent },
            Tally = new(checked(attack.Sum(face => face.Damage) + modifiers.Damage + effects.Sum(effect => effect.Damage)),
                resolution.Surges.Total, outcome.Accuracy, checked(defense.Sum(face => face.Block) + modifiers.Block),
                checked(defense.Sum(face => face.Evade) + modifiers.Evade),
                Math.Max(0, checked(defense.Sum(face => face.Dodge) + modifiers.Dodge)),
                resolution.Surges.Remaining, outcome.Damage, outcome.Hit)
        }, resolution, purchased.Select(a =>
                new SpentSurge(SurgeLabel(state, ChoiceIndex(a.Id), publicOnly: true), a.Cost,
                    a.Effects.Damage, a.Effects.Pierce, a.Effects.Accuracy)).ToArray());
    }

    private static string Signed(int value) => value < 0 ? $" - {-(long)value}" : $" + {value}";

    private void OfferCleave(RuleBatchContext rules, AttackResolution resolution)
    {
        var state = CurrentAttack;
        var outcome = resolution.Outcome!;
        var index = state.CleaveChoices.Length;
        var amounts = state.CleaveAmounts(outcome);
        var count = amounts.Length;
        if (!HarmsPrimary(outcome) || state.SuppressedKeywords.Contains("cleave") || index >= count)
        {
            FinishAttack(rules, resolution);
            return;
        }

        // 先选完全部目标再统一结算攻击。跳过也占一个位置，续跑时不会重复询问。
        var candidates = index == 0 ? CleaveCandidates().ToArray() : state.Candidates;
        if (candidates.Length == 0)
        {
            FinishAttack(rules, resolution);
            return;
        }

        board.Attack = state with { Candidates = candidates };
        var prompt = count == 1 ? "顺劈伤害给谁？" : $"第{index + 1}/{count}次顺劈，谁受{amounts[index]}伤害？";
        rules.Ask(seat, CleaveChoice, prompt,
            [.. candidates.Select(TargetOption), new(Pass, "跳过")],
            CleaveChoice);
    }

    private IEnumerable<AttackCandidate> CleaveCandidates()
    {
        var attacker = board.Figures.Find(figure => figure.Id == CurrentAttack.AttackerId);
        if (attacker is null || !IsAttackFigure(attacker))
            return [];
        var attack = CurrentAttackDefinition(attacker);
        var geometry = TableGeometry.For(board, room.Package, attacker);
        return AvailableAttackTargets(geometry, attacker, attack, CurrentAttack.Position!.Target,
                figuresOnly: CurrentAttack.AttackOverride?.Unarmed == true, weapon: CurrentAttack.Weapon)
            .Where(candidate => candidate.Positions.Length > 0);
    }

    private void ResolveCleave(RuleBatchContext rules, string option)
    {
        var target = option == Pass ? null : CurrentAttack.Candidates[ChoiceIndex(option)].Target;
        board.Attack = CurrentAttack with { CleaveChoices = [.. CurrentAttack.CleaveChoices, target] };
        OfferCleave(rules, FinalAttackResolution());
    }
}
