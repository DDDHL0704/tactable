using System.Text.Json;
using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    internal static IEnumerable<GroupView> EnemyCommandGroups(BoardState board, string seat) =>
        board.Groups.Where(group => group.Owner == EffectRuntime.Opponent(seat)
            && Stories.StoryVisibility.CanSeeGroup(board, group.Id, seat) && !GroupAttachments.OffMap(board, group.Id));

    private void AttachCommandToEnemyGroup()
    {
        if (Source.CardId != state.Window.CardId || FindCard(null) is not { } entry
            || entry.Zone.Kind != "play" || entry.Card.AttachedToGroupId is not null)
            return;
        var options = EnemyCommandGroups(Board, Seat)
            .Select(group => new ChoiceOptionView(group.Id, GroupDisplay.Group(Board, group))).ToArray();
        if (Pick("enemyGroup", options, $"将「{Source.Label}」附到哪个敌方部署组？") is not { } groupId)
            return;
        entry.Zone.Cards[entry.Index] = entry.Card with { AttachedToGroupId = groupId, CommandAttachment = true };
        rules.MoveCard(entry.Zone, entry.Zone, entry.Card, entry.Zone.Cards[entry.Index], action: "attach");
        state.Changed = true;
    }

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
        if (Pick("groupAttachment", options, $"为{GroupDisplay.Group(Board, group)}{verb}哪张附属牌？",
                optional: true) is not { } selected)
            return;

        if (current is not null)
        {
            GroupAttachments.ReturnSupply(Board, group.Id, rules);
            EffectRuntime.ExpireAttachmentStats(rules.Room, Board, current.Id);
        }
        var card = new CardView(RoomState.NewId(), selected, true, false) { SupplyAttachment = true };
        play.Cards.Add(card);
        var window = state.Window with { Seat = group.Owner, FigureId = figure.Id };
        GroupAttachments.Attach(rules, group, (play, play.Cards.Count - 1, card), null, window);
        state.Changed = true;
    }

    internal bool HasRequiredAttachmentCandidate() =>
        state.Steps.FirstOrDefault()?.Operation.Type != "attachToGroup" || DeployedAttachmentGroups().Any();

    private IEnumerable<GroupView> DeployedAttachmentGroups() => Board.Groups.Where(group => group.Owner == Seat
        && !GroupAttachments.OffMap(Board, group.Id) && MatchesAttachmentUnit(group));

    private bool MatchesAttachmentUnit(GroupView group)
    {
        if (Arg("remainingFigures") is { ValueKind: JsonValueKind.Number } count
            && Board.Figures.Count(item => item.GroupId == group.Id && EffectRuntime.InPlay(item)) != count.GetInt32())
            return false;

        if (ArgText("faction") is { } faction
            && !rules.Room.Package.Units.Any(unit => unit.Id == group.UnitDefId && unit.Faction == faction))
            return false;

        if (ArgText("attackType") is { } attackType
            && !rules.Room.Package.Units.Any(unit => unit.Id == group.UnitDefId && unit.Attack.Type == attackType))
            return false;

        if (Read<UnitSize>("baseSize") is { } size && Board.Figures.Any(figure =>
                figure.GroupId == group.Id && (figure.W != size.W || figure.H != size.H)))
            return false;

        var requiredTags = Read<string[]>("tags");
        var tagsAny = Read<string[]>("tagsAny");
        if (requiredTags is null && tagsAny is null)
            return true;

        var tags = GroupTags(group);
        return (requiredTags is null || requiredTags.All(tags.Contains))
            && (tagsAny is null || tagsAny.Any(tags.Contains));
    }

    private void AttachAgendaToDeployedGroup((ZoneState Zone, int Index, CardView Card) entry, string? result)
    {
        var agenda = GroupAttachments.SecretAgenda(rules, entry.Card, Seat);
        if (entry.Card.SecretOwner is not null && agenda is null)
            return;

        var groups = DeployedAttachmentGroups().Where(group => state.Trigger.Timing != RuleTiming.FigureDefeated
            || group.Id == Reference("defeat.groupId")).ToArray();
        if (groups.Length == 0)
            return;
        var options = groups.Select(group => new ChoiceOptionView(group.Id, GroupDisplay.Group(Board, group))).ToArray();
        var selected = Pick("attach", options, $"将「{Source.Label}」附到哪个部署组？", optional: true);
        if (selected is null)
            return;

        var group = groups.Single(item => item.Id == selected);
        // 使用仍在场的组员，不能沿用刚被击败的棋子或其他组的激活棋子。
        var member = Board.Figures.First(item => item.GroupId == group.Id && EffectRuntime.InPlay(item));
        GroupAttachments.Attach(rules, group, entry, agenda, state.Window with { Seat = Seat, FigureId = member.Id, EffectId = null });
        state.LoggedAttachment = true;
        if (result is not null)
            state.Values[result] = JsonSerializer.SerializeToElement(true);
        state.Changed = true;
    }

    private void AttachToGroup()
    {
        var result = ArgText("storeAs");
        if (result is not null)
            state.Values[result] = JsonSerializer.SerializeToElement(false);

        if (FindCard(null) is not { } entry || entry.Card.AttachedToGroupId is not null
            || entry.Zone.Kind is not ("play" or "hand")
            || Definition.Source.GroupAttachmentSeat != "source" && entry.Zone.Owner != Seat
            || rules.PendingGroupAttachments.Any(item => item.CardId == entry.Card.Id))
            return;

        if (state.Trigger.Timing is RuleTiming.EffectActivate or RuleTiming.FigureDefeated)
        {
            AttachAgendaToDeployedGroup(entry, result);
            return;
        }

        var groupId = Reference("deploy.groupId");
        var beforePlacement = state.Trigger.Timing == RuleTiming.DeployCost;
        if (Board.Groups.Find(item => item.Id == groupId
                && (Definition.Source.GroupAttachmentSeat == "source" || item.Owner == Seat)) is not { } group
            || (beforePlacement ? Reference("deploy.costKind") != "deploy" : GroupAttachments.OffMap(Board, group.Id))
            || !MatchesAttachmentUnit(group))
            return;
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
            agenda = CampaignCards.FindAgenda(rules, campaign, ownedId);
        }
        if ((influenceCost > 0 || entry.Card.SecretOwner == Seat && entry.Card.OwnedCardId is not null) && agenda is null)
            return;

        var label = GroupDisplay.Group(Board, group);
        var option = influenceCost > 0 ? $"支付 {influenceCost} 点影响力并附到 {label}" : $"附到 {label}";
        if (Pick("attach", [new(group.Id, option)], $"要不要把「{Source.Label}」附到{label}？", optional: true) is null)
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

        if (influenceCost > 0)
        {
            var before = AvailableInfluence(rules.Story!.ActiveCampaign());
            rules.Note(LogChange.Balance("p1", "influence", before, before - influenceCost, Source.Label,
                audience: EffectRuntime.EventAudience(state.Window)));
        }
        GroupAttachments.Attach(rules, group, entry, agenda, state.Window, influenceCost);
        state.LoggedAttachment = true;
        state.Changed = true;
        if (influenceCost > 0)
            rules.Log("effect.cost", $"附属「{Source.Label}」，支付 {influenceCost} 点影响力。",
                EffectRuntime.EventAudience(state.Window));
    }
}
