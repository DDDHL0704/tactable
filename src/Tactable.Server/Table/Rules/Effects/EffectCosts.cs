namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private bool PayCost()
    {
        var cost = Definition.Cost;
        if (state.CostPaid || cost is null)
            return true;
        // 涨落与每次选购次数由攻击流水线核算。只接收已购买的涌动效果。
        if (cost.Type == "surge" && state.Window.PurchasedEffectId != Source.Id)
            return false;
        var actions = checked((cost.Actions ?? 0) + (cost.Type == "action" ? cost.Amount : 0));
        var active = Board.Activation;
        if (actions > 0 && (active is null || active.Seat != Seat || ActionEngine.UnrestrictedActions(Board, active) < actions))
            return false;
        var resource = cost.Type is "action" or "surge" ? null
            : Board.Trackers.Find(item => item.Id == cost.Type && (item.Owner is null || item.Owner == Seat));
        if (cost.Type is not ("action" or "surge") && cost.Amount > 0 && (resource is null || resource.Value < cost.Amount))
            return false;

        if (Definition.Mode == "replacement" && (actions > 0 || cost.Amount > 0) &&
            Pick("pay", [new("pay", "支付并替代")], "是否支付效果费用？", optional: true) is null)
            return false;

        if (resource is not null)
            Board.Trackers[Board.Trackers.IndexOf(resource)] = ModePreset.WithTrackerValue(resource, resource.Value - cost.Amount);
        if (actions > 0)
        {
            Board.Activation = active! with { ActionsLeft = active.ActionsLeft - actions };
            if (Board.Activation.ActionsLeft == 0)
                Board.ActionState = Board.ActionState with { ActionsSpent = true };
        }
        state.Selections.Clear();
        state.SkipOption = null;
        state.CostPaid = true;
        state.Changed = true;
        return true;
    }
}
