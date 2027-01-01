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

    private void ShowDeploymentRoster()
    {
        if (Board.Story is not { } story || rules.Room.Mode != "campaign")
            return;

        // 只报告亮出的牌面，保留同名副本，不改变原组的可见性和部署资格。
        var hand = new List<UnitDef>();
        var reserve = new List<string>();
        foreach (var group in Board.Groups.Where(group => group.Owner == "p1" && !group.SeatCompanion))
        {
            var unit = rules.Room.Package.Units.Single(item => item.Id == group.UnitDefId);
            if (story.UnrevealedReserveGroups.ContainsKey(group.Id)
                && story.OpenDeploymentGroups?.Contains(group.Id) != true
                && !story.AdditionalOpenDeploymentGroups.Contains(group.Id))
                reserve.Add(ContentName.Display(unit.Name, unit.NameZh));
            else if (StatusDeployment.Options(Board, rules.Room.Package, group, unit,
                         Board.Figures.Where(f => f.GroupId == group.Id).ToArray()).Deploy)
                hand.Add(unit);
        }

        // 剧本预备组在首次进场前没有组实例。
        var scenario = rules.Room.Package.Scenarios.Single(item => item.Id == rules.Room.ScenarioId);
        foreach (var group in scenario.Script?.Setup?.Groups ?? [])
        {
            if (group.Seat != "p1" || !group.Reserve || story.Groups.ContainsKey(group.Ref))
                continue;
            var unit = rules.Room.Package.Units.Single(item => item.Id == group.UnitDefId);
            reserve.Add(ContentName.Display(unit.Name, unit.NameZh));
        }

        // 预备区仍按原规则写入文字。弹出的手牌只列本次实际亮出的手牌，空手也要记录。
        var units = hand.Select(unit => unit.Id).ToArray();
        var claimed = state.Trigger.Timing == RuleTiming.SupplyDraw && state.Window.CardId is { } cardId
            && rules.RevealSupplyHand(cardId, units);
        var handNames = hand.Select(unit => ContentName.Display(unit.Name, unit.NameZh)).ToList();
        static string Names(List<string> names) => names.Count == 0 ? "无" : string.Join("、", names);
        rules.Log("effect.showDeploymentRoster",
            $"{rules.Room.Seats["p1"].Label}展示部署牌。手牌区「{Names(handNames)}」，预备区「{Names(reserve)}」。",
            changes: claimed ? null : [LogChange.Reveal(null, "stay", units) with { FromZoneId = "owned" }]);
        state.Changed = true;
    }

    private void RevealDeploymentGroup()
    {
        var groups = RevealableGroups().ToArray();
        var options = groups.Select(group => new ChoiceOptionView(group.Id, group.Label)).ToArray();
        if (Pick("revealDeploymentGroup", options, "展示哪组的部署牌？", always: true, hideOptionCount: true) is not { } selected)
            return;

        var unitId = groups.Single(group => group.Id == selected).UnitDefId;
        var unit = rules.Room.Package.Units.Single(item => item.Id == unitId);
        state.Values["revealedGroup.unitDefId"] = JsonSerializer.SerializeToElement(unit.Id);
        // 只公布所选定义。移除隐藏记录会让预备组提前变成可部署组。
        rules.Log("effect.revealDeploymentGroup", $"指挥官方展示部署牌「{ContentName.Display(unit.Name, unit.NameZh)}」。",
            changes: [LogChange.Reveal(null, "stay", [unit.Id]) with { FromZoneId = "owned" }]);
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
        if (Pick("replaceAttackDiceFromOpenGroup", options, "选备战区哪张部署牌？", always: true, hideOptionCount: true) is not { } selected)
            return;

        var profile = candidates.Single(item => item.Target.Id == selected).Attack;
        Output("replaceAttackDiceFromOpenGroup", ("dice", profile.Dice), ("choice", profile.DiceChoice));
    }
}
