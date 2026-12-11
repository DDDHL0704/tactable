using System.Security.Cryptography;
using System.Text.Json;
using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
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
        var attribute = ArgText("attribute")!;
        int successes;
        if (unit.Attributes?.GetValueOrDefault(attribute) is { } dice)
        {
            var conditions = FigureConditionHooks.CaptureRoll(rules, figure.Id, ConditionRollRole.Test);
            successes = Cast([.. dice, .. conditions.Modifier.AddedDice], "owner")["surge"];
            FigureConditionHooks.ResolveRoll(rules, figure.Id, conditions, Seat);
        }
        else
        {
            successes = unit.FixedAttributeSuccesses ?? throw new OperationError("棋子缺少效果所需的检定属性");
            rules.Log("effect.test", $"{figure.Label} 检定「{attribute}」自动取得 {successes} 点", Seat);
        }

        if (ArgText("storeAs") is { } store)
            state.Values[store] = JsonSerializer.SerializeToElement(successes);

        Insert(Read<EffectOp[]>(successes >= Number("difficulty", 1) ? "onSuccess" : "onFailure") ?? [], figure.Id);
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
        board.Rolls.Add(new(RoomState.NewId(), rules.Sequence, Seat, "dice", "效果掷骰", null, null, null,
            rolls, new(0, 0, 0, 0, 0, 0, 0, []), null, false) { TargetAudience = audience });
        if (board.Rolls.Count > 20)
            board.Rolls.RemoveAt(0);
        state.Changed = true;
        return new()
        {
            ["accuracy"] = faces.Sum(face => face.Accuracy), ["surge"] = faces.Sum(face => face.Surge),
            ["damage"] = faces.Sum(face => face.Damage), ["block"] = faces.Sum(face => face.Block),
            ["evade"] = faces.Sum(face => face.Evade), ["dodge"] = faces.Sum(face => face.Dodge)
        };
    }
}
