using System.Globalization;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    internal const string RollContinuationId = "content.effect.finishRoll";
    internal const string TestRollContinuationId = "content.effect.continueTestRoll";
    internal const string TestBeforeRollContinuationId = "content.effect.continueTestBeforeRoll";
    internal const string TestResolveContinuationId = "content.effect.finishTest";

    private sealed record EffectTest(string Seat, string FigureId, string AttackId, string? Seed, EffectContinuation? Effect,
        bool ApplyConditions = false, string[]? TestTeam = null, ObjectGuard? Guard = null);

    private sealed record EffectRoll(string Seat, string FigureId, string RollId, string Seed, EffectContinuation Effect);

    private bool rollStarted;
    private bool testStarted;

    internal static bool IsEffectTest(RuleTrigger trigger) =>
        EffectRuntime.Field(trigger.Data, "effect").ValueKind == JsonValueKind.Object
        || EffectRuntime.Field(trigger.Data, "guard").ValueKind == JsonValueKind.Object;

    private void Roll()
    {
        var dice = Read<string[]>("dice")!;
        if (ArgText("roller") is not { } roller)
        {
            StoreRoll(Cast(dice, ArgText("visibility")));
            return;
        }
        if (FindTarget(Reference(roller))?.Figure is not { } figure)
            throw new OperationError("找不到效果掷骰的棋子");
        if (rules.IsPreview)
            throw new PreviewRequiresRoll("费用窗口需要掷骰");

        var seed = ReplayRandom.RollSeed();
        var actions = new BoardActions(rules.Room, Board, Seat, default, rules);
        var rolls = dice.Select((id, index) => actions.CastAttackDie(id, "free", seed, index)).ToArray();
        var rollId = RoomState.NewId();
        var audience = RollAudience(ArgText("visibility"));
        if (!StoryVisibility.CanSeeFigure(Board, figure.Id, "p2"))
            audience = StoryVisibility.Intersect(audience, StoryVisibility.Only("p1"));
        Board.Rolls.Add(new(rollId, rules.Sequence, figure.Owner, "free", "效果掷骰", figure.Id, null, null,
            rolls, new(0, 0, 0, 0, 0, 0, 0, []), null, false) { TargetAudience = audience });

        // 响应可能暂停批次。原效果在最终骰面确定后才写入变量并续跑。
        var roll = new EffectRoll(figure.Owner, figure.Id, rollId, Convert.ToHexStringLower(seed), state);
        rules.EnqueueNext(RuleTiming.DiceRoll, rollId, JsonSerializer.SerializeToElement(roll, Database.Json),
            RollContinuationId);
        Board.TrimRollHistory(rules);
        rollStarted = true;
    }

    internal static void FinishRoll(RuleBatchContext rules, RuleTrigger trigger)
    {
        var pending = trigger.Data!.Value.Deserialize<EffectRoll>(Database.Json)!;
        var actions = new BoardActions(rules.Room, rules.Board, rules.Seat, default, rules);
        actions.ApplyWindowRerolls(rules, pending.RollId, pending.Seed, trigger.Key, "free");
        var index = rules.Board.Rolls.FindIndex(item => item.Id == pending.RollId);
        var roll = rules.Board.Rolls[index];
        rules.Board.Rolls[index] = roll with { Applied = true, Seed = pending.Seed };

        var execution = new EffectExecution(rules, pending.Effect);
        execution.LogRoll(roll.Dice, roll.TargetAudience);
        execution.StoreRoll(execution.SumRoll(roll.Dice));
        execution.CompleteStep();
        execution.Continue();
    }

    private void StoreRoll(Dictionary<string, int> total)
    {
        state.Changed = true;
        var store = ArgText("storeAs")!;
        state.Values[store] = JsonSerializer.SerializeToElement(total);
        foreach (var (key, value) in total)
            state.Values[$"{store}.{key}"] = JsonSerializer.SerializeToElement(value);
    }

    private void Test()
    {
        // 离图岗位只参与指定的剧情检定，不加入普通效果的目标集合。
        var role = ArgText("heroRole");
        var figure = role is null ? Target()?.Figure : rules.Story?.HeroForRole(role);
        if (figure is null)
        {
            if (role is not null && ArgText("storeAs") is { } store)
                state.Values[store] = JsonSerializer.SerializeToElement(0);
            return;
        }
        var unit = FigureRules.CurrentFace(ActionEngine.Unit(rules.Room, figure), figure.IsWounded);
        var attribute = ArgText("attribute");
        if (attribute is null)
        {
            if (rules.IsPreview)
                throw new PreviewRequiresRoll("费用窗口不能选择检定属性");
            var options = Read<string[]>("attributes")!
                .Select(id => new ChoiceOptionView(id, AttributeNames.Display(id))).ToArray();
            var prompt = role is null ? "用哪项属性检定？"
                : $"{Board.Story!.HeroRoles[role].Label}「{GroupDisplay.InSentence(rules.Room, Board, figure, figure.Owner)}」用哪项属性检定？";
            attribute = Pick("testAttribute", options, prompt, choosingSeat: figure.Owner);
            if (attribute is null)
                return;
        }
        var pool = unit.Attributes?.GetValueOrDefault(attribute);
        var automatic = pool is null ? unit.FixedAttributeSuccesses
            ?? throw new OperationError("棋子缺少效果所需的检定属性") : (int?)null;
        var difficulty = Number("difficulty", 1);
        var modifier = Number("successModifier", int.MinValue, fallback: 0);
        var strainBonus = Arg("strainBonus");
        var fixedCost = strainBonus.ValueKind == JsonValueKind.Object
            && strainBonus.TryGetProperty("cost", out var fixedCostValue) ? fixedCostValue.GetInt32() : (int?)null;
        var fixedSuccesses = strainBonus.ValueKind == JsonValueKind.Object
            && strainBonus.TryGetProperty("successes", out var fixedSuccessesValue)
            ? fixedSuccessesValue.GetInt32() : (int?)null;
        var maxCost = strainBonus.ValueKind == JsonValueKind.Object
            && strainBonus.TryGetProperty("maxCost", out var maxCostValue) ? maxCostValue.GetInt32() : (int?)null;
        var successesPerCost = strainBonus.ValueKind == JsonValueKind.Object
            && strainBonus.TryGetProperty("successesPerCost", out var successesPerCostValue)
            ? successesPerCostValue.GetInt32() : (int?)null;
        if (rules.IsPreview)
        {
            if (automatic is not { } automaticSuccesses)
                throw new PreviewRequiresRoll("费用窗口需要掷骰");
            if (fixedCost is not null || maxCost is not null)
                throw new PreviewRequiresRoll("费用窗口不能选择支付检定疲劳");
            var total = Math.Max(0, checked(automaticSuccesses + modifier));
            ApplyTestResult(figure.Id, total, total >= difficulty);
            return;
        }

        var paidSuccesses = 0;
        if ((fixedCost is not null || maxCost is not null)
            && FigureDamage.Endurance(rules.Room, Board, figure) is { } endurance)
        {
            var affordable = endurance - figure.Strain;
            ChoiceOptionView[] available;
            if (fixedCost is { } requiredCost)
                available = requiredCost <= affordable
                    ? [new("pay", $"受{requiredCost}疲劳加{fixedSuccesses}成功")]
                    : [];
            else
                available = Enumerable.Range(1, Math.Max(0, Math.Min(maxCost!.Value, affordable)))
                    .Select(cost => new ChoiceOptionView(cost.ToString(CultureInfo.InvariantCulture),
                        $"受{cost}疲劳加{cost * successesPerCost!.Value}成功"))
                    .ToArray();
            if (available.Length > 0)
            {
                // 先由检定者决定支付数量，再建骰记录，待选期间不会显示本次骰面。
                var selected = Pick("testStrainBonus", available,
                    "检定前要不要受疲劳增加成功数？", optional: true, choosingSeat: figure.Owner);
                if (rules.IsPaused)
                    return;
                if (selected is not null)
                {
                    var cost = fixedCost ?? int.Parse(selected, CultureInfo.InvariantCulture);
                    paidSuccesses = fixedSuccesses ?? checked(cost * successesPerCost!.Value);
                    FigureDamage.ChangeStrain(rules, figure.Id, StrainMode.Pay, cost);
                    rules.Log("effect.test.strainBonus",
                        $"{GroupDisplay.InSentence(rules.Room, Board, figure)}承受 {cost} 点疲劳，检定增加 {paidSuccesses} 个成功", Audience);
                }
            }
        }

        // 对方效果要求检定时，检定方也要看到骰面，才能用自己的重掷和加值。
        var testAudience = figure.Owner == Seat ? Seat : null;
        var (rollId, seedText) = RecordTest(rules, figure, Seat, testAudience, Definition.Id, attribute, pool, automatic, difficulty,
            checked(modifier + paidSuccesses));

        // 检定出现在其他效果中时，须先完成响应和分支，再继续原时点的队列。
        // 只带入本次任务的任职英雄、随行盟友和当前在场友军，排除留在备战区的其他单位。
        string[]? team = null;
        if (Arg("adjacentAllies").ValueKind == JsonValueKind.True && Board.Story is { } story)
            team = Board.Figures.Where(item => item.Owner == figure.Owner && !item.Defeated && !item.IsWithdrawn
                && !story.EvacuatedFigures.Contains(item.Id) && StoryVisibility.CanSeeFigure(Board, item.Id, figure.Owner)
                && (EffectRuntime.InPlay(item) || story.StowedOpeningAllies.Contains(item.Id)
                    || story.HeroRoles.Values.Any(role => role.FigureId == item.Id)))
                .Select(item => item.Id).ToArray();
        var test = new EffectTest(figure.Owner, figure.Id, rollId, seedText, state, ApplyConditions: true, TestTeam: team);
        rules.EnqueueNext(RuleTiming.TestBeforeRoll, rollId, JsonSerializer.SerializeToElement(test, Database.Json),
            TestBeforeRollContinuationId);
        testStarted = true;
    }

    private static (string Id, string? Seed) RecordTest(RuleBatchContext rules, FigureView figure,
        string seat, string? audience, string ruleId, string attribute, string[]? pool, int? automatic,
        int difficulty, int modifier)
    {
        RollDie[] dice = [];
        byte[]? seed = null;
        string? seedText = null;
        if (pool is not null)
        {
            seed = ReplayRandom.RollSeed();
            seedText = Convert.ToHexStringLower(seed);
            var actions = new BoardActions(rules.Room, rules.Board, seat, default, rules);
            dice = pool
                .Select((id, index) => actions.CastAttackDie(id, "test", seed, index)).ToArray();
        }

        var rollId = RoomState.NewId();
        var rolled = RolledSuccesses(rules, dice);
        var successes = Math.Max(0, checked((automatic ?? rolled) + modifier));
        rules.Board.RecordRoll(new(rollId, rules.Sequence, seat, "test", attribute, figure.Id, null, null,
            dice, new(0, 0, 0, 0, 0, 0, 0, []), null, false)
        {
            TargetAudience = audience,
            Test = new(ruleId, difficulty, rolled, successes, 0, successes >= difficulty)
            {
                AutomaticSuccesses = automatic,
                SuccessModifier = modifier != 0 ? modifier : null
            }
        }, rules);

        return (rollId, seedText);
    }

    internal static void TestObjectGuard(RuleBatchContext rules, FigureView figure, ObjectGuard guard)
    {
        var unit = FigureRules.CurrentFace(ActionEngine.Unit(rules.Room, figure), figure.IsWounded);
        var pool = unit.Attributes?.GetValueOrDefault(guard.Attribute);
        var (id, seed) = RecordTest(rules, figure, figure.Owner, guard.Audience, BoardActions.GuardObject,
            guard.Attribute, pool, pool is null ? unit.FixedAttributeSuccesses : null, 1, 0);
        var test = new EffectTest(figure.Owner, figure.Id, id, seed, null, ApplyConditions: true, Guard: guard);
        rules.EnqueueNext(RuleTiming.TestBeforeRoll, id, JsonSerializer.SerializeToElement(test, Database.Json),
            TestBeforeRollContinuationId);
    }

    internal static void ContinueTestBeforeRoll(RuleBatchContext rules, RuleTrigger trigger)
    {
        var test = trigger.Data!.Value.Deserialize<EffectTest>(Database.Json)!;
        var actions = new BoardActions(rules.Room, rules.Board, rules.Seat, default, rules);
        var seed = actions.ApplyTestDicePool(rules, test.AttackId, test.Seed, trigger.Key, test.ApplyConditions);
        test = test with { Seed = seed };
        rules.EnqueueNext(RuleTiming.TestRoll, trigger.Key, JsonSerializer.SerializeToElement(test, Database.Json),
            TestRollContinuationId);
    }

    internal static void ContinueTestRoll(RuleBatchContext rules, RuleTrigger trigger)
    {
        var test = trigger.Data!.Value.Deserialize<EffectTest>(Database.Json)!;
        var actions = new BoardActions(rules.Room, rules.Board, rules.Seat, default, rules);
        actions.ApplyWindowRerolls(rules, test.AttackId, test.Seed, trigger.Key, "test");
        rules.EnqueueNext(RuleTiming.TestResolve, trigger.Key, trigger.Data.Value, TestResolveContinuationId);
    }

    internal static void FinishTest(RuleBatchContext rules, RuleTrigger trigger)
    {
        var test = trigger.Data!.Value.Deserialize<EffectTest>(Database.Json)!;
        var index = rules.Board.Rolls.FindIndex(roll => roll.Id == test.AttackId);
        var roll = rules.Board.Rolls[index];
        var result = roll.Test!;
        var modifier = checked((result.SuccessModifier ?? 0) + BoardActions.TakeTestSuccessModifiers(rules, trigger.Key));
        var rolled = RolledSuccesses(rules, roll.Dice);
        var successes = Math.Max(0, checked(rolled + (result.AutomaticSuccesses ?? 0) + modifier));
        var passed = successes >= result.Required;
        rules.Board.Rolls[index] = roll with
        {
            Applied = true,
            Seed = test.Seed,
            Test = result with { Rolled = rolled, Total = successes, Passed = passed, SuccessModifier = modifier }
        };

        rules.Log("effect.test", $"「{AttributeNames.Display(roll.Label!)}」检定取得 {successes} 点，所需 {result.Required} 点。",
            roll.TargetAudience, kind: "check.result", rollId: roll.Id);
        if (test.Guard is { } guard)
        {
            BoardActions.ContinueObjectGuard(rules, guard, passed);
            return;
        }
        test.Effect!.Changed = true;
        var execution = new EffectExecution(rules, test.Effect);
        execution.ApplyTestResult(test.FigureId, successes, passed);
        execution.CompleteStep();
        execution.Continue();
    }

    private static int RolledSuccesses(RuleBatchContext rules, RollDie[] dice) =>
        dice.Where(die => !die.ResultRemoved).Sum(die => rules.Room.Package.Dice.Single(definition => definition.Id == die.DieId).Faces[die.Face].Surge);

    private void ApplyTestResult(string figureId, int successes, bool passed)
    {
        if (ArgText("storeAs") is { } store)
            state.Values[store] = JsonSerializer.SerializeToElement(successes);

        Insert(Read<EffectOp[]>(passed ? "onSuccess" : "onFailure") ?? [], figureId);
    }

    private void ChooseReplacementFace()
    {
        var data = state.Trigger.Data!.Value.Deserialize<RerollWindow>(Database.Json)!;
        var actions = new BoardActions(rules.Room, Board, Seat, default, rules);
        var die = Pick("replacementDie", actions.ReplacementDice(data, Source.FigureId!), "换入哪颗骰？", purpose: "setFace");
        if (die is null)
            return;
        var index = int.Parse(die, CultureInfo.InvariantCulture);
        var face = Pick("replacementFace", actions.ReplacementFaces(index), "改成哪个骰面？", optional: true, purpose: "setFace");
        if (face is null)
            return;
        actions.SetAttackDieFace(rules, index, int.Parse(face, CultureInfo.InvariantCulture),
            consumesReroll: false, requireRerollable: false);
        state.Changed = true;
    }

    private void RemoveRerolledResult()
    {
        var data = state.Trigger.Data!.Value.Deserialize<RerollWindow>(Database.Json)!;
        var actions = new BoardActions(rules.Room, Board, Seat, default, rules);
        var options = actions.RerolledResultOptions(data);
        if (options.Length == 0)
            return;
        var selected = Pick("rerolledResult", options, "移除哪颗重掷骰的结果？");
        if (selected is null)
            return;
        actions.RemoveRerolledResult(rules, data.AttackId, int.Parse(selected, CultureInfo.InvariantCulture));
        state.Changed = true;
    }

    private void RemoveDefenseDieResult()
    {
        var actions = new BoardActions(rules.Room, Board, Seat, default, rules);
        var options = actions.DefenseResultOptions();
        if (options.Length == 0)
            return;
        var die = Pick("defenseResult", options, "移除哪颗防御骰的结果？", always: true, purpose: "defense");
        if (die is null)
            return;
        actions.RemoveDefenseResult(rules, int.Parse(die, CultureInfo.InvariantCulture), ChoiceSource.AttackLabel(Board.Attack!));
        state.Changed = true;
    }

    private void ChooseDieFace()
    {
        var actions = new BoardActions(rules.Room, Board, Seat, default, rules);
        var attackIcons = Arg("attackIcons").ValueKind == JsonValueKind.Number ? Number("attackIcons") : (int?)null;
        var setsRerollResult = state.Trigger.Timing == RuleTiming.AttackRoll;
        var die = Pick("turnDie", actions.AttackDiceToChooseFace(attackIcons, requireRerollable: setsRerollResult), "改哪颗攻击骰的骰面？",
            optional: ArgText("choose") == "optional", purpose: "setFace");
        if (die is null)
            return;

        var index = int.Parse(die, CultureInfo.InvariantCulture);
        var face = Pick("turnDieFace", actions.AttackDieFaces(index, includeCurrent: setsRerollResult), "把这颗骰改成什么结果？", purpose: "setFace");
        if (face is null)
            return;
        actions.SetAttackDieFace(rules, index, int.Parse(face, CultureInfo.InvariantCulture), setsRerollResult,
            requireRerollable: setsRerollResult, source: ChoiceSource.AttackLabel(Board.Attack!));
        state.Changed = true;
    }

    private bool TryChooseRerollDie(string chooser)
    {
        // 老存档已经回答的选池仍走原分支。只折叠同席、免费、没有其他步骤的二选一。
        if (state.Trigger.Timing != RuleTiming.AttackRoll || Definition.Timing.Length != 1
            || Definition.Mode != "triggered" || Definition.Cost is not null || state.Changed
            || Definition.Source.SecretAgenda || Definition.Source.CommandResponse is not null
            || chooser != Seat || state.Selections.ContainsKey("choose") || Step.AbilityId is not null
            || state.Steps is not [_, var first, var second]
            || Step.Operation.Arguments!.Keys.Any(k => k is not ("choiceId" or "source" or "prompt" or "required"))
            || Arg("required").ValueKind != JsonValueKind.False
            || Arg("source") is not { ValueKind: JsonValueKind.Array } source || source.GetArrayLength() != 2
            || source[0].ValueKind != JsonValueKind.String || source[1].ValueKind != JsonValueKind.String)
            return false;

        var key = "choice." + ArgText("choiceId");
        if (SingleDieBranch(first.Operation, key) is not { } a || SingleDieBranch(second.Operation, key) is not { } b
            || a.Pool == b.Pool || a.Id == b.Id
            || !(source[0].ValueEquals(a.Id) && source[1].ValueEquals(b.Id)
                || source[0].ValueEquals(b.Id) && source[1].ValueEquals(a.Id))
            || Board.Attack is not { ResultsLocked: false } attack || attack.Id != state.Window.AttackId)
            return false;

        var options = BoardActions.ResumeAttack(rules).CombinedRerollOptions(chooser);
        if (options.Length == 0)
            return false;
        var selected = Pick("poolDie", options, "免费重掷哪一颗？", always: true, optional: true,
            hideOptionCount: true, purpose: "reroll");
        if (rules.IsPaused)
            return true;

        // 到这里才替代原来的两个条件分支。跳过不记发动，不消耗次数。
        state.Steps.RemoveRange(1, 2);
        if (selected is not null)
            Output("rerollDie", ("pool", "attackOrDefense"), ("count", 1), ("selectedOption", selected));
        return true;
    }

    private static (string Id, string Pool)? SingleDieBranch(EffectOp branch, string key)
    {
        if (branch is not { Type: "if", Arguments: { Count: 2 } args }
            || args.GetValueOrDefault("condition") is not { ValueKind: JsonValueKind.Object } condition
            || condition.EnumerateObject().Count() != 4
            || condition.Deserialize<ConditionExpr>(Database.Json) is not
                { Type: "compare", Operator: "eq", Ref: var reference, Value: { ValueKind: JsonValueKind.String } value }
            || reference != key || args.GetValueOrDefault("then") is not { ValueKind: JsonValueKind.Array } then
            || then.GetArrayLength() != 1)
            return null;

        // 限定三个参数。指定骰种、改由对方选或重掷整池都必须按原分支执行。
        if (then[0].Deserialize<EffectOp>(Database.Json) is not { Type: "rerollDie", Arguments: { Count: 3 } reroll }
            || reroll.GetValueOrDefault("count") is not { ValueKind: JsonValueKind.Number } count || count.GetInt32() != 1
            || EffectRuntime.Text(reroll.GetValueOrDefault("choose")) != "required")
            return null;
        var pool = EffectRuntime.Text(reroll.GetValueOrDefault("pool"));
        return pool is "attack" or "defense" ? (value.GetString()!, pool) : null;
    }

    private void RerollDice()
    {
        var pool = ArgText("pool");
        var seed = (state.Trigger.Timing, pool) switch
        {
            (RuleTiming.TestRoll, "test") => state.Window.TestSeed,
            (RuleTiming.DiceRoll, "free") => state.Window.RollSeed,
            _ => null
        };
        if (pool is null || seed is null || state.Window.AttackId is not { } rollId)
        {
            AttackOutput();
            return;
        }

        var actions = new BoardActions(rules.Room, Board, Seat, default, rules);
        if (ArgText("choose") is not { } mode)
            AttackOutput();
        else
        {
            var options = actions.WindowRerollOptions(rollId, pool, ArgText("selector")).ToList();
            var choosingSeat = Board.Figures.Find(figure => figure.Id == state.Window.FigureId)?.Owner;
            if (pool == "free")
            {
                var roll = Board.Rolls.Single(item => item.Id == rollId);
                choosingSeat = roll.Seat;
                if (!StoryVisibility.CanSeeRoll(Board, roll, choosingSeat))
                    return;
            }
            var count = Read<TargetSpec>("countTargets") is { } contributors
                ? Candidates(contributors, limit: false).Length : Number("count", 1);
            var selected = new List<int>();
            while (selected.Count < count && options.Count > 0)
            {
                var key = pool == "test" ? "rerollTestDie" : "rerollFreeDie";
                var choice = Pick($"{key}.{selected.Count}", [.. options],
                    pool == "test" ? "重掷哪颗检定骰？" : "重掷哪颗骰？",
                    always: true, optional: mode == "optional", choosingSeat: choosingSeat, purpose: "reroll");
                if (rules.IsPaused)
                    return;
                if (choice is null)
                    break;
                selected.Add(int.Parse(choice, CultureInfo.InvariantCulture));
                options.RemoveAll(option => option.Id == choice);
            }
            foreach (var index in selected)
                Output("rerollDie", ("pool", pool), ("count", 1), ("index", index));
        }
        actions.ApplyWindowRerolls(rules, rollId, seed, state.Trigger.Key, pool);
    }

    private Dictionary<string, int> Cast(string[] dice, string? visibility)
    {
        var board = rules.Board;
        if (rules.IsPreview && dice.Length > 0)
            throw new PreviewRequiresRoll("费用窗口需要掷骰");
        var rolls = dice.Select(id =>
        {
            var die = rules.Room.Package.Dice.Single(item => item.Id == id);
            return new RollDie(id, "test", rules.Room.Next(board, "test:" + id, die.Faces.Length));
        }).ToArray();
        board.RecordRoll(new(RoomState.NewId(), rules.Sequence, Seat, "dice", "效果掷骰", null, null, null,
            rolls, new(0, 0, 0, 0, 0, 0, 0, []), null, false) { TargetAudience = RollAudience(visibility) }, rules);
        LogRoll(rolls, RollAudience(visibility));
        return SumRoll(rolls);
    }

    // 只有看得到骰面的一方才看得到这条日志。
    private void LogRoll(RollDie[] dice, string? audience)
    {
        if (dice.Length == 0)
            return;
        var names = dice.GroupBy(die => die.DieId).Select(group =>
        {
            var die = rules.Room.Package.Dice.Single(item => item.Id == group.Key);
            return $"{group.Count()} 颗{ContentName.Display(die.Name, die.NameZh)}";
        });
        var total = SumRoll(dice);
        var icons = total.Where(icon => icon.Value > 0).Select(icon => $"{icon.Value}【{RollFieldLabel(icon.Key)}】").ToArray();
        rules.Log("effect.roll", $"{EffectLabel}，掷 {string.Join("、", names)}，"
            + (icons.Length == 0 ? "什么都没掷出。" : $"掷出 {string.Join("、", icons)}。"), audience);
    }

    private string? RollAudience(string? visibility) =>
        StoryVisibility.Intersect(Audience, visibility switch
        {
            null or "all" => null, "p1" or "p2" => visibility, _ => Seat
        });

    private Dictionary<string, int> SumRoll(RollDie[] dice)
    {
        var faces = dice.Where(die => !die.ResultRemoved).Select(die =>
            rules.Room.Package.Dice.Single(item => item.Id == die.DieId).Faces[die.Face]).ToArray();
        return new()
        {
            ["accuracy"] = faces.Sum(face => face.Accuracy), ["surge"] = faces.Sum(face => face.Surge),
            ["damage"] = faces.Sum(face => face.Damage), ["block"] = faces.Sum(face => face.Block),
            ["evade"] = faces.Sum(face => face.Evade), ["dodge"] = faces.Sum(face => face.Dodge)
        };
    }
}
