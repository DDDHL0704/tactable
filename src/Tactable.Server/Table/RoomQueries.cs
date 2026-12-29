using System.Text.Json;
using System.Text.Json.Serialization;
using Tactable.Geometry;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class RoomService
{
    public async Task<CommandPlaysView> QueryCommandPlays(string connectionId, JsonElement plays)
    {
        // 遭遇战操作在桌面副本上执行。锁内取同一版房间和推送序号，耗时的攻击目标检查只读这版桌面。
        var (room, seat, order) = await Locked(() =>
        {
            if (!TryGetClient(connectionId, out var current, out var client))
                throw Error("请先加入房间");
            var owner = current.SeatOf(client.PlayerId) ?? throw Error("请先入座");
            return (current, owner, client.Push.ViewOrder);
        });
        if (room.Mode != "skirmish")
            return new CommandPlaysView(order, false, "指令牌只用于遭遇战", []);
        if (room.PendingBatch is not null)
            return new CommandPlaysView(order, false, "还有待选，请先完成选择或撤销", []);
        if (room.Board.SkirmishResult is not null)
            return new CommandPlaysView(order, false, "遭遇战已结束，可撤销", []);
        try
        {
            SkirmishOpening.RequireRosterAction(room.Board, seat, "card.playCommands", default);
            var rules = CreateRules(room, room.Board, seat, room.Seq + 1, new("query"), preview: true);
            return CommandPlay.Query(rules, plays, order);
        }
        catch (OperationError exception)
        {
            return new CommandPlaysView(order, false, exception.Message, []);
        }
    }

    public Task<ReachView> QueryReach(string connectionId, string figureId, int mp) => Locked(() =>
    {
        if (!TryGetClient(connectionId, out var room, out var client))
            throw Error("请先加入房间");

        var figure = room.Board.Figures.FirstOrDefault(figure => figure.Id == figureId);
        if (figure is not { W: 1, H: 1 } || !StatusDeployment.IsOnMap(figure) || mp < 0
            || !StoryVisibility.CanSeeGroup(room.Board, figure.GroupId, room.SeatOf(client.PlayerId)))
            return new ReachView([]);

        var cells = Rules.ActionEngine.Movement(room, room.Board, figure, room.SeatOf(client.PlayerId)).Reach(mp);
        return new ReachView(cells.Select(cell => new ReachCellView(cell.Cell.X, cell.Cell.Y, cell.Cost,
            cell.CanEnd, cell.DifficultExtra, cell.EnemyExtra) { Previous = cell.Previous }).ToArray());
    });

    public Task<MeasureResult> QueryMeasure(string connectionId, JsonElement from, JsonElement to) => Locked(() =>
    {
        if (!TryGetClient(connectionId, out var room, out var client))
            throw Error("请先加入房间");

        try
        {
            var seat = room.SeatOf(client.PlayerId);
            room = Rules.SkirmishOpening.ForViewer(room, seat);
            var start = TableGeometry.Target(room.Board, from, seat);
            var end = TableGeometry.Target(room.Board, to, seat);
            var actor = start.FigureId is { } id ? room.Board.Figures.Find(figure => figure.Id == id) : null;
            var geometry = TableGeometry.For(room.Board, room.Package, actor);
            return geometry.Measure(start, end);
        }
        catch (OperationError exception)
        {
            throw Error(exception.Message);
        }
    });
}

internal sealed record ReachCellView(int X, int Y, int Cost, bool CanEnd, int DifficultExtra, int EnemyExtra)
    : ReachCell(X, Y, Cost, CanEnd)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Cell? Previous { get; init; }
}
internal sealed record ReachView(IReadOnlyList<ReachCellView> Cells);

internal sealed record CommandPlaysView(long ViewOrder, bool CanSubmit, string? Reason, CommandCardOption[] Cards);
internal sealed record CommandCardOption(string CardId, bool Playable, string[] FigureIds, bool WithoutFigure,
    string? Reason, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? QueueOnlyFigureIds = null);
