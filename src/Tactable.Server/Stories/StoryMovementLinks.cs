using Tactable.Geometry;
using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal static class StoryMovementLinks
{
    public static MovementLinkView[]? View(RoomState room)
    {
        var links = Resolve(room, room.Board);
        return links is { Count: > 0 }
            ? links.SelectMany(destinations => destinations.Select(to => new MovementLinkView(destinations.Key, to))).ToArray()
            : null;
    }

    public static ILookup<Cell, Cell>? Resolve(RoomState room, BoardState board)
    {
        if (board.Story is not { } story
            || room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId).Script?.MovementLinks
                is not { Length: > 0 } links)
            return null;

        // 每次读取桌面坐标，换图、移动或撤销都不需要维护另一份状态。
        // 两端都公开时才提供路径，避免通过可达格泄露暗面的规则。
        var cells = PublicPoints(story, board);
        var steps = new HashSet<(Cell From, Cell To)>();
        foreach (var link in links)
        {
            if (cells.TryGetValue(link.FromRef, out var from) && cells.TryGetValue(link.ToRef, out var to) && from != to)
            {
                steps.Add((from, to));
                steps.Add((to, from));
            }
        }

        return steps.ToLookup(step => step.From, step => step.To);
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
