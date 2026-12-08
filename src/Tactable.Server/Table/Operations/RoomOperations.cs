using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Tactable.Server.Storage;
using Tactable.Server.Campaigns;

namespace Tactable.Server.Table;

internal sealed partial class RoomService
{
    private const int UndoLimit = 50;
    private readonly Dictionary<string, LinkedList<UndoStep>> undo = [];

    public Task<TableResult> Do(string connectionId, JsonElement op) => Locked(async () =>
    {
        if (!TryGetClient(connectionId, out var room, out var client))
            return new TableResult(false, "请先加入房间");
        if (room.CampaignTaskStatus == RoomState.SettledTask)
            return new TableResult(false, "任务已结算");

        var seat = room.SeatOf(client.PlayerId);
        if (seat is null)
            return new TableResult(false, "请先入座");

        var input = new OperationInput(op);
        var history = undo.GetValueOrDefault(room.RoomId);
        var previous = room.Board;
        long? undoneSeq = null;
        string type;
        string text;
        BoardState board;
        try
        {
            type = input.Text("type");
            if (type == "campaign.settle")
                return await Settle(room, seat, input);
            if (type == "undo")
            {
                var step = history?.Last?.Value ?? throw new OperationError("没有可撤销的操作");
                undoneSeq = step.Seq;
                board = step.Board;
                text = $"撤销第 {step.Seq} 步";
            }
            else
            {
                // 从独立副本执行，失败的操作不会改动当前桌面。
                board = JsonSerializer.Deserialize<BoardState>(
                    JsonSerializer.SerializeToUtf8Bytes(previous, Database.Json), Database.Json)!;
                var actions = new BoardActions(room, board, seat, input);
                if (type == "plan.apply")
                {
                    if (!Guid.TryParse(input.Text("planId"), out var planId) || Plans.Get(client.PlayerId, planId) is not { } plan)
                        throw new OperationError("找不到方案");
                    text = actions.ApplyPlan(plan);
                }
                else
                {
                    text = actions.Apply(type);
                }
            }
        }
        catch (OperationError exception)
        {
            return new TableResult(false, exception.Message);
        }
        catch (CampaignException exception)
        {
            return new TableResult(false, exception.Message);
        }
        catch (OverflowException)
        {
            return new TableResult(false, "数值超出范围");
        }

        room = Save(RecordOperation(room with { Board = board }, seat, text, undoneSeq), type, undoneSeq);

        if (undoneSeq is not null)
        {
            history!.RemoveLast();
        }
        else
        {
            if (history is null)
                undo[room.RoomId] = history = new();
            history.AddLast(new UndoStep(room.Seq, previous));
            if (history.Count > UndoLimit)
                history.RemoveFirst();
        }

        Log(room, seat, type);
        await Broadcast(room);
        return new TableResult(true, Seq: room.Seq);
    });

    private static RoomState RecordOperation(RoomState room, string seat, string text, long? undoneSeq = null)
    {
        var seq = room.Seq + 1;
        var entry = new LogEntry(seq, DateTimeOffset.UtcNow, seat, $"{room.Seats[seat].Label} {text}", false);
        var log = room.Log.TakeLast(199).Select(item => item.Seq == undoneSeq ? item with { Undone = true } : item).ToList();
        log.Add(entry);
        return room with { Seq = seq, Log = log };
    }

    private async Task<TableResult> Settle(RoomState room, string seat, OperationInput input)
    {
        if (room.CampaignId is null)
            return new TableResult(false, "房间未关联战役存档");
        if (room.MissionId is not null)
            return new TableResult(false, "任务结束后才能结算");

        CampaignSides? sides;
        try
        {
            var value = input.Property("sides");
            sides = value.ValueKind == JsonValueKind.Object ? value.Deserialize<CampaignSides>(Database.Json) : null;
        }
        catch (JsonException)
        {
            return new TableResult(false, "请填写双方有效的数值和物品");
        }

        if (!CampaignValidation.ValidSides(sides))
            return new TableResult(false, "请填写双方有效的数值和物品");

        const string operation = "campaign.settle";
        room = RecordOperation(room with { CampaignTaskStatus = RoomState.SettledTask }, seat, "结算战役任务");
        room = Save(room, operation, settlement: new(sides!, input.OptionalText("notes")));
        undo.Remove(room.RoomId);
        Log(room, seat, operation);
        await Broadcast(room);
        return new TableResult(true, Seq: room.Seq);
    }

    public Task Ping(string connectionId, int x, int y) => Locked(async () =>
    {
        if (!TryGetClient(connectionId, out var room, out var client))
            throw Error("请先加入房间");
        var seat = room.SeatOf(client.PlayerId);
        if (seat is null)
            throw Error("请先入座");
        if (x < 0 || x >= room.Board.Map.Width || y < 0 || y >= room.Board.Map.Height)
            throw Error("坐标超出地图范围");

        var ids = clients.Where(pair => pair.Value.RoomId == room.RoomId).Select(pair => pair.Key).ToList();
        await HubClients.Clients(ids).SendAsync("Pinged", new { seat, x, y });
        return true;
    });

    public Task Chat(string connectionId, string text) => Locked(async () =>
    {
        if (!TryGetClient(connectionId, out var room, out var client))
            throw Error("请先加入房间");
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length > 300)
            throw Error("聊天内容须为 1 到 300 字");

        var seat = room.SeatOf(client.PlayerId);
        var chat = room.Chat.TakeLast(49).ToList();
        chat.Add(new(DateTimeOffset.UtcNow, seat, client.Nickname, text.Trim()));
        room = Save(room with { Chat = chat });
        Log(room, seat, "chat");
        await Broadcast(room);
        return true;
    });

    private sealed record UndoStep(long Seq, BoardState Board);
}
