using Tactable.Geometry;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private AttackPosition[] ReplacementPositions(EffectTarget target) =>
        state.Trigger.Timing == RuleTiming.AttackReplaceTarget && target.Figure is not null
            ? BoardActions.AttackReplacementPositions(rules, state.Window.AttackId, target.Id) : [];

    private bool CanReplaceAttackTargetWith(EffectTarget target) => ReplacementPositions(target).Length > 0;

    private void ReplaceAttackTarget()
    {
        var target = ArgText("target") is { } reference
            ? FindTarget(Reference(reference))
            : Target(legal: CanReplaceAttackTargetWith, prompt: "请选择替代攻击目标");
        if (target is null)
            return;

        var positions = ReplacementPositions(target);
        var options = positions.Select((position, index) =>
        {
            var cell = position.Cell!.Value;
            return new ChoiceOptionView(index.ToString(), CellLabel.For(cell.X, cell.Y)) { Cell = cell };
        }).ToArray();
        var selected = Pick("replacementCell", options, "请选择替代目标的一个占格");
        if (selected is null)
            return;

        BoardActions.ReplaceAttackTarget(rules, positions[int.Parse(selected)]);
        state.Changed = true;
    }
}
