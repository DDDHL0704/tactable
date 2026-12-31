using System.Text.Json;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal static class GroupAttachments
{
    internal const string ReturnContinuation = "group.returnAttachments";

    internal static bool HasAttachment(BoardState board, string groupId) =>
        board.Zones.Any(zone => !zone.Disabled && zone.Kind == "play" && zone.Visibility == "all"
            && zone.Cards.Any(card => !card.Disabled && card.FaceUp && card.SecretOwner is null
                && card.AttachedToGroupId == groupId));

    internal static void Deployed(RuleBatchContext rules, GroupView group, string[]? costCards = null,
        bool optionalDeployment = false)
    {
        var figures = rules.Board.Figures.Where(item => item.GroupId == group.Id && EffectRuntime.InPlay(item))
            .Select(item => item.Id).ToArray();
        if (figures.Length == 0)
            return;

        // 费用预览和逐枚待选不消耗减费。整组成功落位才结束，免费部署也算首次部署。
        rules.Board.Effects.CostModifiers.RemoveAll(item => item.UntilDeployed && item.Matches(group, "deploy"));
        var window = new EffectWindow(Seat: group.Owner, FigureId: figures[0],
            Values: EffectRuntime.Fields(("deploy.groupId", group.Id), ("deploy.figure", figures[0]),
                ("deploy.figures", figures), ("deploy.unitDefId", group.UnitDefId),
                ("deploy.seat", group.Owner), ("deploy.costCards", costCards ?? []), ("deploy.optional", optionalDeployment)));
        ApplyPending(rules, group, window);
        EffectRuntime.Enqueue(rules, RuleTiming.DeployAfter, $"deploy:{group.Id}:{RoomState.NewId()}",
            window);
    }

    private static void ApplyPending(RuleBatchContext rules, GroupView group, EffectWindow window)
    {
        var pending = rules.PendingGroupAttachments;
        foreach (var item in pending.Where(item => item.GroupId == group.Id).ToArray())
        {
            pending.Remove(item);
            var entry = rules.Board.Zones.Where(zone => !zone.Disabled && zone.Kind is "play" or "hand")
                .Where(zone => item.CardOwner is null || zone.Owner == item.CardOwner)
                .Select(zone => (Zone: zone, Index: zone.Cards.FindIndex(card =>
                    card.Id == item.CardId && !card.Disabled && card.AttachedToGroupId is null)))
                .FirstOrDefault(item => item.Index >= 0);
            if (entry.Zone is null)
                throw new OperationError("待部署组的附属牌已失效");

            var card = entry.Zone.Cards[entry.Index];
            var agenda = SecretAgenda(rules, card, group.Owner);
            if (card.SecretOwner is { } secret && (secret != group.Owner || card.OwnedCardId is not null && agenda is null))
                throw new OperationError("待部署组的附属牌已失效");
            Attach(rules, group, (entry.Zone, entry.Index, card), agenda, window);
        }
    }

    internal static OwnedCard? SecretAgenda(RuleBatchContext rules, CardView card, string seat) =>
        card.SecretOwner == seat && card.OwnedCardId is { } id && rules.Story is { } story
            && CampaignCards.FindAgenda(rules, story.ActiveCampaign(), id) is { Visibility: "owner" } agenda
            ? agenda : null;

    internal static void Attach(RuleBatchContext rules, GroupView group, (ZoneState Zone, int Index, CardView Card) entry,
        OwnedCard? agenda, EffectWindow window, int influenceCost = 0)
    {
        var attached = entry.Card with { AttachedToGroupId = group.Id, FaceUp = true, SecretOwner = null };
        var play = rules.Board.Zones.Single(zone => zone.Id == $"{group.Owner}-play");
        if (entry.Zone == play)
            play.Cards[entry.Index] = attached;
        else
        {
            rules.Board.Effects.CardOrigins.TryAdd(entry.Card.Id, new(entry.Zone.Id, entry.Index, entry.Card.SecretOwner));
            entry.Zone.Cards.RemoveAt(entry.Index);
            play.Cards.Add(attached);
        }
        var definition = rules.Room.Package.Cards.FirstOrDefault(card => card.Id == entry.Card.DefId);
        var label = definition is null ? "场上牌" : ContentName.Display(definition.Name, definition.NameZh);
        var audience = StoryVisibility.CanSeeGroup(rules.Board, group.Id, null) ? null : group.Owner;
        if (agenda is not null)
        {
            CampaignCards.Reveal(rules.Board, agenda, placeIfMissing: false);
            rules.Board.AgendaEffects.Add(new(agenda, "reveal", influenceCost));
            rules.Log("agenda.reveal", $"公开议程「{label}」。", kind: "agenda.reveal",
                changes: [LogChange.Reveal(agenda.CardDefId, "stay") with
                {
                    FromZoneId = entry.Zone.Id, SourceAudience = StoryVisibility.Only(agenda.Seat),
                    Event = audience is null ? "attach" : null, GroupId = audience is null ? group.Id : null
                }]);
        }

        if (agenda is null)
            rules.MoveCard(entry.Card.SupplyAttachment ? null : entry.Zone, play, entry.Card, attached, audience, "attach");
        rules.Log("group.attached", $"「{label}」附到 {GroupDisplay.Group(rules.Board, group)}。", audience);
        EffectRuntime.Enqueue(rules, RuleTiming.GroupAttached, $"attach:{group.Id}:{entry.Card.Id}:{RoomState.NewId()}",
            window with { CardId = entry.Card.Id });
    }

    internal static bool LastDefeated(BoardState board, string groupId) =>
        !board.Figures.Any(figure => figure.GroupId == groupId && !figure.IsGroupVacancy);

    internal static void ReturnAfterDefeat(RuleBatchContext rules, RuleTrigger trigger)
    {
        var defeat = trigger.Data!.Value.Deserialize<FigureDefeatEvent>(Database.Json)!;
        var transfer = SkirmishAttachments.Transferable(rules, defeat);
        AfterDefeat(rules.Board, defeat.GroupId, defeat.Kind, rules);
        if (transfer is not null)
            SkirmishAttachments.OfferTransfer(rules, defeat.Seat, transfer);
    }

    internal static bool OffMap(BoardState board, string groupId) =>
        !board.Figures.Any(figure => figure.GroupId == groupId && EffectRuntime.InPlay(figure));

    internal static void AfterDefeat(BoardState board, string groupId, FigureDefeatKind kind, RuleBatchContext? rules = null)
    {
        if (kind == FigureDefeatKind.Defeated && LastDefeated(board, groupId))
        {
            if (board.Story?.OpeningAllyGroupId == groupId)
                board.Story.AllyThreatPayments = 0;
            Return(board, groupId, rules);
        }
        else if (kind != FigureDefeatKind.Wounded && OffMap(board, groupId))
            ReturnSupply(board, groupId, rules);
    }

    internal static void Return(BoardState board, string groupId, RuleBatchContext? rules = null)
    {
        ReturnSupply(board, groupId, rules);
        foreach (var zone in board.Zones)
        for (var index = 0; index < zone.Cards.Count; index++)
        {
            var card = zone.Cards[index];
            if (card.AttachedToGroupId != groupId)
                continue;
            var detached = card with { AttachedToGroupId = null };
            if (card.CommandAttachment)
            {
                zone.Cards.RemoveAt(index--);
                var discard = board.Zones.Single(z => z.Id == $"{card.CommandReturnSeat ?? zone.Owner}-discard");
                discard.Cards.Add(
                    detached with { CommandAttachment = false, Exhausted = false, CommandReturnSeat = null });
                rules?.MoveCard(zone, discard, card, discard.Cards[^1], action: "detach");
            }
            else
            {
                zone.Cards[index] = detached;
                rules?.MoveCard(zone, zone, card, detached, action: "detach");
            }
        }
    }

    internal static void ReturnSupply(BoardState board, string groupId, RuleBatchContext? rules = null)
    {
        foreach (var zone in board.Zones)
        {
            var cards = zone.Cards.Where(card => card.SupplyAttachment && card.AttachedToGroupId == groupId).ToArray();
            foreach (var card in cards)
            {
                zone.Cards.Remove(card);
                rules?.MoveCard(zone, null, card, null, action: "detach");
                board.Interaction.ExhaustedCardIds.Remove(card.Id);
            }
        }
    }

    internal static void SetOwner(BoardState board, GroupView group, string owner, RuleBatchContext? rules = null)
    {
        var index = board.Groups.FindIndex(item => item.Id == group.Id);
        if (index < 0)
            throw new OperationError("找不到要移交控制的部署组");

        board.Groups[index] = group with { Owner = owner };
        foreach (var figure in board.Figures.Where(figure => figure.GroupId == group.Id).ToArray())
        {
            var figureIndex = board.Figures.IndexOf(figure);
            board.Figures[figureIndex] = figure with { Owner = owner };
        }

        var attachment = board.Zones.SelectMany(zone => zone.Cards.Select(card => (Zone: zone, Card: card)))
            .FirstOrDefault(item => item.Card.SupplyAttachment && item.Card.AttachedToGroupId == group.Id);
        if (attachment.Card is null)
            return;

        attachment.Zone.Cards.Remove(attachment.Card);
        if (board.Zones.Find(zone => zone.Id == $"{owner}-play") is { } target)
        {
            target.Cards.Add(attachment.Card);
            rules?.MoveCard(attachment.Zone, target, attachment.Card, attachment.Card);
        }
        else
            board.Interaction.ExhaustedCardIds.Remove(attachment.Card.Id);
    }
}
