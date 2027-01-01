using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Table.Rules;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private void ChooseCampaignCreditPayment()
    {
        if (rules.Story?.TryActiveCampaign() is not { Preparation: not null } campaign
            || !StoryVisibility.Allows(Audience, "p2"))
            return;

        var amount = Number("amount", minimum: 1);
        var balance = PreparationRules.Balance(campaign.Sides, "p2", "credits", null);
        var pending = Board.CampaignCreditPayments.Skip(rules.Room.Board.CampaignCreditPayments.Count);
        var current = balance - pending.Sum(payment => (double)payment);
        var canPay = current >= amount;
        ChoiceOptionView[] options = canPay ? [new("pay", $"支付 {amount} 信用点")] : [];
        var picked = Pick("campaign-credit-payment", options, ArgText("prompt")!, optional: true, choosingSeat: "p2");
        if (rules.IsPaused)
            return;
        if (picked == "pay")
        {
            Board.CampaignCreditPayments.Add(amount);
            rules.Note(LogChange.Balance("p2", "credits", current, current - amount, BalanceLabel,
                audience: BalanceAudience, sourceAudience: BalanceSourceAudience));
            rules.Log("campaign.credits.pay", $"英雄方支付 {amount} 信用点。");
            state.Changed = true;
        }
        Insert(Read<EffectOp[]>(picked == "pay" ? "onPaid" : "onDeclined") ?? []);
    }

    private void GrantCampaignResource()
    {
        if (Board.Story is not { } story || rules.Story?.TryActiveCampaign() is not { Preparation: not null } campaign)
            return;
        var amount = Number("amount");
        if (amount == 0)
            return;

        var resource = ArgText("resource")!;
        if (state.Trigger.Timing == RuleTiming.FigureDefeated)
        {
            if (FindCard(null) is not { Card: { OwnedCardId: { } id } }
                || campaign.OwnedCards.FirstOrDefault(item => item.Id == id && item.Seat == "p1") is not { } owned)
                return;

            // 与耗尽牌的桌面批次一起入账，随后同批的影响力费用也能使用这笔收入。
            var before = AvailableInfluence(campaign);
            Board.AgendaEffects.Add(new(owned, "grantInfluence", -amount));
            rules.Note(LogChange.Balance("p1", "influence", before, before + amount, Source.Label,
                audience: BalanceAudience, sourceAudience: BalanceSourceAudience));
            rules.Log("campaign.influence.grant", $"「{Source.Label}」增加 {amount} 点影响力。", Audience);
            state.Changed = true;
            return;
        }
        var recipient = resource == "credits" ? "p2" : "p1";
        var reward = new Reward(recipient, "value", PreparationRules.ResourceName(resource), null, amount,
            null, null, null, null, null, null, null, null) { Resource = resource };
        // 预览从任务结束后的桌面生成，确认结算时才把奖励写入存档。
        story.EffectRewards.Add(reward);
        state.Changed = true;
    }

    private void ConsumeCampaignReward()
    {
        if (FindCard(null) is not { Card: { OwnedCardId: { } id } }
            || rules.Story?.TryActiveCampaign() is not { Preparation: not null } campaign
            || campaign.OwnedCards.FirstOrDefault(item => item.Id == id && item.Seat == Seat) is not { } owned
            || rules.Room.Package.Cards.FirstOrDefault(card => card.Id == owned.CardDefId)?.Deck != "奖励")
            return;

        CampaignCards.RemoveReward(rules, id);
        Board.AgendaEffects.Add(new(owned, "consumeReward"));
        rules.Log("campaign.reward.consume", $"消耗奖励牌「{Source.Label}」。");
        state.Changed = true;
    }

    private void RemoveCampaignReward()
    {
        if (state.Trigger.Timing != RuleTiming.CampaignSettle
            || rules.Story?.TryActiveCampaign() is not { Preparation: not null } campaign)
            return;

        var cardId = ArgText("cardDefId");
        var seat = ArgText("seat");
        var definition = rules.Room.Package.Cards.Single(card => card.Id == cardId);
        var label = ContentName.Display(definition.Name, definition.NameZh);
        foreach (var owned in campaign.OwnedCards.Where(card => card.Seat == seat && card.CardDefId == cardId))
        {
            if (!rules.SettlementRewardRemovals.Add(owned.Id))
                continue;
            CampaignCards.Remove(Board, owned.Id);
            rules.Log("campaign.reward.remove", $"任务结算移除 {rules.Room.Seats[owned.Seat].Label} 的奖励牌「{label}」。",
                owned.Visibility == "all" ? null : StoryVisibility.Only(owned.Seat),
                changes: [CampaignCardMoves.Move("owned", "removed", owned) with { Order = null }]);
            state.Changed = true;
        }
    }

    private bool PlaySecretAgenda()
    {
        if (state.CostPaid)
            return true;
        if (FindCard(null) is not { Card.OwnedCardId: { } id } entry
            || !CampaignCards.CanPlaySecretAgenda(Board, entry.Zone, entry.Card)
            || rules.Story?.ActiveCampaign() is not { Preparation: not null } campaign
            || CampaignCards.FindAgenda(rules, campaign, id) is not { Seat: "p1" } owned
            || owned.Visibility != "owner" && !Board.ReturnedAgendaIds.Contains(id))
            return false;

        var cost = Definition.Cost;
        var paysThreat = cost?.Type == ModePreset.Threat;
        var amount = cost?.Amount ?? 0;
        var threatIndex = paysThreat ? Board.Trackers.FindIndex(tracker =>
            tracker.Id == ModePreset.Threat && tracker.Owner == Seat) : -1;
        if (paysThreat && threatIndex < 0)
            return false;

        var current = paysThreat ? Board.Trackers[threatIndex].Value : AvailableInfluence(campaign);
        if (current < amount)
            return false;

        var resource = paysThreat ? "威胁" : "影响力";
        var use = amount == 0 ? "打出" : $"支付 {amount} 点{resource}并打出";
        var prompt = $"要不要打出议程「{Source.Label}」？";
        if (Definition.Mode != "activated"
            && Pick("playAgenda", [new("play", use)], prompt, optional: true) is null)
            return false;

        if (paysThreat)
            ModePreset.SetTracker(rules.Room, Board, threatIndex, Board.Trackers[threatIndex].Value - amount, rules, Source.Label, EffectRuntime.EventAudience(state.Window));
        else if (amount > 0)
            rules.Note(LogChange.Balance("p1", "influence", current, current - amount, Source.Label,
                audience: EffectRuntime.EventAudience(state.Window)));
        RevealAgenda(owned, paysThreat ? 0 : amount);
        state.CostPaid = true;
        state.Selections.Clear();
        state.SkipOption = null;
        state.Changed = true;
        var audience = EffectRuntime.EventAudience(state.Window);
        if (amount > 0)
            rules.Log("effect.cost", $"使用议程「{Source.Label}」，支付 {amount} 点{resource}，{current} → {current - amount}。", audience);
        return true;
    }

    private double AvailableInfluence(Campaign campaign)
    {
        // 开场期间先执行规则再保存。已写入战役的批次由存档余额直接反映。
        var current = campaign.Sides.P1.Values.SingleOrDefault(value => value.Resource == "influence")?.Value ?? 0;
        return current - Board.AgendaEffects.Skip(rules.SavedAgendaEffectCount).Sum(change => change.Influence);
    }

    private void RevealAgenda(OwnedCard owned, int influence = 0)
    {
        CampaignCards.Reveal(Board, owned, placeIfMissing: false);
        Board.AgendaEffects.Add(new(owned, "reveal", influence));
        var reveal = LogChange.Reveal(owned.CardDefId, null) with { FromZoneId = "owned" };
        state.AgendaRevealId = reveal.RevealId;
        rules.Log("agenda.reveal", $"公开议程「{Source.Label}」。", kind: "agenda.reveal", changes: [reveal]);
    }

    private void FinishAgenda()
    {
        if (Seat != "p1" || FindCard(null) is not { Card: { SecretOwner: null, OwnedCardId: { } id } }
            || rules.Story?.ActiveCampaign() is not { Preparation: not null } campaign
            || CampaignCards.FindAgenda(rules, campaign, id) is not { Seat: "p1" } owned)
            return;

        var action = ArgText("action");
        if (action == "choose")
            action = Pick("finishAgenda", [new("discard", "弃置"), new("shuffle", "洗回议程牌堆")],
                $"如何处理议程「{Source.Label}」？");
        if (action is null)
            return;

        var removed = CampaignCards.Remove(Board, id, out var source);
        if (state.AgendaRevealId is null && removed is not null)
        {
            var move = RuleBatchContext.CardChange(Board, source, null, removed, null, Audience, null);
            if (move is not null)
                rules.Note(action == "shuffle" ? move with { ToZoneId = "owned" } : move);
        }
        var change = new AgendaEffectChange(owned with { Visibility = "all" }, action);
        if (action == "shuffle")
            change = change with { ShuffleIndex = rules.IsPreview ? 0 : rules.Room.Next(Board, "agenda", CurrentAgendaPool(campaign).Count + 1) };
        Board.AgendaEffects.Add(change);
        rules.FinishReveal(state.AgendaRevealId, action, Audience);
        state.AgendaRevealId = null;
        var summary = BattleReport.Agenda(Source.Label, action == "shuffle");
        rules.Log("agenda.finish", action == "shuffle"
            ? $"将议程「{Source.Label}」洗回议程牌堆。"
            : $"弃置议程「{Source.Label}」。", Audience, summary: summary, resultOrder: ResultOrder(summary));
        state.Changed = true;
    }

    private void GrantAction(bool activationOnly = false)
    {
        if (Source.CardId is not { } cardId)
            return;

        var activation = Board.Activation;
        if (activationOnly && (activation is not { Id: not null, FigureId: not null }
                || activation.Seat != Seat || activation.FigureId != state.Window.FigureId))
            return;

        // 议程可在同一效果中离场，授予的行动仍保留到指定时限。
        var action = new GrantedAction(ArgText("effectId")!, cardId, Seat, Board.Round,
            activationOnly ? activation!.Id : null, activationOnly ? activation!.FigureId : null);
        if (Board.Effects.RoundActions.Contains(action))
            return;

        Board.Effects.RoundActions.Add(action);
        var operation = activationOnly ? "agenda.grantActivationAction" : "agenda.grantRoundAction";
        var duration = activationOnly ? "当前棋子的本次激活" : "本轮";
        rules.Log(operation, $"「{Source.Label}」为{duration}授予特殊行动。", Audience);
        state.Changed = true;
    }

    private void DrawCampaignAgenda()
    {
        if (Seat != "p1" || rules.Story?.TryActiveCampaign() is not { Story: { } flow, Preparation: not null } campaign
            || CurrentAgendaPool(campaign).FirstOrDefault() is not { } id)
            return;

        var owned = PreparationRules.NewCard(flow, id, Seat, null, "effect");
        var definition = flow.Package.Cards.Single(card => card.Id == id);
        if (definition.Preparation?.AgendaKind is "secret" or "ongoing")
            CampaignCards.PlaceDrawnAgenda(Board, owned, rules);
        Board.AgendaEffects.Add(new(owned, "draw"));
        var label = ContentName.Display(definition.Name, definition.NameZh);
        rules.Log("agenda.draw", $"获得议程「{label}」。", owned.Visibility == "owner" ? StoryVisibility.Only(Seat) : null);
        state.Changed = true;
    }

    private List<string> CurrentAgendaPool(Campaign campaign)
    {
        var pool = campaign.Preparation!.AgendaPool.ToList();
        // 一批效果可能连续取牌或洗回后再取。保存时按同一顺序更新存档。
        foreach (var change in Board.AgendaEffects.Skip(rules.SavedAgendaEffectCount))
            change.ApplyToPool(pool, rules.IsPreview);
        return pool;
    }
}
