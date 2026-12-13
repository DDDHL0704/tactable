using System.Security.Cryptography;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    private int RollFigureDamage(string[] pool, FigureView target, string? audience)
    {
        var definitions = room.Package.Dice.ToDictionary(die => die.Id);
        var dice = pool.Select(id => new RollDie(id, "free", RandomNumberGenerator.GetInt32(definitions[id].Faces.Length)))
            .ToArray();
        var damage = dice.Sum(die => definitions[die.DieId].Faces[die.Face].Damage);
        board.RecordRoll(new(RoomState.NewId(), seq, target.Owner, "dice", "剧本伤害掷骰", null, target.Id,
            null, dice, new(0, 0, 0, 0, 0, 0, 0, []), null, true) { TargetAudience = audience }, batch);
        return damage;
    }

    private StoryLog TestFigure(StoryAction action, string? timing, StoryEventDef? item)
    {
        var selector = action.Selector!;
        var test = action.Test!;
        var cells = selector.Match == "entered" ? PositionCells(action.RegionId, action.Refs, action.Within ?? 0) : null;
        var figures = board.Figures.Where(figure => IsDeployed(figure) && SelectsFigure(selector, figure)
                && (cells is null || EnteredPosition(figure, candidate => IsAtPosition(candidate, cells))))
            .Take(2).ToArray();
        if (figures.Length != 1)
            return new("figure.test", "检定需要恰好一枚符合条件的在场棋子", "p1");

        var figure = figures[0];
        var unit = FigureRules.CurrentFace(ActionEngine.Unit(room, figure), figure.IsWounded);
        var attributes = unit.Attributes?.GetValueOrDefault(test.Attribute);
        var automatic = attributes is null ? unit.FixedAttributeSuccesses : null;
        if (attributes is null && automatic is null)
            return new("figure.test", "当前单位面缺少剧本检定所需的属性骰池", "p1");

        var audience = StoryVisibility.Intersect(figure.Owner, item?.Audience);
        var conditions = automatic is null ? FigureConditionHooks.CaptureRoll(batch!, figure.Id, ConditionRollRole.Test) : null;
        string[] pool = [.. attributes ?? [], .. conditions?.Modifier.AddedDice ?? []];
        var definitions = room.Package.Dice.ToDictionary(die => die.Id);
        var dice = pool.Select(id => new RollDie(id, "test", RandomNumberGenerator.GetInt32(definitions[id].Faces.Length)))
            .ToArray();
        var result = InteractionEngine.ResolveCheck(pool, dice, definitions, test.RequiredSuccesses, "figure.test",
            automaticSuccesses: automatic ?? 0);
        board.RecordRoll(new(RoomState.NewId(), seq, figure.Owner, "test", test.Attribute, figure.Id,
            null, null, dice, new(0, 0, 0, 0, 0, 0, 0, []), null, true)
        {
            TargetAudience = audience,
            Test = new(item?.Id ?? "figure.test", test.RequiredSuccesses, result.RolledSuccesses, result.TotalSuccesses, 0, result.Passed)
            {
                AutomaticSuccesses = automatic
            }
        }, batch);
        if (conditions is not null)
            FigureConditionHooks.ResolveRoll(batch!, figure.Id, conditions, audience);

        var followUp = result.Passed ? test.OnSuccessEventId : test.OnFailureEventId;
        if (followUp is not null)
            FollowEvent(followUp, "event.run", timing);

        var outcome = result.Passed ? "成功" : "失败";
        return new("figure.test", $"{figure.Label} 检定「{AttributeNames.Display(test.Attribute)}」得到 {result.TotalSuccesses}/{test.RequiredSuccesses} 点，{outcome}", audience);
    }
}
