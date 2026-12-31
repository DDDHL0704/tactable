using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

internal sealed class TableSession : IAsyncDisposable
{
    private readonly WebApplicationFactory<Program> application;
    private readonly HubConnection connection;
    private readonly Channel<TableView> views = Channel.CreateUnbounded<TableView>();

    public TableSession(WebApplicationFactory<Program> app, string? playerId = null)
    {
        application = app;
        PlayerId = playerId ?? Guid.NewGuid().ToString();
        connection = TableClient.ConnectTo(app);
        connection.On<TableView>("View", view => views.Writer.TryWrite(view));
    }

    public string PlayerId { get; }
    public bool ConfirmAttacks { get; set; } = true;

    public async Task<TableView> Connect(string roomId, string nickname, CancellationToken token)
    {
        await connection.StartAsync(token);
        return await connection.InvokeAsync<TableView>("JoinRoom", roomId, PlayerId, nickname, token);
    }

    public async Task<TableView> Join(string roomId, string nickname, string seat, CancellationToken token)
    {
        await Connect(roomId, nickname, token);
        Assert.True((await connection.InvokeAsync<TableResult>("TakeSeat", seat, token)).Ok);
        return await View(view => view.You == seat, token);
    }

    public Task<T> Invoke<T>(string method, object[] args, CancellationToken token) =>
        connection.InvokeCoreAsync<T>(method, args, token);

    public Task<CommandPlaysView> Commands(CancellationToken token, params object[] plays) =>
        Invoke<CommandPlaysView>("QueryCommandPlays", [plays], token);

    public Task<TableResult> Do(object op, CancellationToken token) => Invoke<TableResult>("Do", [op], token);

    public async Task<TableView> Apply(object op, CancellationToken token)
    {
        var result = await Do(op, token);
        Assert.True(result.Ok, result.Error);
        // 旧用例的 Apply 表示走完一次撤销。协议测试直接调用 Do，自行决定答复。
        if (result.UndoStatus == "requested")
        {
            var pending = await View(v => v.Seq == result.Seq && v.UndoRequest is not null, token);
            var request = pending.UndoRequest!;
            var room = application.Services.GetRequiredService<RoomStore>().LoadActive().Single(r => r.RoomId == pending.RoomId);
            var other = room.Seats[request.Requester == "p1" ? "p2" : "p1"];
            await using var respondent = new TableSession(application, other.PlayerId!.Value.ToString());
            await respondent.Connect(room.RoomId, other.Nickname ?? other.Label, token);
            result = await respondent.Do(new { type = "undo.answer", undoRequestId = request.RequestId, accept = true }, token);
            Assert.True(result.Ok, result.Error);
        }
        Assert.NotNull(result.Seq);
        var choiceId = op.GetType().GetProperty("choiceId")?.GetValue(op) as string;
        return await View(view => view.Seq == result.Seq, token, choiceId);
    }

    public async Task<TableView> View(Func<TableView, bool> matches, CancellationToken token, string? answeredChoiceId = null)
    {
        while (true)
        {
            var view = await views.Reader.ReadAsync(token);
            // 连续待选可能共用步号。临时答复撤销的连接断开时会重发桌面，代答前先排除已答的那一问。
            if (answeredChoiceId is not null && view.Action.Choice?.Id == answeredChoiceId)
                continue;
            // 攻击可能由另一席的操作引出，只有收到确认选项的会话能代答。
            if (ConfirmAttacks && view.Action.Choice is { Kind: "attack.confirm" } choice)
            {
                var result = await Do(new { type = "choice.resolve", choiceId = choice.Id, optionId = "attack",
                    seq = view.Seq, requestId = Guid.NewGuid().ToString() }, token);
                Assert.True(result.Ok, result.Error);
                answeredChoiceId = choice.Id;
                if (matches(view))
                    matches = next => next.Seq == result.Seq;
                continue;
            }
            if (matches(view))
                return view;
        }
    }

    public ValueTask DisposeAsync() => connection.DisposeAsync();

    public static async Task<string> Create(HttpClient http, CancellationToken token, string mode = "skirmish", string packageId = "demo", bool freeSetup = true)
    {
        using var response = await http.PostAsJsonAsync("/api/rooms",
            new { name = "货运站", mode, packageId, scenarioId = "supplies", freeSetup }, token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RoomCreated>(cancellationToken: token))!.RoomId;
    }

    private sealed record RoomCreated(string RoomId);
}
