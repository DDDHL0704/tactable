using Tactable.Server.Content;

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
        var actions = ActionCost(cost);
        var active = Board.Activation;
        if (!CanPayActionCost(actions))
            return false;
        var markerHolder = cost.Marker is { } marker ? MarkerPayer(marker) : null;
        if (cost.Marker is { } markerCost && (markerHolder is null ||
            InstanceMarkers.Count(markerHolder.Markers, markerCost.Id) < cost.Amount))
            return false;
        if (!CanPayResourceCost(cost, out var resource))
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
            SpendMarkers(markerHolder, paidMarker.Id, label, cost.Amount);
        }
        if (resource is not null)
        {
            var updated = ModePreset.SetTracker(rules.Room, Board, Board.Trackers.IndexOf(resource), resource.Value - cost.Amount);
            rules.Log("effect.cost", $"使用{EffectLabel}，支付 {cost.Amount} 点{resource.Name}，{resource.Value} → {updated.Value}。",
                Stories.StoryVisibility.Intersect(Audience, resource.Owner));
        }
        if (actions > 0)
        {
            if (cost.CountsAsAttack)
                ActionEngine.CompleteEffectAttackAction(rules, active!, actions);
            else
            {
                Board.Activation = active! with { ActionsLeft = active.ActionsLeft - actions };
                if (Board.Activation.ActionsLeft == 0)
                    Board.ActionState = Board.ActionState with { ActionsSpent = true };
            }
            rules.Log("effect.cost", $"使用{EffectLabel}，花费 {actions} 个行动，剩余 {Board.Activation!.ActionsLeft} 个。", Audience);
        }
        state.Selections.Clear();
        state.SkipOption = null;
        state.CostPaid = true;
        state.Changed = true;
        return true;
    }

    private bool ConfirmUse(string label, string optionId = "use") =>
        Pick(optionId, [new(optionId, label)],
            Definition.Hint?.TextZh ?? Definition.Hint?.Text ?? $"是否使用{EffectLabel}？", optional: true) is not null;

    internal bool CanPayPreviewCosts() =>
        CanPayActionCost(ActionCost(Definition.Cost))
        && CanPayResourceCost(Definition.Cost, out _)
        && (Definition.Cost?.Strain is not { } strain || StrainPayer(strain) is not null)
        && (Definition.Cost is not { Marker: { } marker } cost ||
            MarkerPayer(marker) is { } holder && InstanceMarkers.Count(holder.Markers, marker.Id) >= cost.Amount);

    private bool CanPayResourceCost(CostSpec? cost, out TrackerView? tracker)
    {
        // 旧内容可以把 marker 当作普通计数器编号。
        tracker = null;
        if (cost is not { Marker: null, Type: not (null or "action" or "surge") })
            return true;
        tracker = Board.Trackers.Find(item => item.Id == cost.Type && (item.Owner is null || item.Owner == Seat));
        return cost.Amount <= 0 || tracker is not null && tracker.Value >= cost.Amount;
    }

    private static int ActionCost(CostSpec? cost) => cost is null
        ? 0 : checked((cost.Actions ?? 0) + (cost.Type == "action" ? cost.Amount : 0));

    private bool CanPayActionCost(int actions)
    {
        if (actions <= 0)
            return true;
        if (Board.Activation is not { } active || active.Seat != Seat || ActionEngine.UnrestrictedActions(Board, active) < actions)
            return false;
        if (Definition.Cost?.CountsAsAttack == true &&
            (ActionEngine.CurrentFigure(Board) is not { } figure || figure.Id != Source.FigureId
             || ActionEngine.ActionReason(rules.Room, Board, active, figure, "attack") is not null
             || FigureConditionHooks.AttackBlocked(rules.Room.Package, figure) is not null))
            return false;
        if (active.FigureId is not { } actor || Board.Effects.ActivationLimits.GetValueOrDefault(actor)?.AllowedEffects is not { } allowed)
            return true;
        return allowed.Contains(Definition.Id) && (Source.FigureId is null || Source.FigureId == actor);
    }

    private FigureView? StrainPayer(int amount)
    {
        // 费用由效果所属英雄支付。强制承受的疲劳走 strain 操作，可溢出为伤害（规则参考第 23 页）。
        var figure = Board.Figures.Find(item => item.Id == Source.FigureId && item.Owner == Seat && EffectRuntime.InPlay(item));
        return figure is not null && FigureDamage.Endurance(rules.Room, Board, figure) is { } endurance
            && amount <= endurance - figure.Strain ? figure : null;
    }
}
