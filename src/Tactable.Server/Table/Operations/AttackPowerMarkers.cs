using System.Text.Json;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private const string AttackPowerChoice = "attack.powerMarker";

    private FigureView? PowerMarkerParticipant(bool defending)
    {
        var position = CurrentAttack.Position!;
        if (defending && (position.Target.Kind != "figure" || position.Target.Id == CurrentAttack.AttackerId))
            return null;
        var id = defending ? position.Target.Id : CurrentAttack.AttackerId;
        return board.Figures.Find(figure => figure.Id == id && IsAttackFigure(figure));
    }

    private void OfferAttackPowerMarker(RuleBatchContext rules, bool defending)
    {
        var figure = PowerMarkerParticipant(defending);
        var options = InstanceMarkers.Power.Where(marker => InstanceMarkers.Count(figure?.Markers, marker.Id) > 0)
            .Select(marker => new ChoiceOptionView(marker.Id, $"花费{marker.Label}，+1【{marker.ResultLabel}】")).ToArray();
        if (options.Length == 0)
        {
            ContinueAfterPowerMarker(rules, defending);
            return;
        }
        var role = defending ? "防守" : "攻击";
        rules.Ask(figure!.Owner, AttackPowerChoice, $"{GroupDisplay.Figure(board, figure)} {role}，可花费 1 枚强化标记",
            [.. options, new(Pass, "不花费")], AttackPowerChoice, JsonSerializer.SerializeToElement(defending));
    }

    private void ResolveAttackPowerMarker(RuleBatchContext rules, string option, bool defending)
    {
        if (option != Pass)
        {
            var figure = PowerMarkerParticipant(defending) ?? throw new OperationError("棋子已离场");
            var marker = InstanceMarkers.Power.Single(item => item.Id == option);
            var before = InstanceMarkers.Count(figure.Markers, marker.Id);
            if (before == 0)
                throw new OperationError("棋子没有这枚强化标记");
            var remaining = InstanceMarkers.Change(figure.Markers, marker.Id, marker.Label, -1);
            board.Figures[board.Figures.IndexOf(figure)] = figure with { Markers = remaining.Length > 0 ? remaining : null };
            rules.EffectOutputs.Add(new(CurrentAttack.Id, "modifyRoll",
                EffectRuntime.Fields(("roll", "current"), ("field", marker.Field), ("delta", 1)), CurrentAttack.Id, figure.Owner));
            rules.Log(AttackPowerChoice,
                $"{GroupDisplay.Figure(board, figure)} 花费 1 枚{marker.Label}，{before} → {before - 1}，本次攻击 +1【{marker.ResultLabel}】。",
                AttackAudience(CurrentAttack.AttackerId, CurrentAttack.Position!.Target));
        }
        ContinueAfterPowerMarker(rules, defending);
    }

    private void ContinueAfterPowerMarker(RuleBatchContext rules, bool defending)
    {
        if (defending)
            PrepareAttackDice(rules);
        else
            OfferAttackPowerMarker(rules, defending: true);
    }
}
