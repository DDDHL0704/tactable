using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    internal static string? ObjectAudience(BoardState board, AttackTarget target) =>
        target.Kind == "token" ? board.Story?.Tokens.GetValueOrDefault(target.Id)?.Audience : null;

    private (TokenView? Token, StoryDoor? Door, DoorObject? State) RequireObject(AttackTarget target, bool closedDoor = false)
    {
        if (target.Kind == "token")
        {
            var token = board.Story is null
                ? Find(board.Tokens, target.Id, token => token.Id, "标记物")
                : StoryVisibility.RequireToken(board, target.Id, seat);
            if (token.Health is null)
                throw new OperationError("标记物不可攻击");
            return (token, null, null);
        }

        if (target.Kind != "door")
            throw new OperationError("物件目标须为标记物或门");
        var door = DoorObjects.Find(board, DoorObjects.Groups(room, board), target.Id)
            ?? throw new OperationError("找不到门");
        var state = board.DoorObjects.GetValueOrDefault(door.Id);
        if (state?.Health is null || closedDoor && DoorObjects.IsOpen(board, door))
            throw new OperationError("门不可攻击");
        return (null, door, state);
    }

    private const string ObjectAttackerBlocked = "该阵营不能攻击此物件";

    private static bool CanAttackObject(ObjectAttackRules? rules, string attackerSeat) =>
        rules?.AttackerSeats?.Contains(attackerSeat) != false;

    private (int Block, string[] Dice) ObjectDefense(BoardGeometry geometry, AttackTarget target)
    {
        var (token, door, state) = RequireObject(target, closedDoor: true);
        var defense = (token?.AttackRules ?? state?.AttackRules)?.Defense;
        if (defense is null)
            return (0, []);

        var block = defense.Block;
        if (defense.AdjacentBlock is { } bonus)
        {
            var doorCells = door is null ? [] : DoorCells(board, door);
            var guards = board.Figures.Where(figure => figure.Owner == bonus.Seat && IsAttackFigure(figure)
                && StoryVisibility.CanSeeGroup(board, figure.GroupId, seat)
                && (token is not null
                    ? geometry.IsAdjacent(MeasureTarget.At(new(token.X, token.Y)), MeasureTarget.ForFigure(figure.Id))
                    : doorCells.Any(cell => Occupies(figure, cell))));
            var count = bonus.PerFigure ? guards.Count() : guards.Take(1).Count();
            block = (int)Math.Min(int.MaxValue, block + (long)count * bonus.Block);
        }
        return (block, defense.Dice ?? []);
    }

    private string AdjustObject()
    {
        var (token, door, state) = RequireObject(AttackTarget.Read(input));
        var damage = input.Int("damage");
        var previous = token?.Damage ?? state?.Damage ?? 0;
        var label = ChangeDamage(token, door, state, damage);
        return $"调整 {label} 的伤害，{previous} → {Math.Max(0, previous + (long)damage)}";
    }

    private string ChangeDamage(TokenView? token, StoryDoor? door, DoorObject? state, int delta)
    {
        if (token is not null)
        {
            board.Tokens[board.Tokens.IndexOf(token)] = token with { Damage = NewDamage(token.Damage ?? 0, delta) };
            return TokenLabel(token);
        }

        board.DoorObjects[door!.Id] = state! with { Damage = NewDamage(state.Damage, delta) };
        return DoorLabel.For(board.Map, door);
    }

    private static int NewDamage(int previous, int delta) => checked((int)Math.Max(0, previous + (long)delta));
    private static string TokenLabel(TokenView token) => token.FaceUp ? token.Label : "暗面标记";

    private string DestroyDoor()
    {
        var target = AttackTarget.Read(input);
        if (target.Kind != "door")
            throw new OperationError("摧毁门需要指定门");
        var (_, door, _) = RequireObject(target);
        var label = DoorLabel.For(board.Map, door!);
        board.Map = board.Map with { Edges = board.Map.Edges.Where(edge => !door!.EdgeIds.Contains(edge.Id)).ToArray() };
        board.DoorObjects.Remove(target.Id);
        return $"摧毁{label}";
    }

    private static Cell[] DoorCells(BoardState board, StoryDoor door) =>
        door.EdgeIds.SelectMany(id =>
        {
            var pair = id[2..].Split(',');
            var x = int.Parse(pair[0]);
            var y = int.Parse(pair[1]);
            return new[] { new Cell(x, y), id[0] == 'v' ? new Cell(x - 1, y) : new Cell(x, y - 1) };
        }).Distinct().Where(cell => PackageValidation.IsPlayableCell(board.Map, cell.X, cell.Y)).ToArray();

    private static bool Occupies(FigureView figure, Cell cell) => !figure.Defeated && figure.X is { } x && figure.Y is { } y
        && cell.X >= x && cell.X - x < figure.W && cell.Y >= y && cell.Y - y < figure.H;

    private AttackMeasure MeasureDoor(BoardGeometry geometry, FigureView attacker, StoryDoor door, bool ranged)
    {
        var adjacent = DoorCells(board, door);

        // 和门共边时直接测门，避免按同格目标测出距离 0 且无视线。
        if (adjacent.Any(cell => Occupies(attacker, cell)))
            return new(1, true, ranged);
        var from = MeasureTarget.ForFigure(attacker.Id);
        var nearest = adjacent.Select(cell => geometry.Measure(from, MeasureTarget.At(cell), ignoreTargetCellOccupants: true))
            .Where(result => result.Los && result.Distance is not null)
            .OrderBy(result => result.Distance).FirstOrDefault();
        return new(nearest?.Distance, nearest is not null, ranged);
    }
}
