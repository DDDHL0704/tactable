using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private const string EffectRerollChoice = "attack.effectReroll";
    private sealed record EffectReroll(EffectOutput Output, int Remaining, string Timing, bool WithinWindow = false)
    {
        public int CheckedDice { get; init; }
        public string? Roller { get; init; }
        public Dictionary<int, string> Replacements { get; init; } = [];
        public Dictionary<int, int> Faces { get; init; } = [];
        public int[] Selected { get; init; } = [];
    }
    private static readonly string[] DicePoolOutputs = ["addDie", "removeDie", "replaceDie", "setDiceFromAttribute"];

    internal static string[] PreviewAttackDicePool(RuleBatchContext rules, string? attackId, string pool)
    {
        if (rules.Board.Attack is not { Position: { } position } state || attackId != state.Id)
            return [];
        var actions = ResumeAttack(rules);
        if (rules.Board.Figures.Find(figure => figure.Id == state.AttackerId && IsAttackFigure(figure)) is not { } attacker)
            return [];
        var defender = position.Target.Kind == "figure"
            ? rules.Board.Figures.Find(figure => figure.Id == position.Target.Id && IsAttackFigure(figure))
            : null;
        if (position.Target.Kind == "figure" && defender is null)
            return [];
        var outputs = rules.EffectOutputs.Where(output => actions.MatchesAttackOutput(output, DicePoolOutputs)).ToArray();
        var (attack, defense, _, _) = actions.AttackDicePools(rules, attacker,
            actions.CurrentAttackDefinition(attacker), defender, position.Target, outputs);
        return (pool == "attack" ? attack : defense).ToArray();
    }

    // 每次重建骰池都重新收集。只有最终掷骰才把记录带到骰卡上。
    private sealed class DicePoolTrace
    {
        public List<string?> Sources { get; } = [];
        public List<string> Changes { get; } = [];
        public List<PreviewDie> RemovedAttack { get; } = [];
        public List<PreviewDie> RemovedDefense { get; } = [];
    }

    private (List<string> Attack, List<string> Defense, int FixedBlock, ConditionRollSnapshot Offense)
        AttackDicePools(RuleBatchContext rules, FigureView attacker, AttackDef attack, FigureView? defender, AttackTarget target,
            EffectOutput[] outputs, DicePoolTrace? trace = null)
    {
        var offense = FigureConditionHooks.CaptureRoll(rules, attacker.Id, ConditionRollRole.Attack, attack.FocusDie);
        var baseDice = attack.DiceChoice is null ? attack.Dice : CurrentAttack.ChosenDice;
        var (fixedBlock, baseDefenseDice) = defender is null
            ? ObjectDefense(TableGeometry.For(board, room.Package, ignoredTokenId: target.Id), target)
            : (MissionValues.DefenseBlockBonus(board, defender), AttackFace(defender).Defense);
        // 属性只替代武器的基础骰。专注和额外骰仍参与后续换骰。
        var attribute = outputs.LastOrDefault(o => o.Type == "setDiceFromAttribute");
        if (attribute is not null)
        {
            var face = FigureRules.CurrentFace(ActionEngine.Unit(room, attacker), attacker.IsWounded);
            baseDice = face.Attributes?.GetValueOrDefault(attribute.Arguments["attribute"].GetString()!)
                ?? throw new OperationError("棋子缺少效果所需的攻击属性骰池");
        }
        List<string> attackDice = [.. baseDice, .. CurrentAttack.AttackDice, .. offense.Modifier.AddedDice];
        List<string> defenseDice = [.. baseDefenseDice, .. CurrentAttack.DefenseDice];
        var sources = trace?.Sources;
        sources?.AddRange(Enumerable.Repeat(attribute?.Source?.AttackLabel(CurrentAttack), baseDice.Length));
        sources?.AddRange(Enumerable.Repeat(CurrentAttack.ExtraLabel ?? "追加攻击", CurrentAttack.AttackDice.Length));
        sources?.AddRange(Enumerable.Repeat("专注", offense.Modifier.AddedDice.Length));
        List<string?>? defenseSources = sources is null ? null : [];
        if (CurrentAttack.ClearDefenseDice)
        {
            foreach (var die in defenseDice)
                trace?.RemovedDefense.Add(new(die, CurrentAttack.ExtraLabel));
            defenseDice.Clear();
        }
        else
        {
            defenseSources?.AddRange(Enumerable.Repeat<string?>(null, baseDefenseDice.Length));
            defenseSources?.AddRange(Enumerable.Repeat(CurrentAttack.ExtraLabel ?? "追加攻击", CurrentAttack.DefenseDice.Length));
        }
        ApplyAttackDicePool(attackDice, defenseDice, outputs, trace, defenseSources);
        sources?.AddRange(defenseSources!);
        return (attackDice, defenseDice, fixedBlock, offense);
    }

    private void ApplyAttackDicePool(List<string> attack, List<string> defense, EffectOutput[] outputs,
        DicePoolTrace? trace, List<string?>? defenseSources)
    {
        foreach (var output in outputs)
        {
            var args = output.Arguments;
            var dice = args["pool"].GetString() switch
            {
                "attack" => attack,
                "defense" when !CurrentAttack.ClearDefenseDice => defense,
                _ => null
            };
            if (dice is null)
                continue;

            var before = dice.Count;
            string? replaced = null;
            var labels = dice == attack ? trace?.Sources : defenseSources;
            var publicLabel = output.Source?.AttackLabel(CurrentAttack);
            var source = publicLabel ?? "攻击效果";
            switch (output.Type)
            {
                case "addDie":
                    var count = args["count"].GetInt32();
                    CheckDiceCount(checked(attack.Count + defense.Count + count));
                    labels?.AddRange(Enumerable.Repeat(source, count));
                    dice.AddRange(Enumerable.Repeat(args["die"].GetString()!, count));
                    break;
                case "removeDie":
                    var removed = dice == attack ? trace?.RemovedAttack : trace?.RemovedDefense;
                    var selector = args.GetValueOrDefault("selector");
                    var remaining = args["count"].GetInt32();
                    for (var i = 0; i < dice.Count && remaining > 0;)
                    {
                        if (selector.ValueKind == JsonValueKind.String && dice[i] != selector.GetString())
                        {
                            i++;
                            continue;
                        }
                        removed?.Add(new(dice[i], publicLabel));
                        labels?.RemoveAt(i);
                        dice.RemoveAt(i);
                        remaining--;
                    }
                    break;
                case "replaceDie":
                    var index = dice.IndexOf(args["from"].GetString()!);
                    if (index < 0)
                        break;
                    var to = args["to"];
                    var replacement = to.ValueKind == JsonValueKind.Array ? to.EnumerateArray().Select(item => item.GetString()!).ToArray()
                        : [to.GetString()!];
                    CheckDiceCount(attack.Count + defense.Count - 1 + replacement.Length);
                    labels?.RemoveAt(index);
                    labels?.InsertRange(index, Enumerable.Repeat(source, replacement.Length));
                    dice.RemoveAt(index);
                    dice.InsertRange(index, replacement);
                    if (trace is not null)
                    {
                        string Name(string id) => room.Package.Dice.First(die => die.Id == id).Name;
                        replaced = Name(args["from"].GetString()!) + "→" + string.Join("、", replacement.Select(Name));
                    }
                    break;
            }
            if (before != dice.Count || replaced is not null)
                trace?.Changes.Add(BattleReport.Pool(dice == attack, before, dice.Count, replaced));
        }
    }

    internal static int CountRerollableDice(RuleBatchContext rules, string? attackId, string pool, int? attackIcons = null,
        string? dieId = null)
    {
        var roll = rules.Board.Rolls.Find(item => item.Id == attackId);
        if (roll is null)
            return 0;
        var candidates = RerollCandidates(roll, pool, dieId);
        if (attackIcons is { } count)
        {
            var actions = ResumeAttack(rules);
            return candidates.Count(item => actions.HasAttackIcons(item.Die, count));
        }
        return candidates.Length;
    }

    private bool HasAttackIcons(RollDie die, int count)
    {
        var face = Face(die);
        // 精度是独立的数值，攻击图标只计伤害和电。
        return (long)face.Damage + face.Surge == count;
    }

    internal ChoiceOptionView[] DefenseResultOptions()
    {
        var roll = CurrentAttackRoll;
        if (CurrentAttack.ResultsLocked || !StoryVisibility.CanSeeRoll(board, roll, seat))
            return [];
        return roll.Dice.Select((die, index) => (die, index))
            .Where(item => item.die.Pool == "defense" && !item.die.ResultRemoved && !CurrentAttack.RemovedDefenseResults.Contains(item.index))
            .Select(item => Option(item.index, $"第 {item.index + 1} 颗，{DiceText([item.die], showResult: true)}") with { DieIndex = item.index }).ToArray();
    }

    internal void RemoveDefenseResult(RuleBatchContext rules, int index, string? source = null)
    {
        var roll = CurrentAttackRoll;
        var die = roll.Dice[index];
        var face = Face(die);
        var effects = CurrentAttack.EffectModifiers ?? new RollModifiers(0, 0, 0, 0, 0, 0, 0, []);
        var modifiers = roll.Modifiers;
        var conversions = new Dictionary<string, int>(CurrentAttack.RollConversions);
        // 标记后 Face 已忽略整颗骰。只冲回此前已转换掉的图标，避免重复扣除。
        foreach (var icon in new[] { "block", "evade", "dodge", "accuracy", "damage", "surge" })
        {
            var count = IconCount(face, icon);
            if (count == 0)
                continue;
            var key = $"defense.{icon}";
            var remaining = roll.Dice.Where(d => d.Pool == "defense").Sum(d => IconCount(Face(d), icon))
                + conversions.GetValueOrDefault(key);
            var converted = count - Math.Clamp(remaining, 0, count);
            if (converted == 0)
                continue;
            conversions[key] = conversions.GetValueOrDefault(key) + converted;
            effects = ModifyRollField(effects, icon, converted);
            modifiers = ModifyRollField(modifiers, icon, converted);
        }
        board.Attack = CurrentAttack with
        {
            EffectModifiers = effects, RollConversions = conversions,
            StepModifiers = [.. CurrentAttack.StepModifiers, .. Changes(roll.Modifiers, modifiers, source ?? "移除防御结果")],
            RemovedDefenseResults = [.. CurrentAttack.RemovedDefenseResults, index]
        };
        var dice = roll.Dice.ToArray();
        dice[index] = die with { ResultRemoved = true };
        UpdateAttackRoll(roll with { Dice = dice, Modifiers = modifiers });
        rules.Log("effect.removeDefenseDieResult", $"移除第 {index + 1} 颗防御骰的结果，{DiceText([die], showResult: true)}",
            roll.TargetAudience);
    }

    internal ChoiceOptionView[] AttackDiceToChooseFace(int? attackIcons, bool requireRerollable)
    {
        var roll = CurrentAttackRoll;
        if (!StoryVisibility.CanSeeRoll(board, roll, seat))
            return [];

        return roll.Dice.Select((die, index) => (Die: die, Index: index))
            .Where(item => item.Die.Pool == "attack" && !item.Die.ResultRemoved
                && (!requireRerollable || IsRerollableAttackDie(item.Die))
                && (attackIcons is null || HasAttackIcons(item.Die, attackIcons.Value)))
            .Select(item => Option(item.Index, $"第 {item.Index + 1} 颗，{DiceText([item.Die], showResult: true)}") with { DieIndex = item.Index }).ToArray();
    }

    internal ChoiceOptionView[] AttackDieFaces(int index, bool includeCurrent)
    {
        var die = CurrentAttackRoll.Dice[index];
        return Definition(die.DieId).Faces.Select((_, face) => face)
            .Where(face => includeCurrent || face != die.Face)
            .Select(face => Option(face, DiceText([die with { Face = face }], showResult: true)) with { DieId = die.DieId, Face = face }).ToArray();
    }

    internal void SetAttackDieFace(RuleBatchContext rules, int index, int face, bool consumesReroll,
        bool requireRerollable, string? source = null)
    {
        var roll = CurrentAttackRoll;
        var dice = roll.Dice.ToArray();
        var previous = dice[index];
        if (requireRerollable && !IsRerollableAttackDie(previous))
            throw new OperationError("这颗骰不能再重掷，换一颗");

        dice[index] = previous with { Face = face, Rerolled = previous.Rerolled || consumesReroll };
        if (consumesReroll)
            NoteReroll(index, seat, source ?? "指定骰面", previous.Face, face);
        UpdateAttackRoll(roll with { Dice = dice });
        if (consumesReroll)
            OfferRerollResponse(rules, roll, seat, [index]);
        var action = consumesReroll ? "指定" : "翻转";
        rules.Log("effect.chooseDieFace",
            $"{action} {roll.Label} 的第 {index + 1} 颗骰，{DiceText([previous], showResult: true)} → {DiceText([dice[index]], showResult: true)}",
            roll.TargetAudience, summary: BattleReport.Die(action, index, DiceText([previous], true), DiceText([dice[index]], true)));
    }

    private static bool IsRerollableAttackDie(RollDie die) => die.Pool == "attack" && !die.Rerolled;

    internal static int CountBlankAttackDice(RuleBatchContext rules, string? attackId, string pool)
    {
        var roll = rules.Board.Rolls.Find(item => item.Id == attackId);
        if (roll is null)
            return 0;

        var actions = ResumeAttack(rules);
        // 直接读已保存的骰面。汇总修正可能把有图标的结果抵消为零。
        return roll.Dice.Count(die => die.Pool == pool && !die.ResultRemoved && actions.Face(die) is
            { Damage: 0, Surge: 0, Accuracy: 0, Block: 0, Evade: 0, Dodge: 0 });
    }

    internal static int CountAttackDieIcons(RuleBatchContext rules, string? attackId, string pool, string icon, string? dieId = null)
    {
        var roll = rules.Board.Rolls.Find(item => item.Id == attackId);
        if (roll is null)
            return 0;

        var actions = ResumeAttack(rules);
        // 按最新的实体骰面计数，结果修正和其他骰子都不计入。
        return roll.Dice.Where(die => die.Pool == pool && (dieId is null || die.DieId == dieId))
            .Sum(die => IconCount(actions.Face(die), icon));
    }

    internal static void ApplyRollWindowRerolls(RuleBatchContext rules, string? attackId)
    {
        if (rules.Board.Attack is { } attack && attack.Id == attackId)
            ResumeAttack(rules).PauseForAttackRerolls(rules, RuleTiming.AttackRoll, withinWindow: true);
    }

    private static (RollDie Die, int Index)[] RerollCandidates(RollView roll, string pool, string? selector) =>
        roll.Dice.Select((die, index) => (Die: die, Index: index))
            .Where(item => (pool == "attackOrDefense"
                    ? item.Die.Pool is "attack" or "defense"
                    : item.Die.Pool == pool) && !item.Die.Rerolled
                && (selector is null || item.Die.DieId == selector)).ToArray();

    internal ChoiceOptionView[] CombinedRerollOptions(string chooser)
    {
        var roll = board.Rolls.Find(item => item.Id == CurrentAttack.Id);
        if (roll is null || !StoryVisibility.CanSeeRoll(board, roll, chooser))
            return [];
        var dice = RerollCandidates(roll, "attackOrDefense", null);
        if (!dice.Any(d => d.Die.Pool == "attack") || !dice.Any(d => d.Die.Pool == "defense"))
            return [];
        return [.. dice.SelectMany(d => RerollOptions(d.Index, d.Die, chooser, false)
            .Select(o => o with { Label = (d.Die.Pool == "attack" ? "攻 · " : "防 · ") + o.Label }))];
    }

    private bool PauseForAttackRerolls(RuleBatchContext rules, string timing, bool withinWindow = false)
    {
        var pending = rules.EffectOutputs;
        while (pending.FindIndex(output => MatchesAttackOutput(output, "rerollDie")) is var index && index >= 0)
        {
            var output = pending[index];
            pending.RemoveAt(index);
            if (OfferEffectReroll(rules, new(output, output.Arguments["count"].GetInt32(), timing, withinWindow)))
                return true;
        }
        return false;
    }

    private bool OfferEffectReroll(RuleBatchContext rules, EffectReroll choice)
    {
        if (choice.Remaining == 0)
            return FinishEffectReroll(rules, choice);
        var roll = CurrentAttackRoll;
        var args = choice.Output.Arguments;
        var pool = args["pool"].GetString()!;
        var selector = args.GetValueOrDefault("selector");
        var candidates = RerollCandidates(roll, pool, selector.ValueKind == JsonValueKind.String ? selector.GetString() : null);
        if (choice.Selected.Length > 0)
            candidates = candidates.Where(item => !choice.Selected.Contains(item.Index)).ToArray();
        if (args.TryGetValue("attackIcons", out var attackIcons))
            candidates = candidates.Where(item => HasAttackIcons(item.Die, attackIcons.GetInt32())).ToArray();
        if (candidates.Length == 0)
            return FinishEffectReroll(rules, choice);
        // 合并选池时已按原选项验过。换骰、指定面、重掷响应仍在同一个入口处理。
        if (args.TryGetValue("selectedOption", out var selected))
            return SelectEffectReroll(rules, selected.GetString()!, choice);
        if (args.TryGetValue("choose", out var mode))
        {
            var choosingSeat = args.TryGetValue("chooseSeat", out var chooser)
                ? chooser.GetString()! : choice.Output.Seat ?? seat;
            var forced = args.ContainsKey("opponentRerolls") || args.ContainsKey("rolledByOwner");
            if ((forced || args.ContainsKey("chooseSeat")) && !StoryVisibility.CanSeeRoll(board, roll, choosingSeat))
                return false;
            if (args.ContainsKey("opponentRerolls"))
                choice = choice with { Roller = choosingSeat == "p1" ? "p2" : "p1" };
            var options = candidates.SelectMany(item => RerollOptions(item.Index, item.Die,
                choosingSeat, forced || args.ContainsKey("attackIcons"), allowReplacement: !forced)).ToArray();
            if (mode.GetString() == "optional" || mode.GetString() == "oneOrMore" && choice.Selected.Length > 0)
            {
                if (choice.Timing is RuleTiming.AttackRoll or RuleTiming.AttackBeforeModifiers or RuleTiming.AttackBeforeSurges)
                {
                    var maximum = CurrentMaxDamage(rules, choosingSeat, roll);
                    options = options.Select(option => option with { MaxDamage = maximum }).ToArray();
                }
                options = [.. options, new(Pass, "结束重掷")];
            }
            // 换骰、指定骰面和提前结束都算选项。只有唯一必选结果才直接重掷。
            if (options is [var only] && only.Id != Pass && choice.Output.PublicReroll
                && StoryVisibility.CanSeeRoll(board, roll, null))
                return SelectEffectReroll(rules, only.Id, choice);
            var poolName = pool switch
            {
                "attack" => "攻击",
                "defense" => "防御",
                _ => "攻击或防御"
            };
            rules.Ask(choosingSeat, "effect", $"要重掷哪颗{poolName}骰？", options, EffectRerollChoice,
                JsonSerializer.SerializeToElement(choice, Database.Json),
                resumeSeat: forced || chooser.ValueKind == JsonValueKind.String ? rules.Seat : null, rollId: roll.Id,
                source: choice.Output.Source, purpose: "reroll");
            return true;
        }

        return FinishEffectReroll(rules, choice with
        {
            Selected = candidates.Take(choice.Remaining).Select(item => item.Index).ToArray()
        });
    }

    private void SaveEffectReroll(RollView roll, AttackFlag? flag)
    {
        UpdateAttackRoll(roll);
        // 只在骰子实际重掷后记标记。待选保存的是发起效果的来源，即使另一座位选骰。
        var attack = CurrentAttack;
        if (flag is not null && !attack.Flags.Contains(flag))
            board.Attack = attack with { Flags = [.. attack.Flags, flag] };
    }

    private void ResolveEffectReroll(RuleBatchContext rules, string option, EffectReroll choice)
    {
        if (!SelectEffectReroll(rules, option, choice))
            ContinueEffectReroll(rules, choice.Timing, choice.WithinWindow);
    }

    private bool SelectEffectReroll(RuleBatchContext rules, string option, EffectReroll choice)
    {
        if (option != Pass)
        {
            var (selected, replacement, face) = RerollSelection(option);
            if (face is { } chosen)
                choice.Faces.Add(selected, chosen);
            if (replacement is not null)
                choice.Replacements.Add(selected, replacement);
            if (choice.CheckedDice == 0)
            {
                choice = choice with { Remaining = choice.Remaining - 1, Selected = [.. choice.Selected, selected] };
                // 最后一颗也可能直接选定。由下一步统一收尾，避免重复重掷。
                return OfferEffectReroll(rules, choice);
            }
        }
        return FinishEffectReroll(rules, choice);
    }

    private bool FinishEffectReroll(RuleBatchContext rules, EffectReroll choice)
    {
        if (choice.Selected.Length == 0)
            return false;
        var roll = CurrentAttackRoll;
        if (choice.Output.Arguments.ContainsKey("rolledByOwner"))
        {
            var defender = CurrentAttack.Position?.Target is { Kind: "figure" } target
                ? board.Figures.Find(f => f.Id == target.Id)?.Owner : null;
            var owner = roll.Dice[choice.Selected[0]].Pool == "attack" ? seat
                : defender is "p1" or "p2" ? defender : seat == "p1" ? "p2" : "p1";
            choice = choice with { Roller = owner };
        }
        // 选骰方只指定骰子。实际重掷方决定每颗骰的换骰或改面，选齐才公开结果。
        if (choice.Roller is { } roller)
        {
            for (var i = choice.CheckedDice; i < choice.Selected.Length; i++)
            {
                var index = choice.Selected[i];
                var options = RerollOptions(index, roll.Dice[index], roller, true).ToArray();
                if (options.Length <= 1)
                    continue;
                rules.Ask(roller, "effect", "这颗骰怎么重掷？", options, EffectRerollChoice,
                    JsonSerializer.SerializeToElement(choice with { CheckedDice = i + 1 }, Database.Json),
                    resumeSeat: rules.Seat, rollId: roll.Id, source: choice.Output.Source, purpose: "reroll");
                return true;
            }
        }
        var dice = roll.Dice.ToArray();
        foreach (var index in choice.Selected)
            RerollAttackDie(rules, roll, dice, dice[index], index, choice.Replacements.GetValueOrDefault(index),
                choice.Faces.TryGetValue(index, out var face) ? face : null);
        var chooserSeat = choice.Output.Arguments.TryGetValue("chooseSeat", out var chooser)
            ? chooser.GetString()! : choice.Output.Seat ?? seat;
        foreach (var index in choice.Selected)
            NoteReroll(index, choice.Roller ?? chooserSeat, choice.Output.Source?.AttackLabel(CurrentAttack) ?? "效果重掷",
                roll.Dice[index].Face, dice[index].Face);
        SaveEffectReroll(roll with { Dice = dice }, choice.Output.RerollFlag);
        return OfferRerollResponse(rules, roll, choice.Roller ?? chooserSeat, choice.Selected, choice.Timing, choice.WithinWindow,
            choice.Replacements.Count == 0 ? null : [.. choice.Replacements.Keys]);
    }

    private void ContinueEffectReroll(RuleBatchContext rules, string timing, bool withinWindow)
    {
        if (withinWindow)
        {
            PauseForAttackRerolls(rules, timing, withinWindow: true);
            return;
        }
        // 窗口收尾阶段的待选完成后，回到原结算入口。
        switch (timing)
        {
            case RuleTiming.AttackRoll:
                ContinueAfterRoll(rules);
                break;
            case RuleTiming.AttackSurgeResolve:
                ContinueAfterSurge(rules);
                break;
            case RuleTiming.DefenseResolve:
                ContinueAfterDefense(rules);
                break;
            case RuleTiming.AttackResolve:
                ContinueAfterAttackResolve(rules);
                break;
        }
    }

    internal static void ApplyBeforeSurgeModifiers(RuleBatchContext rules, string attackId)
    {
        if (rules.Board.Attack?.Id != attackId)
            return;

        var actions = ResumeAttack(rules);
        actions.UpdateAttackRoll(actions.RefreshResultConditions(rules, actions.CurrentAttackRoll));
        actions.ApplyAttackResultModifiers(rules);
    }

    internal static int? ReadAttackResultIcon(RuleBatchContext rules, string? attackId, string field, string? pool)
    {
        if (rules.Board.Attack is not { } attack || attack.Id != attackId)
            return null;

        var actions = ResumeAttack(rules);
        var roll = actions.RefreshResultConditions(rules, actions.CurrentAttackRoll);
        if (pool is not null)
            return actions.ConvertibleIcons(roll, roll.Modifiers, attack.RollConversions, pool, field);

        return Math.Max(0, checked(roll.Dice.Sum(die => IconCount(actions.Face(die), field))
            + IconModifier(roll.Modifiers, field)));
    }

    private void ApplyAttackResultModifiers(RuleBatchContext rules)
    {
        var outputs = TakeAttackOutputs(rules, "modifyRoll", "pierce", "reducePierce", "convertRoll", "lockAttackResults");
        if (outputs.Length == 0 || CurrentAttack.ResultsLocked)
            return;

        var roll = CurrentAttackRoll;
        var modifiers = roll.Modifiers;
        var effects = CurrentAttack.EffectModifiers ?? new RollModifiers(0, 0, 0, 0, 0, 0, 0, []);
        // 转换修正随攻击存档，后续窗口只能消费仍然存在的骰面图标。
        var conversions = new Dictionary<string, int>(CurrentAttack.RollConversions);
        int? purchasedPierce = null;
        var locked = false;
        var changes = CurrentAttack.StepModifiers.ToList();
        foreach (var output in outputs)
        {
            var before = modifiers;
            Apply(output);
            var applied = Changes(before, modifiers, output.Source is null ? "攻击效果" : output.Source.AttackLabel(CurrentAttack));
            changes.AddRange(applied);
            if (output.Type == "convertRoll" && applied.Length > 0)
            {
                var summary = BattleReport.Conversion(applied);
                rules.Log("attack.convert", $"{roll.Label}，{summary}。", roll.TargetAudience, summary: summary);
            }
            if (locked)
                break;
        }
        board.Attack = CurrentAttack with
        {
            EffectModifiers = effects, RollConversions = conversions, ResultsLocked = locked, StepModifiers = [.. changes]
        };
        UpdateAttackRoll(roll with { Modifiers = modifiers });

        void Apply(EffectOutput output)
        {
            var args = output.Arguments;
            if (output.Type == "lockAttackResults")
            {
                if (args.TryGetValue("results", out var results))
                    foreach (var result in results.EnumerateObject())
                    {
                        var icon = result.Name;
                        var total = roll.Dice.Sum(die => IconCount(Face(die), icon));
                        var modifier = checked(result.Value.GetInt32() - total);
                        modifiers = ModifyRollField(modifiers, icon, checked(modifier - IconModifier(modifiers, icon)));
                        // 显式设定的结果按图标原属骰池记账，两池的原始骰面保留。
                        foreach (var pool in new[] { "attack", "defense" })
                            conversions[$"{pool}.{icon}"] = -roll.Dice.Where(die => die.Pool == pool)
                                .Sum(die => IconCount(Face(die), icon));
                    }
                locked = true;
                rules.Log("attack.resultsLocked", "本次攻击的骰面结果已锁定。", roll.TargetAudience);
                return;
            }
            if (output.Type == "reducePierce")
            {
                // 已买的电仍保留。用修正抵消它提供的穿透，避免改动其他结算结果。
                purchasedPierce ??= PurchasedPierce(roll);
                var remaining = Math.Max(0, checked(modifiers.Pierce + purchasedPierce.Value));
                var amount = args.TryGetValue("amount", out var limit) ? Math.Min(remaining, limit.GetInt32()) : remaining;
                if (amount == 0)
                    return;

                var damage = args.ContainsKey("convertTo") ? amount : 0;
                modifiers = modifiers with { Pierce = checked(modifiers.Pierce - amount), Damage = checked(modifiers.Damage + damage) };
                effects = effects with { Pierce = checked(effects.Pierce - amount), Damage = checked(effects.Damage + damage) };
                rules.Log("attack.pierce", damage > 0 ? $"本次攻击的 {amount} 点穿透改为伤害。"
                    : $"本次攻击减少 {amount} 点穿透。", roll.TargetAudience);
                return;
            }
            if (output.Type == "convertRoll")
            {
                var pool = args["pool"].GetString()!;
                var from = args["from"].GetString()!;
                var source = $"{pool}.{from}";
                var available = ConvertibleIcons(roll, modifiers, conversions, pool, from);
                var converted = Math.Min(available, args["count"].GetInt32());
                if (converted == 0)
                    return;

                conversions[source] = checked(conversions.GetValueOrDefault(source) - converted);
                modifiers = ModifyRollField(modifiers, from, -converted);
                effects = ModifyRollField(effects, from, -converted);
                var targets = args["to"].ValueKind == JsonValueKind.Array
                    ? args["to"].EnumerateArray().Select(item => item.GetString()!).ToArray()
                    : [args["to"].GetString()!];
                foreach (var target in targets)
                {
                    var destination = $"{pool}.{target}";
                    conversions[destination] = checked(conversions.GetValueOrDefault(destination) + converted);
                    modifiers = ModifyRollField(modifiers, target, converted);
                    effects = ModifyRollField(effects, target, converted);
                }
                return;
            }
            if (!IsCurrentAttackRoll(args["roll"].GetString(), roll.Id))
                return;

            var field = output.Type == "pierce" ? "pierce" : args["field"].GetString()!;
            var delta = args[output.Type == "pierce" ? "amount" : "delta"].GetInt32();
            modifiers = ModifyRollField(modifiers, field, delta);
            effects = ModifyRollField(effects, field, delta);
        }
    }

    private int PurchasedPierce(RollView roll)
    {
        if (CurrentAttack.Purchases.Length == 0)
            return 0;
        var abilities = SurgeAbilities(roll.Target!.Kind == "figure");
        return CurrentAttack.Purchases.Sum(id => abilities.Single(ability => ability.Id == id).Effects.Pierce);
    }

    private static bool IsCurrentAttackRoll(string? reference, string rollId) =>
        reference is "current" or "attack" || reference == rollId;

    private static RollView? PreviewContentSurge(RollView roll, EffectDef effect)
    {
        // 只估算无需继续选择或读取执行结果的修正，待选投影不会运行效果。
        if (effect.Mode == "replacement" || effect.Choices is { Length: > 0 } ||
            effect.Cost is not { Optional: not true, Actions: null or 0, Strain: null, Marker: null } ||
            effect.Timing.Count(timing => timing is RuleTiming.AttackSurgeSpend or RuleTiming.AttackSurgeResolve) != 1)
            return null;

        var modifiers = roll.Modifiers;
        foreach (var operation in effect.Operations)
        {
            if (operation.Type is not ("modifyRoll" or "pierce") || operation.Arguments is not { } args)
                return null;
            if (!IsCurrentAttackRoll(args["roll"].GetString(), roll.Id))
                continue;
            var field = operation.Type == "pierce" ? "pierce" : args["field"].GetString()!;
            var value = args[operation.Type == "pierce" ? "amount" : "delta"];
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var delta))
                return null;
            modifiers = ModifyRollField(modifiers, field, delta);
        }
        return roll with { Modifiers = modifiers };
    }

    private static RollModifiers ModifyRollField(RollModifiers modifiers, string field, int delta) => field switch
    {
        "damage" => modifiers with { Damage = checked(modifiers.Damage + delta) },
        "surge" => modifiers with { Surge = checked(modifiers.Surge + delta) },
        "accuracy" => modifiers with { Accuracy = checked(modifiers.Accuracy + delta) },
        "block" => modifiers with { Block = checked(modifiers.Block + delta) },
        "evade" => modifiers with { Evade = checked(modifiers.Evade + delta) },
        "dodge" => modifiers with { Dodge = checked(modifiers.Dodge + delta) },
        "pierce" => modifiers with { Pierce = checked(modifiers.Pierce + delta) },
        _ => modifiers
    };

    private static int IconCount(DieFace face, string field) => field switch
    {
        "accuracy" => face.Accuracy,
        "damage" => face.Damage,
        "surge" => face.Surge,
        "block" => face.Block,
        "evade" => face.Evade,
        "dodge" => face.Dodge,
        _ => 0
    };

    private static int IconModifier(RollModifiers modifiers, string field) => field switch
    {
        "accuracy" => modifiers.Accuracy,
        "damage" => modifiers.Damage,
        "surge" => modifiers.Surge,
        "block" => modifiers.Block,
        "evade" => modifiers.Evade,
        "dodge" => modifiers.Dodge,
        _ => 0
    };

    private int ConvertibleIcons(RollView roll, RollModifiers modifiers, IReadOnlyDictionary<string, int> conversions,
        string pool, string field)
    {
        // 普通结果修正归到该图标原属的骰池，转换生成的图标保留来源骰池。
        var nativePool = field is "accuracy" or "damage" or "surge" ? "attack" : "defense";
        var adjustment = pool == nativePool
            ? checked(IconModifier(modifiers, field) - conversions.GetValueOrDefault($"attack.{field}")
                - conversions.GetValueOrDefault($"defense.{field}")) : 0;
        return Math.Max(0, checked(roll.Dice.Where(die => die.Pool == pool).Sum(die => IconCount(Face(die), field))
            + adjustment + conversions.GetValueOrDefault($"{pool}.{field}")));
    }

    private EffectOutput[] TakeAttackOutputs(RuleBatchContext rules, params string[] types)
    {
        // 同次攻击的窗口共用编号。骰池、掷骰与结果各自取走对应的操作。
        var outputs = rules.EffectOutputs.Where(output => MatchesAttackOutput(output, types)).ToArray();
        rules.EffectOutputs.RemoveAll(outputs.Contains);
        return outputs;
    }

    private bool MatchesAttackOutput(EffectOutput output, params string[] types) =>
        (output.TriggerKey == CurrentAttack.Id || output.AttackId == CurrentAttack.Id) && types.Contains(output.Type);
}
