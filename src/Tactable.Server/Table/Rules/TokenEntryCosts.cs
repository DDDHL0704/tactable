using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal static class TokenEntryCosts
{
    public static IEnumerable<(TokenDef Definition, Cell Cell)> Active(RoomState room, BoardState board, FigureView actor)
    {
        if (board.Story is not { } story || !room.Package.Tokens.Any(t => t.EntryCost is not null))
            yield break;
        var seat = MissionAffiliation.Seat(room.Package, actor);
        foreach (var definition in room.Package.Tokens.Where(t => t.EntryCost is { } cost && cost.Seat == seat))
        foreach (var token in board.Tokens)
            if (token.DefId == definition.Id && token.FaceUp && token.CarrierFigureId is null
                && !board.Interaction.Carriers.ContainsKey(token.Id) && StoryVisibility.CanSeeToken(story, token.Id, null))
                yield return (definition, new(token.X, token.Y));
    }

    public static string RuleId(TokenDef definition) => $"entry:{definition.Id}";

    public static Dictionary<Cell, int>? Costs(RoomState room, BoardState board, FigureView actor)
    {
        Dictionary<Cell, int>? result = null;
        foreach (var (definition, cell) in Active(room, board, actor))
        {
            var discount = board.Activation?.FigureId == actor.Id
                ? board.ActionState.EntryDiscounts?.GetValueOrDefault(RuleId(definition)) ?? 0 : 0;
            var cost = Math.Max(0, definition.EntryCost!.Points - discount);
            result ??= [];
            result[cell] = Math.Max(result.GetValueOrDefault(cell), cost);
        }
        return result;
    }

    public static bool CanMoveFree(BoardState board) => board.ActionState.EntryDiscounts?.Count > 0;
}
