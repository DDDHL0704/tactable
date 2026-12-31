using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal enum InteractionTargetKind { Door, Terminal, Crate, Objective, Figure, Region }

internal sealed record InteractionTarget(string Id, InteractionTargetKind Kind, IReadOnlyList<Cell> Cells,
    bool Locked = false, MeasureTarget? TokenEndpoint = null);

internal sealed record InteractionRule(string Id, InteractionTargetKind TargetKind, string ResultActionId,
    string? TargetId = null, AttributeCheck? Check = null, bool CanUseOnLockedDoor = false, string? ProgressId = null,
    int? MovementPointCost = null, bool ActorInTargetRegion = false, string? MissionInteractionId = null,
    bool OncePerActivation = false, string? ActionLabel = null);

internal sealed record AttributeCheck(string Attribute, int RequiredSuccesses, int Penalty = 0,
    bool RetainSuccesses = true, string? Reveal = null, bool OncePassed = false)
{
    public bool SharedProgress { get; init; }
    public int AdjacentBonus { get; init; }
    public string[]? CombinedAttributes { get; init; }
    public StoryCheckThreatResponse? ThreatResponse { get; init; }
    public StoryCheckStrainBonus? StrainBonus { get; init; }
    public bool OncePerTarget { get; init; }
    public int? StrainReroll { get; init; }
    public int? StrainRerollLimit { get; init; }
    public int? DamagePerSuccess { get; init; }
}

internal sealed record InteractionOption(string TargetId, InteractionRule Rule, int Distance);

internal sealed record InteractionCheckResult(int RolledSuccesses, int TotalSuccesses, int RetainedSuccesses,
    string? ResultActionId)
{
    public bool Passed => ResultActionId is not null;
}

internal static class InteractionEngine
{
    // 调用方沿用门、补给和剧本的可见性与资格判定，只传当前可用的目标和规则。
    public static IReadOnlyList<InteractionOption> LegalInteractions(BoardGeometry geometry, Figure figure,
        IEnumerable<InteractionTarget> targets, IReadOnlyList<InteractionRule> rules, int objectRange = 1)
    {
        var origin = MeasureTarget.ForFigure(figure.Id);
        if (geometry.Distance(origin, origin) is null)
            return [];

        var options = new List<InteractionOption>();
        foreach (var target in targets)
        {
            var distance = target.TokenEndpoint is { } endpoint
                ? geometry.Distance(origin, endpoint)
                : target.Cells.Select(cell => geometry.Distance(origin, MeasureTarget.At(cell))).Min();
            // 门用共边格测距，门本身再占一格。物件距离加成不适用于棋子。
            var limit = target.Kind switch
            {
                InteractionTargetKind.Door => objectRange - 1,
                InteractionTargetKind.Figure or InteractionTargetKind.Region => 1,
                _ => objectRange
            };
            // 默认要求同格或相邻，隔着墙的瞭望格不算。加长了的距离按数格。
            var inRange = target.Kind == InteractionTargetKind.Door || limit > 1 ? distance <= limit
                : target.TokenEndpoint is { } location ? geometry.IsWithin(origin, location, limit)
                : target.Cells.Any(cell => geometry.IsWithin(origin, MeasureTarget.At(cell), limit));
            foreach (var rule in rules)
            {
                if (rule.TargetKind == target.Kind && (rule.TargetId is null || rule.TargetId == target.Id)
                    && (inRange || rule.ActorInTargetRegion) && (!target.Locked || rule.CanUseOnLockedDoor))
                    options.Add(new(target.Id, rule, inRange ? distance!.Value : 0));
            }
        }
        return options;
    }

    public static IReadOnlyList<string> DicePool(UnitDef unit, bool wounded, string attribute) =>
        FigureRules.CurrentFace(unit, wounded).Attributes?.GetValueOrDefault(attribute)
        ?? throw new ArgumentException("当前单位面没有该属性的检定骰池", nameof(attribute));

    // 房间层生成并保存骰面及种子。这里只读骰面，避免重放时再掷骰。
    public static InteractionCheckResult ResolveCheck(IReadOnlyList<string> pool, IReadOnlyList<RollDie> dice,
        IReadOnlyDictionary<string, DieDef> definitions, int requiredSuccesses, string resultActionId,
        int retainedSuccesses = 0, int penalty = 0, int automaticSuccesses = 0, int successModifier = 0)
    {
        if (!pool.SequenceEqual(dice.Select(die => die.DieId)))
            throw new ArgumentException("检定结果须与属性骰池一致", nameof(dice));

        // 每个电符号计一次成功，同一骰面可以有多个。未达标的成功留给同一目标的下次检定。
        var rolled = dice.Where(die => !die.ResultRemoved).Sum(die => definitions[die.DieId].Faces[die.Face].Surge);
        var total = TotalSuccesses(rolled, automaticSuccesses, penalty, retainedSuccesses, successModifier);
        return total >= requiredSuccesses
            ? new(rolled, total, 0, resultActionId)
            : new(rolled, total, total, null);
    }

    // 先扣检定难度，再合入保留的成功和本次额外修正。
    internal static int TotalSuccesses(int rolled, int automatic, int penalty, int retained, int modifier) =>
        Math.Max(0, checked(Math.Max(0, rolled + automatic - penalty) + retained + modifier));
}
