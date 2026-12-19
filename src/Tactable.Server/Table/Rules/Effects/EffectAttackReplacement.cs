using Tactable.Geometry;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private AttackPosition[] ReplacementPositions(EffectTarget target, bool? ignoreRange = null) =>
        state.Trigger.Timing == RuleTiming.AttackReplaceTarget && target.Figure is not null
            ? BoardActions.AttackReplacementPositions(rules, state.Window.AttackId, target.Id,
                ignoreRange ?? Arg("ignoreRange").ValueKind == System.Text.Json.JsonValueKind.True) : [];

    private bool CanReplaceAttackTargetWith(EffectTarget target, bool? ignoreRange = null) =>
        ReplacementPositions(target, ignoreRange).Length > 0;

    private void ReplaceAttackTarget()
    {
        var target = ArgText("target") is { } reference
            ? FindTarget(Reference(reference))
            : Target(legal: target => CanReplaceAttackTargetWith(target,
                Arg("ignoreRange").ValueKind == System.Text.Json.JsonValueKind.True), prompt: "请选择替代攻击目标");
        if (target is null)
            return;

        var positions = ReplacementPositions(target);
        var options = positions.Select((position, index) =>
        {
            var cell = position.Cell!.Value;
            return new ChoiceOptionView(index.ToString(), CellLabel.For(cell.X, cell.Y) + position.PositionLabel) { Cell = cell };
        }).ToArray();
        var selected = Pick("replacementCell", options, "请选择替代目标的一个占格");
        if (selected is null)
            return;

        BoardActions.ReplaceAttackTarget(rules, positions[int.Parse(selected)],
            Arg("ignoreRange").ValueKind == System.Text.Json.JsonValueKind.True);
        state.Changed = true;
    }
}
