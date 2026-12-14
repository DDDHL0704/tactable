using System.Text.Json;
using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private void ChooseGroupAttachment()
    {
        var figure = Board.Figures.Find(item => item.Id == Source.FigureId);
        if (figure is null || !EffectRuntime.InPlay(figure)
            || Board.Groups.Find(item => item.Id == figure.GroupId) is not { } group)
            return;

        var deploying = state.Trigger.Timing == RuleTiming.DeployAfter;
        if (deploying && Reference("deploy.groupId") != group.Id)
            return;
        var face = Definition.Source.Face;
        // 供应附牌属于整组。同一时点只由第一枚匹配来源面的在场棋子提出选择。
        if (Board.Figures.Find(item => item.GroupId == group.Id && EffectRuntime.InPlay(item)
            && (face is null || item.IsWounded == (face == "wounded")))?.Id != figure.Id)
            return;

        var play = Board.Zones.Single(zone => zone.Id == $"{group.Owner}-play");
        var current = play.Cards.Find(card => card.SupplyAttachment && card.AttachedToGroupId == group.Id);
        if (deploying == (current is not null))
            return;

        // 战役共用一份供应。遭遇战双方各有一份。
        var occupied = Board.Zones.Where(zone => zone.Kind == "play" && (rules.Room.Mode != "skirmish" || zone == play))
            .SelectMany(zone => zone.Cards).Where(card => card.SupplyAttachment).Select(card => card.DefId).ToHashSet();
        var options = Read<string[]>("cardDefIds")!.Where(id => !occupied.Contains(id))
            .Select(id => rules.Room.Package.Cards.First(card => card.Id == id))
            .Select(card => new ChoiceOptionView(card.Id, ContentName.Display(card.Name, card.NameZh))).ToArray();
        var verb = deploying ? "选择" : "更换";
        if (Pick("groupAttachment", options, $"为 {GroupDisplay.Group(Board, group)} {verb}附属牌。",
                optional: true) is not { } selected)
            return;

        if (current is not null)
        {
            GroupAttachments.ReturnSupply(Board, group.Id);
            EffectRuntime.ExpireAttachmentStats(rules.Room, Board, current.Id);
        }
        var card = new CardView(RoomState.NewId(), selected, true, false) { SupplyAttachment = true };
        play.Cards.Add(card);
        var window = state.Window with { Seat = group.Owner, FigureId = figure.Id };
        GroupAttachments.Attach(rules, group, (play, play.Cards.Count - 1, card), null, window);
        state.Changed = true;
    }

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

        if (Read<UnitSize>("baseSize") is { } size && Board.Figures.Any(figure =>
                figure.GroupId == group.Id && (figure.W != size.W || figure.H != size.H)))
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
