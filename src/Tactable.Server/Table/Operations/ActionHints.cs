using Tactable.Geometry;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    // 只在行动席投影时随原有候选收集原因，不为提示再枚举一次攻击和互动。
    internal bool ExplainActions { get; init; }
    private string? attackBlock;
    private bool noSight;
    private int? nearestEnemy;
    private (int Distance, string Label)? nearestObject;
    private string? interactionBlock;
    internal List<RegionShortfall> RegionShortfalls { get; } = [];

    internal string AttackHint => attackBlock ?? (noSight ? "视线内没有能打的敌人，换个位置"
        : nearestEnemy is { } distance ? $"近战范围内没有敌人，最近的相距 {distance} 格" : "没有可攻击的敌人");
    internal string InteractionHint => interactionBlock ?? (nearestObject is { } item
        ? $"最近的{item.Label}相距{item.Distance}格，先靠近" : "附近没有能互动的东西");
    internal string InteractionHintKind => interactionBlock is null ? "range" : "blocked";

    private void ExplainAttack(BoardGeometry geometry, FigureView actor, AttackCandidate candidate)
    {
        if (candidate.Target.Kind != "figure" || !StoryVisibility.CanSeeFigure(board, candidate.Target.Id, seat))
            return;
        switch (candidate.Reason)
        {
            case Targeting.OutOfSight:
                noSight = true;
                break;
            case Targeting.NotAdjacent or Targeting.BeyondReach:
                if (geometry.Distance(MeasureTarget.ForFigure(actor.Id), MeasureTarget.ForFigure(candidate.Target.Id))
                    is { } distance && (nearestEnemy is null || distance < nearestEnemy))
                    nearestEnemy = distance;
                break;
            default:
                attackBlock ??= candidate.Reason;
                break;
        }
    }

    private void ExplainInteraction(BoardGeometry geometry, FigureView actor, AttackTarget target,
        InteractionTarget position, string? reason)
    {
        if (target.Kind == "figure" && !StoryVisibility.CanSeeFigure(board, target.Id, seat))
            return;
        var from = MeasureTarget.ForFigure(actor.Id);
        var distance = position.TokenEndpoint is { } end ? geometry.Distance(from, end)
            : position.Cells.Select(cell => geometry.Distance(from, MeasureTarget.At(cell))).Min();
        if (distance is not { } steps)
            return;
        if (target.Kind == "door")
            steps++;
        if (reason is not null)
        {
            if (steps <= 1)
                interactionBlock ??= reason;
            return;
        }
        if (nearestObject is { } old && old.Distance <= steps)
            return;
        var label = target.Kind switch
        {
            "door" => "门",
            "token" when !SeesFace(target.Id) => RequireInteractionToken(target.Id).PublicKind ?? TokenFaces.HiddenLabel,
            "token" => TokenLabel(RequireInteractionToken(target.Id)),
            "figure" => "棋子",
            _ => "区域"
        };
        nearestObject = (steps, label);
    }
}
