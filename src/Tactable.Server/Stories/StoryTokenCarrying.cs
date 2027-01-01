using Tactable.Geometry;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    private FigureView? CarryRecipient(StoryAction action)
    {
        var recipientId = action.ByActor ? interactingFigureId : interacted;
        if (action.GroupRef is { } groupRef)
        {
            var groupId = state.Groups.GetValueOrDefault(groupRef);
            recipientId = board.Groups.Find(item => item.Id == groupId)
                ?.FigureIds.ElementAtOrDefault((action.Index ?? 1) - 1);
        }
        return board.Figures.Find(figure => figure.Id == recipientId && IsDeployed(figure));
    }

    private StoryLog CarryToken(StoryAction action)
    {
        var token = action.Ref is { } reference ? ObjectToken(reference) : FindCarriedToken(action.Refs!, null).Token;
        if (token is null)
            return new(action.Type, "当前没有符合条件的标记", "p1");

        var recipient = CarryRecipient(action);
        if (recipient is null)
            return new(action.Type, "携带者当前不在场", "p1");

        var carried = BoardActions.WithCarrier(board, token);
        var cell = new Cell(recipient.X!.Value, recipient.Y!.Value);
        var updated = carried.CarrierFigureId switch
        {
            null => ObjectiveTokenEngine.PickUp(carried, recipient.Id, cell, true, true).Token!,
            var fromId when fromId == recipient.Id => carried,
            var fromId => ObjectiveTokenEngine.Transfer(carried, fromId, recipient.Id, cell, true, true, true).Token!
        };
        BoardActions.ChangeTokenCarrier(board, token, updated);

        var previous = state.Tokens[token.Id];
        var current = previous with
        {
            Audience = action.Audience ?? previous.Audience,
            DropAudience = action.DropAudience ?? previous.DropAudience
        };
        state.Tokens[token.Id] = current;
        var audience = StoryVisibility.Intersect(previous.Audience, current.Audience);
        if (!StoryVisibility.CanSeeFigure(board, recipient.Id, "p2"))
            audience = "p1";
        return new(action.Type, $"{GroupDisplay.InSentence(room, board, recipient)}携带 {(token.FaceUp ? token.Label : "暗面标记")}", audience);
    }

    private StoryLog DropOnToken(StoryAction action)
    {
        var target = ObjectToken(action.Ref!);
        var (token, _) = FindCarriedToken(action.Refs!, null);
        if (token is null || target is null || board.Interaction.Carriers.ContainsKey(target.Id))
            return new(action.Type, "没有可放下的标记或落点", "p1");

        // 只解除携带，保留原标记及其引用。后续仍可拾取，结算按实际落点统计。
        BoardActions.ChangeTokenCarrier(board, token, new(token.Id, new(target.X, target.Y)));
        var info = state.Tokens[token.Id];
        if (info.DropAudience is { } audience)
            state.Tokens[token.Id] = info = info with { Audience = audience, DropAudience = null };
        return new(action.Type, $"放下{(token.FaceUp ? token.Label : "暗面标记")}到{CellLabel.For(target.X, target.Y)}",
            StoryVisibility.Intersect(info.Audience, state.Tokens[target.Id].Audience));
    }

    private StoryLog ConsumeToken(StoryAction action, string? selectedCarrierId = null, string? choosingSeat = null)
    {
        var (token, carrier) = FindCarriedToken(action.Refs!, action.Selector, selectedCarrierId, choosingSeat);
        if (token is null)
            return new(action.Type, "当前没有符合条件的携带标记", "p1");

        RemoveStoryToken(token, action.Reason ?? "claimed", carrier!.Owner);
        var audience = state.Tokens[token.Id].Audience;
        if (action.Damage is > 0 && batch is not null)
            FigureDamage.ApplyDamage(batch, carrier.Id, action.Damage.Value, audience, cause: new("rule"));
        return new(action.Type, $"耗用标记物 {(token.FaceUp ? token.Label : "暗面标记")}", audience);
    }

    private (TokenView? Token, FigureView? Carrier) FindCarriedToken(string[] references, FigureSelector? selector, string? selectedCarrierId = null, string? choosingSeat = null)
    {
        foreach (var reference in references)
        {
            var token = ObjectToken(reference);
            if (token is null || choosingSeat is not null && !StoryVisibility.CanSeeToken(state, token.Id, choosingSeat)
                || !board.Interaction.Carriers.TryGetValue(token.Id, out var carrierId))
                continue;
            var carrier = board.Figures.Find(figure => figure.Id == carrierId && IsDeployed(figure));
            if (carrier is not null && (selectedCarrierId is null || carrier.Id == selectedCarrierId)
                && (selector is null ? selectedCarrierId is not null || carrierId == interactingFigureId : SelectsFigure(selector, carrier)))
                return (token, carrier);
        }

        return default;
    }

    internal void RemoveStoryToken(TokenView token, string reason, string? seat, string? claimant = null)
    {
        // 携带中的标记坐标仍可能是拾取前的位置，离场前先检查携带关系。
        RecordRemoval(token.Id, reason, seat, board.Interaction.Carriers.ContainsKey(token.Id) ? null : token, claimant);
        TakeTokenOffMap(token);
        batch?.MarkTokenRemovalRecorded(token.Id);
    }

    private void TakeTokenOffMap(TokenView token)
    {
        board.Tokens.Remove(token);
        board.Interaction.Carriers.Remove(token.Id);
        board.Interaction.RetainedSuccesses.Remove(token.Id);
        board.Interaction.UsedChecks.Remove(token.Id);
    }
}
