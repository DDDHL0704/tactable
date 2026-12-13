using System.Text.Json;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private void AttachToGroup()
    {
        var result = ArgText("storeAs");
        if (result is not null)
            state.Values[result] = JsonSerializer.SerializeToElement(false);

        var groupId = Reference("deploy.groupId");
        var beforePlacement = state.Trigger.Timing == RuleTiming.DeployCost;
        if (FindCard(null) is not { } entry || entry.Card.AttachedToGroupId is not null
            || entry.Zone.Kind is not ("play" or "hand")
            || !string.Equals(Definition.Source.GroupAttachmentSeat, "source", StringComparison.Ordinal)
                && entry.Zone.Owner != Seat
            || Board.Groups.Find(item => item.Id == groupId
                && (Definition.Source.GroupAttachmentSeat == "source" || item.Owner == Seat)) is not { } group
            || rules.PendingGroupAttachments.Any(item => item.CardId == entry.Card.Id)
            || (beforePlacement
                ? Reference("deploy.costKind") != "deploy"
                : !Board.Figures.Any(item => item.GroupId == group.Id && EffectRuntime.InPlay(item))))
            return;

        if (ArgText("faction") is { } faction
            && !rules.Room.Package.Units.Any(unit => unit.Id == group.UnitDefId && unit.Faction == faction))
            return;

        var requiredTags = Read<string[]>("tags");
        var tagsAny = Read<string[]>("tagsAny");
        if (requiredTags is not null || tagsAny is not null)
        {
            var tags = UnitTags(group.UnitDefId);
            if (requiredTags is not null && !requiredTags.All(tags.Contains)
                || tagsAny is not null && !tagsAny.Any(tags.Contains))
                return;
        }
        var influence = Arg("influenceCost");
        var influenceCost = influence.ValueKind == JsonValueKind.Number ? influence.GetInt32() : 0;
        var agenda = GroupAttachments.SecretAgenda(rules, entry.Card, Seat);
        if (influenceCost > 0)
        {
            if (Seat != "p1" || group.Owner != Seat || entry.Zone.Kind != "hand"
                || entry.Card.OwnedCardId is not { } ownedId
                || rules.Story?.TryActiveCampaign() is not { Preparation: not null } campaign
                || AvailableInfluence(campaign) < influenceCost)
                return;
            // 撤销会退费并将牌放回手牌，但已公开的牌仍可再次确认附属。
            agenda = campaign.OwnedCards.FirstOrDefault(item => item.Id == ownedId && item.Seat == Seat);
        }
        if ((influenceCost > 0 || entry.Card.SecretOwner == Seat && entry.Card.OwnedCardId is not null) && agenda is null)
            return;

        var label = GroupDisplay.Group(Board, group);
        var option = influenceCost > 0 ? $"支付 {influenceCost} 点影响力并附到 {label}" : $"附到 {label}";
        if (Pick("attach", [new(group.Id, option)], $"是否将「{Source.Label}」附到 {label}？", optional: true) is null)
            return;

        if (result is not null)
            state.Values[result] = JsonSerializer.SerializeToElement(true);
        if (beforePlacement)
        {
            // 费用和落点仍可失败。等整组实际落位后再公开并移动来源牌。
            rules.PendingGroupAttachments.Add(new(group.Id, entry.Card.Id, entry.Zone.Owner));
            state.Changed = true;
            return;
        }

        GroupAttachments.Attach(rules, group, entry, agenda, state.Window, influenceCost);
        state.Changed = true;
        if (influenceCost > 0)
            rules.Log("effect.cost", $"附属「{Source.Label}」，支付 {influenceCost} 点影响力。",
                EffectRuntime.EventAudience(state.Window));
    }
}
