using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private IEnumerable<(EffectTarget Target, AttackDef Attack)> AttackDiceSourceGroups()
    {
        if (rules.Room.Mode != "campaign" || Board.Attack is not { } attack || attack.Id != state.Window.AttackId)
            yield break;

        foreach (var target in DeploymentGroupTargets("open").Where(target => target.Owner == Seat))
        {
            var group = Board.Groups.Single(group => group.Id == target.Id);
            if (InstanceMarkers.Count(group.Markers, "power.damage") == 0
                && InstanceMarkers.Count(group.Markers, "power.surge") == 0)
                continue;

            var profile = rules.Room.Package.Units.Single(unit => unit.Id == group.UnitDefId).Attack;
            if (profile.Dice.Length > 0 || profile.DiceChoice is not null)
                yield return (target, profile);
        }
    }

    private void ReplaceAttackDiceFromOpenGroup()
    {
        var candidates = AttackDiceSourceGroups().ToArray();
        var options = candidates.Select(item => new ChoiceOptionView(item.Target.Id, item.Target.Label)).ToArray();
        if (Pick("replaceAttackDiceFromOpenGroup", options, "选择一张备战区部署牌", always: true) is not { } selected)
            return;

        var profile = candidates.Single(item => item.Target.Id == selected).Attack;
        Output("replaceAttackDiceFromOpenGroup", ("dice", profile.Dice), ("choice", profile.DiceChoice));
    }
}
