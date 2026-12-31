using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class CardMoveTests
{
    [Fact]
    public async Task CardMovesKeepPrivateFacesAndEventsOutOfOtherViewsEvenAfterRestore()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var board = new BoardState(package.Maps[0], 1, "p1");
        var room = new RoomState("room", "code", "训练场", "campaign", package, "supplies", DateTimeOffset.UnixEpoch, [], board);
        var deck = new ZoneState("deck", "p1", "deck", "牌堆", "none", []);
        var hand = new ZoneState("hand", "p1", "hand", "手牌", "owner", []);
        var discard = new ZoneState("discard", "p1", "discard", "弃牌", "owner", []);
        var play = new ZoneState("play", "p2", "play", "场上", "all", []);

        string View(string def, string? seat)
        {
            var card = new CardView("instance", def, false, false);
            var hidden = card with { SecretOwner = "p1" };
            LogChange Change(int order, ZoneState from, ZoneState to, CardView item, string? action = null) =>
                RuleBatchContext.CardChange(board, from, to, item, item, null, action)! with { Order = order };
            LogChange[] changes = [
                Change(1, deck, hand, card), Change(2, hand, discard, card),
                Change(3, discard, play, hidden), Change(4, play, discard, hidden),
                Change(5, hand, play, hidden, "attach"), new("damage", Amount: 1, Order: 6),
                Change(7, deck, hand, card), Change(8, hand, play, hidden, "attach"), Change(9, deck, hand, card)
            ];
            room.Log.Clear();
            room.Log.Add(new LogEntry(1, DateTimeOffset.UnixEpoch, "p1", "处理手牌", false)
            {
                BatchId = "batch",
                Changes = JsonSerializer.Deserialize<LogChange[]>(JsonSerializer.Serialize(changes, Database.Json), Database.Json)
            });
            var result = Assert.Single(StoryVisibility.Log(room, seat, [])).Changes!;
            Assert.Equal(Enumerable.Range(1, result.Length), result.Select(c => c.Order!.Value));
            if (seat == "p1")
            {
                Assert.Equal(9, result.Length);
                Assert.All(result[..5], c => Assert.Equal(def, c.CardId));
            }
            else
            {
                Assert.Equal(4, result.Length);
                Assert.All(result, c => Assert.Null(c.CardId));
                Assert.Equal("damage", result[^2].Kind);
                Assert.Equal(2, result[^1].Amount);
            }
            return JsonSerializer.Serialize(result, Database.Json);
        }
        foreach (var seat in new string?[] { "p2", null })
            Assert.Equal(View("alpha", seat), View("beta", seat));
        Assert.NotEqual(View("alpha", "p1"), View("beta", "p1"));
        room.Log.Clear();
        var other = play with { Id = "other", Owner = "p1" };
        var visible = new CardView("item", "badge", true, false);
        room.Log.Add(new LogEntry(2, DateTimeOffset.UnixEpoch, "p1", "转交", false)
        {
            Changes = [
                RuleBatchContext.CardChange(board, other, play, visible, visible, "only:p1", null)!,
                RuleBatchContext.CardChange(board, play, other, visible, visible, "only:p2", null)!
            ]
        });
        foreach (var seat in new string?[] { "p1", "p2", null })
        {
            var moves = Assert.Single(StoryVisibility.Log(room, seat, [])).Changes!;
            Assert.Equal(["play", "other"], moves.Select(c => c.ToZoneId));
            Assert.All(moves, c => Assert.Equal("badge", c.CardId));
        }
        room.Log.Clear();
        room.Log.Add(new LogEntry(2, DateTimeOffset.UnixEpoch, "p1", "旧记录", false));
        Assert.Null(Assert.Single(StoryVisibility.Log(room, "p2", [])).Changes);
    }
}
