using Tactable.Geometry;
using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal static class StoryMovementLinks
{
    public static MovementLinkView[]? View(RoomState room)
    {
        var links = Steps(room, room.Board);
        return links is { Count: > 0 } ? links.ToArray() : null;
    }

    public static ILookup<Cell, Cell>? Resolve(RoomState room, BoardState board, string owner) =>
        Steps(room, board)?.Where(link => link.Seat is null || link.Seat == owner)
            .ToLookup(link => link.From, link => link.To);

    private static HashSet<MovementLinkView>? Steps(RoomState room, BoardState board)
    {
        if (board.Story is not { } story
            || room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId).Script?.MovementLinks
                is not { Length: > 0 } links)
            return null;

        // 每次读取桌面坐标，换图、移动或撤销都不需要维护另一份状态。
        // 两端都公开时才提供路径，避免通过可达格泄露暗面的规则。
        var cells = PublicPoints(story, board);
        var steps = new HashSet<MovementLinkView>();
        foreach (var link in links)
        {
            if (cells.TryGetValue(link.FromRef, out var from) && cells.TryGetValue(link.ToRef, out var to) && from != to)
            {
                steps.Add(new(from, to) { Seat = link.Seat });
                steps.Add(new(to, from) { Seat = link.Seat });
            }
        }

        return steps;
    }

    internal static Dictionary<string, Cell> PublicPoints(StoryState story, BoardState board)
    {
        var cells = new Dictionary<string, Cell>();
        foreach (var token in board.Tokens)
        {
            if (token.FaceUp && !token.IsIncapacitated && token.CarrierFigureId is null
                && !board.Interaction.Carriers.ContainsKey(token.Id)
                && story.Tokens.GetValueOrDefault(token.Id) is { Ref: { } reference, Audience: null or "all" })
                cells[reference] = new(token.X, token.Y);
        }
        return cells;
    }
}
