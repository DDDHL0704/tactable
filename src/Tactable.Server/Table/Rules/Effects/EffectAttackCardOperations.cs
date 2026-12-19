using System.Text.Json;
using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private IEnumerable<EffectTarget> RevealableGroups()
    {
        if (Seat != "p1" || rules.Room.Mode != "campaign" || Board.Attack is not { } attack
            || attack.Id != state.Window.AttackId)
            yield break;

        var units = Read<string[]>("unitDefIds")!;
        // 剧本预备组可能尚未创建实例，效果预留组则已有实例但不在常规开放组中。
        var reserved = Board.Groups.Where(group => group.Owner == Seat
                && Board.Story?.UnrevealedReserveGroups.ContainsKey(group.Id) == true)
            .Select(group => DeploymentGroupTarget(group, group.Label));
        var candidates = DeploymentGroupTargets("deployed").Concat(DeploymentGroupTargets("open"))
            .Concat(reserved).Concat(DeploymentGroupTargets("reserve"));
        foreach (var group in candidates.Where(item => item.Owner == Seat && item.UnitDefId is { } id && units.Contains(id))
                     .DistinctBy(item => item.Id))
            yield return group;
    }

    private void RevealDeploymentGroup()
    {
        var groups = RevealableGroups().ToArray();
        var options = groups.Select(group => new ChoiceOptionView(group.Id, group.Label)).ToArray();
        if (Pick("revealDeploymentGroup", options, "选择一组展示部署牌", always: true) is not { } selected)
            return;

        var unitId = groups.Single(group => group.Id == selected).UnitDefId;
        var unit = rules.Room.Package.Units.Single(item => item.Id == unitId);
        state.Values["revealedGroup.unitDefId"] = JsonSerializer.SerializeToElement(unit.Id);
        // 只公布所选定义。移除隐藏记录会让预备组提前变成可部署组。
        rules.Log("effect.revealDeploymentGroup", $"指挥官方展示部署牌「{ContentName.Display(unit.Name, unit.NameZh)}」。");
        state.Changed = true;
    }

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
