using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Stories;
using Tactable.Server.Campaigns;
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
        if (cost is null || cost == CostSpec.ConfirmOnly)
        {
            // 确认随批次保存，多步效果中间再次待选时沿用这次确认。
            state.CostPaid = (cost is null && !onDeclaration) || ConfirmUse("使用");
            return state.CostPaid;
        }
        // 涨落与每次选购次数由攻击流水线核算。只接收已购买的电效果。
        if (cost.Type == "surge" && state.Window.PurchasedEffectId != Source.Id)
            return false;
        var requiresExhaustion = cost.Exhaust || cost.ExhaustForTask;
        var exhaust = requiresExhaustion ? ExhaustCostCard(cost.ExhaustForTask) : null;
        if (requiresExhaustion && exhaust is null)
            return false;
        var actions = ActionCost(cost);
        var active = Board.Activation;
        if (!CanPayActionCost(actions) || !CanPayMovementPoints(cost))
            return false;
        var crateHero = cost.ClaimedCrate ? CratePayer() : null;
        if (cost.ClaimedCrate && crateHero is null)
            return false;
        var markerHolder = cost.Marker is { } marker ? MarkerPayer(marker) : null;
        if (cost.Marker is { } markerCost && (markerHolder is null ||
            InstanceMarkers.Count(markerHolder.Markers, markerCost.Id) < cost.Amount))
            return false;
        if (!TryGetResourcePayments(cost, out var resourcePayments) || !CanPayInfluence(cost, out var agenda))
            return false;
        var payer = FigurePayer(cost);
        if ((cost.Strain is not null || cost.Damage is not null) && payer is null)
            return false;
        var endurance = payer is not null && cost.Strain is not null
            ? FigureDamage.Endurance(rules.Room, Board, payer) : null;
        var strainAsDamage = payer is not null && cost.Strain is not null && endurance is null;
        var damage = cost.Damage ?? (strainAsDamage ? cost.Strain : null);
        if (cost.Optional == true || onDeclaration)
        {
            var label = damage is { } damageAmount ? $"受{damageAmount}伤害并使用"
                : cost.Strain is { } amount ? $"花{amount}疲劳并使用"
                : agenda is not null ? $"花{cost.Amount}影响力并使用" : "支付并使用";
            if (exhaust is not null)
            {
                var cardAction = cost.ExhaustForTask ? "耗尽此牌" : "横置此牌";
                label = damage is null && cost.Strain is null && actions == 0
                    && markerHolder is null && resourcePayments.Count == 0
                    ? $"{cardAction}并使用" : $"{cardAction}，{label}";
            }
            if (damage is null && cost.Strain is { } strain && endurance is { } max && payer is not null
                && exhaust is null && actions == 0 && markerHolder is null && resourcePayments.Count == 0 && cost.Type != "surge")
            {
                var name = GroupDisplay.InSentence(rules.Room, Board, payer);
                label = CampaignSupply.Bonuses(rules.Room, Board, payer).Any(bonus => bonus.StoreStrainUntil is not null)
                    ? $"{name}支付 {strain} 点疲劳"
                    : $"{name}支付 {strain} 点疲劳（{payer.Strain} → {payer.Strain + strain}/{max}）";
            }
            if (markerHolder is not null && cost.Marker is { } payment)
            {
                var name = InstanceMarkers.Label(markerHolder.Markers, payment.Id);
                if (!name.EndsWith("标记", StringComparison.Ordinal))
                    name += "标记";
                var paymentLabel = $"花 {cost.Amount} 枚{name}";
                label = label == "支付并使用" ? $"{paymentLabel}并使用" : $"{paymentLabel}，{label}";
            }
            if (cost.ClaimedCrate)
                label = $"弃自己一个物资箱，{label}";
            if (!ConfirmUse(label, "pay"))
                return false;
        }
        else if (Definition.Mode == "replacement" && (actions > 0 || cost.Amount > 0 || payer is not null)
            && Pick("pay", [new("pay", "支付并替代")], "要不要付费发动？", optional: true) is null)
            return false;

        if (cost.ActionOptions is { } labels)
        {
            // 只在取消窗口结束后选择，限类行动不能拿来支付特殊行动。
            var options = labels.Take(ActionEngine.UnrestrictedActions(Board, active!))
                .Select((label, i) => new ChoiceOptionView((i + 1).ToString(), $"花{i + 1}行动，{label}")).ToArray();
            if (Pick("actionCost", options, "花几个行动发动？") is not { } selected)
                return false;
            actions = int.Parse(selected);
            state.Values["cost.actions"] = JsonSerializer.SerializeToElement(actions);
        }

        var movementCost = cost.MovementPoints;
        if (cost.ChooseMovementPoints)
        {
            // 待选恢复前不扣任何费用。后续步骤沿用实际支付值，不能再读剩余点数。
            var options = Enumerable.Range(1, Board.ActionState.MovementPoints)
                .Select(n => new ChoiceOptionView(n.ToString(), $"花 {n} 个移动点")).ToArray();
            if (Pick("movementCost", options, "花多少移动点？") is not { } selected)
                return false;
            movementCost = int.Parse(selected);
            state.Values["cost.movementPoints"] = JsonSerializer.SerializeToElement(movementCost.Value);
        }

        if (crateHero is not null)
        {
            Board.SupplyCratesByHero[crateHero]--;
            Board.ClaimedSupplyCrates--;
            rules.Log("effect.cost", $"使用{EffectLabel}，弃掉 1 个物资箱。", Audience);
        }
        if (movementCost is { } points)
        {
            var remaining = Board.ActionState.MovementPoints - points;
            Board.ActionState = Board.ActionState with { MovementPoints = remaining };
            rules.Log("effect.cost", $"使用{EffectLabel}，花费 {points} 个移动点，剩余 {remaining} 个。", Audience);
        }
        if (exhaust is { } entry)
        {
            if (cost.ExhaustForTask)
                CampaignCards.ExhaustForTask(rules, entry.Card);
            else
                entry.Zone.Cards[entry.Index] = CardLifecycle.Exhaust(CampaignCards.Lifecycle(Board, entry.Zone, entry.Card)).Card;
            var action = cost.ExhaustForTask ? "耗尽" : "横置";
            rules.Log("effect.cost", $"使用{EffectLabel}，{action}来源牌。", Audience,
                summary: BattleReport.Readiness(EffectLabel, true, cost.ExhaustForTask));
        }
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
        foreach (var (index, amount) in resourcePayments)
        {
            var tracker = Board.Trackers[index];
            var updated = ModePreset.SetTracker(rules.Room, Board, index, tracker.Value - amount, rules, BalanceLabel, BalanceAudience, BalanceSourceAudience);
            rules.Log("effect.cost", $"使用{EffectLabel}，支付 {amount} 点{tracker.Name}，{SkirmishTrackers.Label(rules.Room, tracker)} {tracker.Value} → {updated.Value}。",
                Stories.StoryVisibility.Intersect(Audience, Stories.StoryVisibility.PaymentAudience(rules.Room, tracker)),
                summary: BattleReport.Resource(SkirmishTrackers.Label(rules.Room, tracker), tracker.Value, updated.Value));
        }
        if (agenda is not null)
        {
            // 余额在战役存档里，随本批保存一起扣，撤销时退还。
            var before = AvailableInfluence(rules.Story!.ActiveCampaign());
            Board.AgendaEffects.Add(new(agenda, "payInfluence", cost.Amount));
            rules.Note(LogChange.Balance("p1", "influence", before, before - cost.Amount, BalanceLabel,
                audience: BalanceAudience, sourceAudience: BalanceSourceAudience));
            rules.Log("effect.cost", $"使用{EffectLabel}，支付 {cost.Amount} 点影响力。", Audience);
        }
        if (actions > 0)
        {
            state.ActionPayerId = active!.FigureId;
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
            FigureDamage.ApplyDamage(rules, payer.Id, paidDamage, Audience, cause: DamageOrigin);
            var detail = strainAsDamage && cost.Damage is null
                ? $"{FigureDamage.NoEnduranceText(paidDamage)}。"
                : $"承受 {paidDamage} 点伤害作为费用。";
            LogFigureResult(payer, detail, "effect.cost");
        }
        state.Selections.Clear();
        state.SkipOption = null;
        state.CostPaid = true;
        state.Changed = true;
        return true;
    }

    private bool ConfirmUse(string label, string optionId = "use")
    {
        var prompt = Definition.Hint?.TextZh ?? Definition.Hint?.Text ?? $"要不要使用{PromptEffectLabel}？";
        if (state.Trigger.Timing == RuleTiming.FigureEnterSpace
            && EffectRuntime.Text(state.Window.Values!.GetValueOrDefault("movement.figure")) is { } id
            && Board.Figures.Find(f => f.Id == id) is { } mover
            && Board.Figures.Find(f => f.Id == Source.FigureId) is { } owner && owner.Id != mover.Id
            && StoryVisibility.CanSeeFigure(Board, mover.Id, Seat)
            && StoryVisibility.CanSeeFigure(Board, owner.Id, Seat)
            && Geometry(owner).Distance(MeasureTarget.ForFigure(owner.Id), MeasureTarget.ForFigure(id)) is { } distance)
        {
            prompt = $"{GroupDisplay.InSentence(rules.Room, Board, mover, Seat)}刚走了1格，距{GroupDisplay.InSentence(rules.Room, Board, owner, Seat)}有{distance}格。{prompt}";
            // 费用在确认项上。只承诺直接给本人的固定移动点。
            if (!prompt.Contains("移动点", StringComparison.Ordinal)
                && Definition.Operations is [{ Type: "extraMovement", Arguments: { } args }]
                && EffectRuntime.Text(EffectRuntime.Field(args.GetValueOrDefault("target"), "kind")) == "self"
                && args.GetValueOrDefault("points") is { ValueKind: JsonValueKind.Number } points)
                prompt += $"使用后得{points.GetInt32()}移动点";
        }
        return Pick(optionId, [new(optionId, label)], prompt, optional: true) is not null;
    }

    internal bool CanPayPreviewCosts() =>
        CanPayActionCost(ActionCost(Definition.Cost)) && CanPayMovementPoints(Definition.Cost)
        && (Definition.Cost is not ({ Exhaust: true } or { ExhaustForTask: true })
            || ExhaustCostCard(Definition.Cost.ExhaustForTask) is not null)
        && (Definition.Cost?.ClaimedCrate != true || CratePayer() is not null)
        && TryGetResourcePayments(Definition.Cost, out _) && CanPayInfluence(Definition.Cost, out _)
        && (Definition.Cost is not { Strain: not null } and not { Damage: not null } || FigurePayer(Definition.Cost) is not null)
        && (Definition.Cost is not { Marker: { } marker } cost ||
            MarkerPayer(marker) is { } holder && InstanceMarkers.Count(holder.Markers, marker.Id) >= cost.Amount);

    private string? CratePayer() =>
        FindCard(null) is { Zone.Kind: "play", Card: { Supply: true, HeroId: { } hero } }
        && Board.SupplyCratesByHero.GetValueOrDefault(hero) > 0 ? hero : null;

    private (ZoneState Zone, int Index, CardView Card)? ExhaustCostCard(bool forTask) =>
        FindCard(null) is { Zone.Kind: "play", Card: { FaceUp: true, SecretOwner: null } } entry
        && CardLifecycle.UnavailableReason(CampaignCards.Lifecycle(Board, entry.Zone, entry.Card),
            allowExhausted: forTask) is null
            ? entry : null;

    // 公开的持续议程可在任务中花费影响力。没有这项费用时直接通过，agenda 为空。
    private bool CanPayInfluence(CostSpec? cost, out OwnedCard? agenda)
    {
        agenda = null;
        if (cost is not { Type: "influence", Amount: > 0 })
            return true;
        if (rules.Story?.TryActiveCampaign() is not { Preparation: not null } campaign
            || FindCard(null) is not { Card: { SecretOwner: null, OwnedCardId: { } id } }
            || CampaignCards.FindAgenda(rules, campaign, id) is not { Seat: "p1" } owned
            || AvailableInfluence(campaign) < cost.Amount)
            return false;
        agenda = owned;
        return true;
    }

    private bool TryGetResourcePayments(CostSpec? cost, out Dictionary<int, long> payments)
    {
        payments = [];
        // 旧内容可以把 marker 当作普通计数器编号。
        if (cost is { Marker: null, Type: not (null or "action" or "surge" or "influence"), Amount: > 0 })
        {
            var index = SkirmishTrackers.Index(Board, cost.Type, Seat);
            if (index < 0)
                return false;
            payments.Add(index, cost.Amount);
        }
        if (cost?.Resource is { } additional)
        {
            var owner = additional.Target switch
            {
                "p1" or "p2" => additional.Target,
                "owner" or null => Seat,
                _ => null
            };
            var controllingAttacker = state.Window.Values is { } values
                && values.GetValueOrDefault("attack.controlled").ValueKind == JsonValueKind.True
                && Source.FigureId is { } figureId && figureId == EffectRuntime.Text(values.GetValueOrDefault("attack.attacker"));
            if (controllingAttacker && owner != Seat)
                return false;
            var index = owner is null ? -1 : SkirmishTrackers.Index(Board, additional.Id, owner);
            if (additional.Amount <= 0 || index < 0)
                return false;
            // 两笔费用可能解析到同一项共享计数器，按实际落到的条目合计。
            payments[index] = payments.GetValueOrDefault(index) + additional.Amount;
        }
        return payments.All(payment => Board.Trackers[payment.Key].Value >= payment.Value);
    }

    internal static int ActionCost(CostSpec? cost) => cost is null
        ? 0 : checked((cost.Actions ?? 0) + (cost.Type == "action" ? cost.Amount : 0));

    // 移动点只属于当前激活棋子，不能用同组其他棋子或尚未激活的暂存点代付。
    private bool CanPayMovementPoints(CostSpec? cost) =>
        cost is null || !cost.ChooseMovementPoints && cost.MovementPoints is null
        || Board.ActionState.MovementPoints >= (cost.MovementPoints ?? 1) && ActionEngine.CurrentFigure(Board) is { } actor
            && actor.Id == Source.FigureId && actor.Owner == Seat && !actor.IsIncapacitated
            && !ActionEngine.StoppedByPush(Board, actor);

    private bool CanPayActionCost(int actions)
    {
        if (actions <= 0)
            return true;
        if (Board.Activation is not { } active || active.Seat != Seat || ActionEngine.UnrestrictedActions(Board, active) < actions)
            return false;
        if ((Definition.SpecialAction || Definition.Source.Kind is "unit" or "card" or "condition")
            && FigureConditionHooks.PreventsSpecialActions(rules.Room.Package, ActionEngine.CurrentFigure(Board)))
            return false;
        if (Definition.Cost?.CountsAsAttack == true &&
            (ActionEngine.CurrentFigure(Board) is not { } figure || figure.Id != Source.FigureId
             || ActionEngine.ActionReason(rules.Room, Board, active, figure, "attack") is not null
             || FigureConditionHooks.AttackBlocked(rules.Room.Package, rules.Board, figure) is not null))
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
            && state.Window.Participates(item) && !item.IsIncapacitated);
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
