namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private bool PayCost()
    {
        var cost = Definition.Cost;
        if (state.CostPaid)
            return true;

        var onDeclaration = EffectRuntime.OffersOnDeclaration(Definition, state.Trigger.Timing);
        if (cost is null)
        {
            // 确认随批次保存，多步效果中间再次待选时沿用这次确认。
            state.CostPaid = !onDeclaration || ConfirmUse("使用");
            return state.CostPaid;
        }
        // 涨落与每次选购次数由攻击流水线核算。只接收已购买的涌动效果。
        if (cost.Type == "surge" && state.Window.PurchasedEffectId != Source.Id)
            return false;
        var actions = checked((cost.Actions ?? 0) + (cost.Type == "action" ? cost.Amount : 0));
        var active = Board.Activation;
        if (actions > 0 && (active is null || active.Seat != Seat || ActionEngine.UnrestrictedActions(Board, active) < actions))
            return false;
        var markerHolder = cost.Marker is { } marker ? MarkerPayer(marker) : null;
        if (cost.Marker is { } markerCost && (markerHolder is null ||
            InstanceMarkers.Count(markerHolder.Markers, markerCost.Id) < cost.Amount))
            return false;
        // 旧内容可以把 marker 当作普通计数器编号。
        var paysResource = cost.Marker is null && cost.Type is not (null or "action" or "surge");
        var resource = paysResource
            ? Board.Trackers.Find(item => item.Id == cost.Type && (item.Owner is null || item.Owner == Seat)) : null;
        if (paysResource && cost.Amount > 0 && (resource is null || resource.Value < cost.Amount))
            return false;
        var payer = cost.Strain is { } strain ? StrainPayer(strain) : null;
        if (cost.Strain is not null && payer is null)
            return false;

        if (cost.Optional == true || onDeclaration)
        {
            var label = cost.Strain is { } amount ? $"支付 {amount} 点疲劳并使用" : "支付并使用";
            if (!ConfirmUse(label, "pay"))
                return false;
        }
        else if (Definition.Mode == "replacement" && (actions > 0 || cost.Amount > 0 || payer is not null)
            && Pick("pay", [new("pay", "支付并替代")], "是否支付效果费用？", optional: true) is null)
            return false;

        if (payer is not null && cost.Strain is { } paidStrain)
        {
            var changed = FigureDamage.ChangeStrain(rules, payer.Id, StrainMode.Pay, paidStrain);
            LogFigureResult(payer, $"支付 {paidStrain} 点疲劳，{payer.Strain} → {changed.Strain}。", "effect.cost");
        }
        if (markerHolder is not null && cost.Marker is { } paidMarker)
        {
            var label = InstanceMarkers.Label(markerHolder.Markers, paidMarker.Id);
            StoreMarkers(markerHolder, InstanceMarkers.Change(markerHolder.Markers, paidMarker.Id, label, -cost.Amount));
            LogMarkerChange(markerHolder, paidMarker.Id, label, -cost.Amount, "effect.cost");
        }
        if (resource is not null)
        {
            var updated = ModePreset.SetTracker(rules.Room, Board, Board.Trackers.IndexOf(resource), resource.Value - cost.Amount);
            rules.Log("effect.cost", $"使用{EffectLabel}，支付 {cost.Amount} 点{resource.Name}，{resource.Value} → {updated.Value}。",
                Stories.StoryVisibility.Intersect(Audience, resource.Owner));
        }
        if (actions > 0)
        {
            Board.Activation = active! with { ActionsLeft = active.ActionsLeft - actions };
            rules.Log("effect.cost", $"使用{EffectLabel}，花费 {actions} 个行动，剩余 {Board.Activation.ActionsLeft} 个。", Audience);
            if (Board.Activation.ActionsLeft == 0)
                Board.ActionState = Board.ActionState with { ActionsSpent = true };
        }
        state.Selections.Clear();
        state.SkipOption = null;
        state.CostPaid = true;
        state.Changed = true;
        return true;
    }

    private bool ConfirmUse(string label, string optionId = "use") =>
        Pick(optionId, [new(optionId, label)],
            Definition.Hint?.TextZh ?? Definition.Hint?.Text ?? $"是否使用 {Source.Label} 的效果？", optional: true) is not null;

    internal bool CanPayPreviewCosts() =>
        (Definition.Cost?.Strain is not { } strain || StrainPayer(strain) is not null)
        && (Definition.Cost is not { Marker: { } marker } cost ||
            MarkerPayer(marker) is { } holder && InstanceMarkers.Count(holder.Markers, marker.Id) >= cost.Amount);

    private FigureView? StrainPayer(int amount)
    {
        // 费用由效果所属英雄支付。强制承受的疲劳走 strain 操作，可溢出为伤害（规则参考第 23 页）。
        var figure = Board.Figures.Find(item => item.Id == Source.FigureId && item.Owner == Seat && EffectRuntime.InPlay(item));
        return figure is not null && FigureDamage.Endurance(rules.Room, Board, figure) is { } endurance
            && amount <= endurance - figure.Strain ? figure : null;
    }
}
