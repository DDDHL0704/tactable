using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    internal const string TestRollContinuationId = "content.effect.continueTestRoll";
    internal const string TestBeforeRollContinuationId = "content.effect.continueTestBeforeRoll";
    internal const string TestResolveContinuationId = "content.effect.finishTest";

    private sealed record EffectTest(string Seat, string FigureId, string AttackId, string? Seed, EffectContinuation Effect,
        bool ApplyConditions = false);

    private bool testStarted;

    internal static bool IsEffectTest(RuleTrigger trigger) =>
        EffectRuntime.Field(trigger.Data, "effect").ValueKind == JsonValueKind.Object;

    private void Roll()
    {
        var store = ArgText("storeAs")!;
        var total = Cast(Read<string[]>("dice")!, ArgText("visibility"));
        state.Values[store] = JsonSerializer.SerializeToElement(total);
        foreach (var (key, value) in total)
            state.Values[$"{store}.{key}"] = JsonSerializer.SerializeToElement(value);
    }

    private void Test()
    {
        if (Target() is not { Figure: { } figure })
            return;
        var unit = FigureRules.CurrentFace(ActionEngine.Unit(rules.Room, figure), figure.IsWounded);
        var attribute = ArgText("attribute");
        if (attribute is null)
        {
            if (rules.IsPreview)
                throw new OperationError("费用窗口不能选择检定属性");
            var options = Read<string[]>("attributes")!
                .Select(id => new ChoiceOptionView(id, AttributeNames.Display(id))).ToArray();
            attribute = Pick("testAttribute", options, "请选择检定属性", choosingSeat: figure.Owner);
            if (attribute is null)
                return;
        }
        var pool = unit.Attributes?.GetValueOrDefault(attribute);
        var automatic = pool is null ? unit.FixedAttributeSuccesses
            ?? throw new OperationError("棋子缺少效果所需的检定属性") : (int?)null;
        var difficulty = Number("difficulty", 1);
        if (rules.IsPreview)
        {
            if (automatic is not { } fixedSuccesses)
                throw new OperationError("费用窗口需要掷骰");
            ApplyTestResult(figure.Id, fixedSuccesses, fixedSuccesses >= difficulty);
            return;
        }

        RollDie[] dice = [];
        byte[]? seed = null;
        string? seedText = null;
        if (pool is not null)
        {
            seed = RandomNumberGenerator.GetBytes(32);
            seedText = Convert.ToHexStringLower(seed);
            var actions = new BoardActions(rules.Room, Board, Seat, default, rules);
            dice = pool
                .Select((id, index) => actions.CastAttackDie(id, "test", seed, index)).ToArray();
        }

        var rollId = RoomState.NewId();
        var rolled = RolledSuccesses(rules, dice);
        var successes = automatic ?? rolled;
        Board.RecordRoll(new(rollId, rules.Sequence, Seat, "test", attribute, figure.Id, null, null,
            dice, new(0, 0, 0, 0, 0, 0, 0, []), null, false)
        {
            TargetAudience = Seat,
            Test = new(Definition.Id, difficulty, rolled, successes, 0, successes >= difficulty)
            {
                AutomaticSuccesses = automatic
            }
        }, rules);

        // 检定出现在其他效果中时，须先完成响应和分支，再继续原时点的队列。
        var test = new EffectTest(figure.Owner, figure.Id, rollId, seedText, state, ApplyConditions: true);
        rules.EnqueueNext(RuleTiming.TestBeforeRoll, rollId, JsonSerializer.SerializeToElement(test, Database.Json),
            TestBeforeRollContinuationId);
        testStarted = true;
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
        actions.ApplyTestRerolls(rules, test.AttackId, test.Seed, trigger.Key);
        rules.EnqueueNext(RuleTiming.TestResolve, trigger.Key, trigger.Data.Value, TestResolveContinuationId);
    }

    internal static void FinishTest(RuleBatchContext rules, RuleTrigger trigger)
    {
        var test = trigger.Data!.Value.Deserialize<EffectTest>(Database.Json)!;
        var index = rules.Board.Rolls.FindIndex(roll => roll.Id == test.AttackId);
        var roll = rules.Board.Rolls[index];
        var result = roll.Test!;
        var modifier = BoardActions.TakeTestSuccessModifiers(rules, trigger.Key);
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
            roll.TargetAudience);
        test.Effect.Changed = true;
        var execution = new EffectExecution(rules, test.Effect);
        execution.ApplyTestResult(test.FigureId, successes, passed);
        execution.CompleteStep();
        execution.Continue();
    }

    private static int RolledSuccesses(RuleBatchContext rules, RollDie[] dice) =>
        dice.Sum(die => rules.Room.Package.Dice.Single(definition => definition.Id == die.DieId).Faces[die.Face].Surge);

    private void ApplyTestResult(string figureId, int successes, bool passed)
    {
        if (ArgText("storeAs") is { } store)
            state.Values[store] = JsonSerializer.SerializeToElement(successes);

        Insert(Read<EffectOp[]>(passed ? "onSuccess" : "onFailure") ?? [], figureId);
    }

    private void ChooseDieFace()
    {
        var actions = new BoardActions(rules.Room, Board, Seat, default, rules);
        var attackIcons = Arg("attackIcons").ValueKind == JsonValueKind.Number ? Number("attackIcons") : (int?)null;
        var setsRerollResult = state.Trigger.Timing == RuleTiming.AttackRoll;
        var die = Pick("turnDie", actions.AttackDiceToChooseFace(attackIcons, requireRerollable: setsRerollResult), "请选择要设置骰面的攻击骰",
            optional: ArgText("choose") == "optional");
        if (die is null)
            return;

        var index = int.Parse(die, CultureInfo.InvariantCulture);
        var face = Pick("turnDieFace", actions.AttackDieFaces(index, includeCurrent: setsRerollResult), "请选择这颗骰的新结果");
        if (face is null)
            return;
        actions.SetAttackDieFace(rules, index, int.Parse(face, CultureInfo.InvariantCulture), setsRerollResult,
            requireRerollable: setsRerollResult);
        state.Changed = true;
    }

    private void RerollDice()
    {
        if (state.Trigger.Timing != RuleTiming.TestRoll || ArgText("pool") != "test"
            || state.Window is not { AttackId: { } rollId, TestSeed: { } seed })
        {
            AttackOutput();
            return;
        }

        var actions = new BoardActions(rules.Room, Board, Seat, default, rules);
        if (ArgText("choose") is not { } mode)
            AttackOutput();
        else
        {
            var options = actions.TestRerollOptions(rollId, ArgText("selector")).ToList();
            var count = Number("count", 1);
            var selected = new List<int>();
            while (selected.Count < count && options.Count > 0)
            {
                var choice = Pick($"rerollTestDie.{selected.Count}", [.. options], "请选择要重掷的检定骰",
                    always: true, optional: mode == "optional",
                    choosingSeat: Board.Figures.Find(figure => figure.Id == state.Window.FigureId)?.Owner);
                if (rules.IsPaused)
                    return;
                if (choice is null)
                    break;
                selected.Add(int.Parse(choice, CultureInfo.InvariantCulture));
                options.RemoveAll(option => option.Id == choice);
            }
            foreach (var index in selected)
                Output("rerollDie", ("pool", "test"), ("count", 1), ("index", index));
        }
        actions.ApplyTestRerolls(rules, rollId, seed, state.Trigger.Key);
    }

    private Dictionary<string, int> Cast(string[] dice, string? visibility)
    {
        var board = rules.Board;
        if (rules.IsPreview && dice.Length > 0)
            throw new OperationError("费用窗口需要掷骰");
        var faces = new List<DieFace>();
        var rolls = dice.Select(id =>
        {
            var die = rules.Room.Package.Dice.Single(item => item.Id == id);
            var face = RandomNumberGenerator.GetInt32(die.Faces.Length);
            faces.Add(die.Faces[face]);
            return new RollDie(id, "test", face);
        }).ToArray();
        var audience = visibility switch { "all" => Audience, "p1" or "p2" => visibility, _ => Seat };
        board.RecordRoll(new(RoomState.NewId(), rules.Sequence, Seat, "dice", "效果掷骰", null, null, null,
            rolls, new(0, 0, 0, 0, 0, 0, 0, []), null, false) { TargetAudience = audience }, rules);
        state.Changed = true;
        return new()
        {
            ["accuracy"] = faces.Sum(face => face.Accuracy), ["surge"] = faces.Sum(face => face.Surge),
            ["damage"] = faces.Sum(face => face.Damage), ["block"] = faces.Sum(face => face.Block),
            ["evade"] = faces.Sum(face => face.Evade), ["dodge"] = faces.Sum(face => face.Dodge)
        };
    }
}
