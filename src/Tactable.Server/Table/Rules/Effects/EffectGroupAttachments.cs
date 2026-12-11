using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private void AttachToGroup()
    {
        var groupId = Reference("deploy.groupId");
        if (FindCard(null) is not { } entry || entry.Card.AttachedToGroupId is not null
            || entry.Zone.Owner != Seat || entry.Zone.Kind is not ("play" or "hand")
            || Board.Groups.Find(item => item.Id == groupId && item.Owner == Seat) is not { } group
            || !Board.Figures.Any(item => item.GroupId == group.Id && EffectRuntime.InPlay(item)))
            return;

        var tags = Read<string[]>("tags");
        if (tags is not null && !tags.All(UnitTags(group.UnitDefId).Contains))
            return;
        var id = entry.Card.SecretOwner == Seat ? entry.Card.OwnedCardId : null;
        var agenda = id is not null && rules.Story is { } story
            ? story.ActiveCampaign().OwnedCards.FirstOrDefault(item => item.Id == id && item.Visibility == "owner")
            : null;
        if (id is not null && agenda is null)
            return;

        var label = GroupDisplay.Group(Board, group);
        if (Pick("attach", [new(group.Id, $"附到 {label}")], $"是否将「{Source.Label}」附到 {label}？", optional: true) is null)
            return;

        var attached = entry.Card with { AttachedToGroupId = group.Id, FaceUp = true, SecretOwner = null };
        var play = Board.Zones.Single(zone => zone.Id == $"{Seat}-play");
        if (entry.Zone == play)
            play.Cards[entry.Index] = attached;
        else
        {
            Remember(entry.Zone, entry.Index, entry.Card);
            entry.Zone.Cards.RemoveAt(entry.Index);
            play.Cards.Add(attached);
        }
        if (agenda is not null)
            RevealAgenda(agenda);

        var audience = StoryVisibility.CanSeeGroup(Board, group.Id, null) ? null : Seat;
        rules.Log("group.attached", $"「{Source.Label}」附到 {label}。", audience);
        EffectRuntime.Enqueue(rules, RuleTiming.GroupAttached, $"attach:{state.Trigger.Key}:{entry.Card.Id}",
            state.Window with { CardId = entry.Card.Id });
    }
}
