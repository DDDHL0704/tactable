using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal static class GroupAttachments
{
    internal const string ReturnContinuation = "group.returnAttachments";

    internal static void Deployed(RuleBatchContext rules, GroupView group)
    {
        var figure = rules.Board.Figures.Find(item => item.GroupId == group.Id && EffectRuntime.InPlay(item));
        if (figure is null)
            return;

        EffectRuntime.Enqueue(rules, RuleTiming.DeployAfter, $"deploy:{group.Id}:{RoomState.NewId()}",
            new(Seat: group.Owner, FigureId: figure.Id,
                Values: EffectRuntime.Fields(("deploy.groupId", group.Id), ("deploy.figure", figure.Id))));
    }

    internal static bool LastDefeated(BoardState board, string groupId) =>
        !board.Figures.Any(figure => figure.GroupId == groupId && !figure.Defeated);

    internal static void ReturnAfterDefeat(RuleBatchContext rules, RuleTrigger trigger)
    {
        var defeat = trigger.Data!.Value.Deserialize<FigureDefeatEvent>(Database.Json)!;
        if (LastDefeated(rules.Board, defeat.GroupId))
            Return(rules.Board, defeat.GroupId);
    }

    internal static void Return(BoardState board, string groupId)
    {
        foreach (var zone in board.Zones)
        for (var index = 0; index < zone.Cards.Count; index++)
        {
            var card = zone.Cards[index];
            if (card.AttachedToGroupId == groupId)
                zone.Cards[index] = card with { AttachedToGroupId = null };
        }
    }
}
