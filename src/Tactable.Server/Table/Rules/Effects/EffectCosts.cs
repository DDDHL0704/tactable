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
        if (!CanPayAdditionalResourceCost(cost, out var additionalResource))
            return false;
        if (resource is not null && additionalResource is not null
            && resource.Id == additionalResource.Id && resource.Owner == additionalResource.Owner
            && (long)resource.Value < cost.Amount + cost.Resource!.Amount)
            return false;
        var payer = FigurePayer(cost);
        if ((cost.Strain is not null || cost.Damage is not null) && payer is null)
            return false;
        var strainAsDamage = payer is not null && cost.Strain is not null
            && FigureDamage.Endurance(rules.Room, Board, payer) is null;
        var damage = cost.Damage ?? (strainAsDamage ? cost.Strain : null);
        var resourceIndex = resource is null ? -1 : Board.Trackers.IndexOf(resource);
        var additionalResourceIndex = additionalResource is null ? -1
            : Board.Trackers.FindIndex(item => item.Id == additionalResource.Id && item.Owner == additionalResource.Owner);

        if (cost.Optional == true || onDeclaration)
        {
            var label = damage is { } damageAmount ? $"承受 {damageAmount} 点伤害并使用"
                : cost.Strain is { } amount ? $"支付 {amount} 点疲劳并使用" : "支付并使用";
            if (!ConfirmUse(label, "pay"))
                return false;
        }
        else if (Definition.Mode == "replacement" && (actions > 0 || cost.Amount > 0 || payer is not null)
            && Pick("pay", [new("pay", "支付并替代")], "是否支付效果费用？", optional: true) is null)
            return false;

        if (payer is not null && cost.Strain is { } paidStrain && !strainAsDamage)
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
            var updated = ModePreset.SetTracker(rules.Room, Board, resourceIndex, resource.Value - cost.Amount);
            rules.Log("effect.cost", $"使用{EffectLabel}，支付 {cost.Amount} 点{resource.Name}，{resource.Value} → {updated.Value}。",
                Stories.StoryVisibility.Intersect(Audience, resource.Owner));
        }
        if (additionalResource is not null && cost.Resource is { } additionalCost)
        {
            var updated = ModePreset.SetTracker(rules.Room, Board, additionalResourceIndex,
                (long)additionalResource.Value - additionalCost.Amount);
            rules.Log("effect.cost", $"使用{EffectLabel}，支付 {additionalCost.Amount} 点{additionalResource.Name}，{additionalResource.Value} → {updated.Value}。",
                Stories.StoryVisibility.Intersect(Audience, additionalResource.Owner));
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
        if (payer is not null && damage is { } paidDamage)
        {
            FigureDamage.ApplyDamage(rules, payer.Id, paidDamage, Audience);
            LogFigureResult(payer, $"承受 {paidDamage} 点伤害作为费用。", "effect.cost");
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
        && CanPayAdditionalResourceCost(Definition.Cost, out _)
        && (Definition.Cost is not { Strain: not null } and not { Damage: not null } || FigurePayer(Definition.Cost) is not null)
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

    private bool CanPayAdditionalResourceCost(CostSpec? cost, out TrackerView? tracker)
    {
        tracker = null;
        if (cost?.Resource is not { } additional)
            return true;
        var owner = additional.Target switch
        {
            "p1" or "p2" => additional.Target,
            "owner" or null => Seat,
            _ => null
        };
        tracker = owner is null ? null : Board.Trackers.Find(item => item.Id == additional.Id
            && (item.Owner is null || item.Owner == owner));
        return additional.Amount > 0 && tracker is not null && tracker.Value >= additional.Amount;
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

    private FigureView? FigurePayer(CostSpec cost)
    {
        if ((cost.Strain ?? cost.Damage) is not { } amount)
            return null;
        var figure = Board.Figures.Find(item => item.Id == Source.FigureId && item.Owner == Seat
            && EffectRuntime.InPlay(item) && !item.IsIncapacitated);
        if (figure is null)
            return null;
        if (cost.Strain is not null)
        {
            if (FigureDamage.Endurance(rules.Room, Board, figure) is { } endurance)
                return amount <= endurance - figure.Strain ? figure : null;
            // 场上牌授予的费用由实际发动的战役棋子承受。非英雄的疲劳按等量伤害结算。
            if (Definition.Source.GrantTo is null || rules.Room.Mode != "campaign")
                return null;
        }
        return FigureDamage.SufferedDamage(Board, figure, rules.Room.Package, amount) == amount ? figure : null;
    }
}
