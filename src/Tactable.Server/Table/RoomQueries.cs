using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal sealed partial class RoomService
{
    public Task<ReachView> QueryReach(string connectionId, string figureId, int mp) => Locked(() =>
    {
        if (!TryGetClient(connectionId, out var room, out var client))
            throw Error("请先加入房间");

        var figure = room.Board.Figures.FirstOrDefault(figure => figure.Id == figureId);
        if (figure is not { W: 1, H: 1 } || mp < 0
            || !StoryVisibility.CanSeeGroup(room.Board, figure.GroupId, room.SeatOf(client.PlayerId)))
            return Task.FromResult(new ReachView([]));

        var geometry = TableGeometry.For(room.Board, room.Package.Settings?.Geometry);
        return Task.FromResult(new ReachView(geometry.Reach(figureId, mp)));
    });

    public Task<MeasureResult> QueryMeasure(string connectionId, JsonElement from, JsonElement to) => Locked(() =>
    {
        if (!TryGetClient(connectionId, out var room, out var client))
            throw Error("请先加入房间");

        try
        {
            var seat = room.SeatOf(client.PlayerId);
            var start = TableGeometry.Target(room.Board, from, seat);
            var end = TableGeometry.Target(room.Board, to, seat);
            var geometry = TableGeometry.For(room.Board, room.Package.Settings?.Geometry);
            return Task.FromResult(geometry.Measure(start, end));
        }
        catch (OperationError exception)
        {
            throw Error(exception.Message);
        }
    });
}

internal sealed record ReachView(IReadOnlyList<ReachCell> Cells);
