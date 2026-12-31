using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

// 任务移动场上的标记和棋子：两枚标记换位、暗放一批标记、朝一个方向推动。
internal sealed partial class EffectExecution
{
    private void SwapTokens()
    {
        // 被携带的标记跟着棋子走，不参与换位。
        bool Free(EffectTarget item) => item.Kind == "token" && !Board.Interaction.Carriers.ContainsKey(item.Id);
        var partnerSpec = TargetSpecFor("with");
        var firstLimit = TargetSpecFor("target")?.WithoutMark is null ? "" : "本轮没移动过的";
        var secondLimit = partnerSpec?.WithoutMark is null ? "" : "本轮没移动过的";
        var optional = Read<bool>("optional");
        var skip = optional ? "可跳过" : "";
        var partners = TargetCandidates(partnerSpec, Free);
        if (Target(legal: item => Free(item) && partners.Any(partner => partner.Id != item.Id), prompt: $"交换哪枚{firstLimit}标记的位置？{skip}",
                optional: optional) is not { } first
            || Target("with", item => Free(item) && item.Id != first.Id, $"让{first.Label}和哪枚{secondLimit}其他标记交换位置？") is not { } second)
            return;
        var a = Board.Tokens.FindIndex(token => token.Id == first.Id);
        var b = Board.Tokens.FindIndex(token => token.Id == second.Id);
        var (left, right) = (Board.Tokens[a], Board.Tokens[b]);
        Board.Tokens[a] = left with { X = right.X, Y = right.Y };
        Board.Tokens[b] = right with { X = left.X, Y = left.Y };
        if (ArgText("storeAs") is { } key)
            state.Values[key] = JsonSerializer.SerializeToElement(new[] { left.Id, right.Id });
        rules.Log("token.swap", $"{EffectLabel}，{TokenFaces.PublicLabel(rules.Room, Board, left)}"
            + $"和{TokenFaces.PublicLabel(rules.Room, Board, right)}交换位置");
        state.Changed = true;
    }

    private void PlaceHiddenTokens()
    {
        var definitions = Read<string[]>("tokenDefIds")!
            .Select(id => rules.Room.Package.Tokens.Single(token => token.Id == id)).ToArray();
        var candidates = TargetCandidates(Read<TargetSpec>("destination")!).DistinctBy(item => item.Point.Cell).ToArray();
        var apart = Number("apart", 0, 0);
        var spacing = apart > 0 && definitions.Length > 1 ? $"与己方其他坐标须相距超过{apart}格" : "";
        var geometry = Geometry(null);
        var cells = new List<Cell>();
        for (var i = 0; i < definitions.Length; i++)
        {
            // 隔着墙量不出距离也算够远。
            var open = candidates.Where(item => cells.All(cell => cell != item.Point.Cell
                && !(geometry.Distance(MeasureTarget.At(cell), item.Point) <= apart))).ToArray();
            if (open.Length == 0)
                break;
            var id = Pick($"hidden:{i}", open.Select(TargetOption).ToArray(),
                $"把{ContentName.Display(definitions[i].Name, definitions[i].NameZh)}暗放在哪格？（第{i + 1}/{definitions.Length}枚）{spacing}", always: true, hideOptionCount: true);
            // 全部选完才一起放上桌，中途只有选择方看得到自己的待选。
            if (id is null)
                return;
            cells.Add(open.Single(item => item.Id == id).Point.Cell);
        }

        var placed = cells.Select((cell, i) => TokenFaces.Turn(AttackableOptions.Initialize(
            new TokenView(RoomState.NewId(), definitions[i].Id, ContentName.Display(definitions[i].Name, definitions[i].NameZh),
                definitions[i].Color, cell.X, cell.Y, true, Seat)
            {
                BackImage = definitions[i].BackImage, BackColor = definitions[i].BackColor, Terrain = definitions[i].Terrain
            }, definitions[i].Attackable), false, Seat)).ToList();
        if (placed.Count == 0)
            return;
        if (ArgText("storeAs") is { } key)
            state.Values[key] = JsonSerializer.SerializeToElement(placed.Select(token => token.Id));
        // 打乱上桌顺序，对手不能按放置先后猜出哪枚是哪种。
        while (placed.Count > 0)
        {
            var index = rules.Room.Next(Board, "token-position", placed.Count);
            Board.Tokens.Add(placed[index]);
            placed.RemoveAt(index);
        }
        rules.Log("token.hidden", $"{EffectLabel}，{rules.Room.Seats[Seat].Label} 暗放了 {cells.Count} 枚标记");
        state.Changed = true;
    }

    private static (int X, int Y) Heading(string direction) => direction switch
    {
        "north" => (0, -1), "south" => (0, 1), "east" => (1, 0), _ => (-1, 0)
    };

    // 从最靠近该方向的一枚开始，前面的先让出格子。
    private EffectTarget[] Foremost(EffectTarget[] targets, string direction)
    {
        var (x, y) = Heading(direction);
        int Reach(EffectTarget target) => (target.Figure is { } figure ? BoardActions.OccupiedCells(Board, figure) : target.Cells ?? [target.Point.Cell])
            .Select(cell => cell.X * x + cell.Y * y).DefaultIfEmpty(int.MinValue).Max();
        return [.. targets.OrderByDescending(Reach).ThenBy(target => target.Id, StringComparer.Ordinal)];
    }

    // 沿直线能走几格走几格，一格都走不了就留在原地。
    private Cell[] StraightPath(FigureView figure, string direction, int spaces)
    {
        var (x, y) = Heading(direction);
        var movement = ActionEngine.Movement(rules.Room, Board, figure, allowMassivePush: false, allowMovementLinks: false, voluntary: false);
        var path = Enumerable.Range(1, spaces).Select(i => new Cell(figure.X!.Value + x * i, figure.Y!.Value + y * i)).ToArray();
        while (path.Length > 0 && movement.ValidatePath(path, spaces, countSpaces: true).Reason is not null)
            path = path[..^1];
        return path;
    }
}
