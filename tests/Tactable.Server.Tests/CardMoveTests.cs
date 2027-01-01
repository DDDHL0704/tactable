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
    public async Task HiddenLinesShareOnlyVisibleResultsAndKeepOrderAfterReload()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var board = new BoardState(package.Maps[0], 1, "p1") { Story = new("book", "mission", 1) };
        board.Story.UnrevealedReserveGroups.Add("group", ["hidden"]);
        var room = new RoomState("room", "code", "训练场", "campaign", package, "supplies", DateTimeOffset.UnixEpoch, [], board);
        var hero = new FigureView("hero", "team", "p2", "p2-unit-1", "卫兵", 1, 1, 1, 1, 0, 0, [], [], false);
        board.Figures.Add(hero);
        board.Groups.Add(new("team", "p2", "p2-unit-1", "卫兵", false, [hero.Id]));
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), new("one"));
        FigureDamage.AdjustFromStory(rules, hero, 2, 0, [], [], "only:p1");
        var damage = Assert.Single(rules.TakeChanges(hero.Id)!);
        var line = new LogEntry(1, DateTimeOffset.UnixEpoch, "p1", "暗中伏击", false)
        {
            BatchId = "one", Kind = "story.trigger", Audience = "only:p1",
            Changes = [
                new("damage", "hidden", Amount: 1, Order: 1),
                damage with { SourceFigureId = "hidden", Order = 2 },
                new("strain", "hero", Amount: 1, Order: 3, Audience: "only:p1")
            ]
        };
        room.Log.Add(line);
        room.Log.Add(line with { Kind = null, Changes = [new("strain", "hero", Amount: 1, Order: 4)] });
        var original = StoryVisibility.Log(room, "p1", []);
        Assert.Equal(2, original.Count);
        Assert.Equal(line.Text, original[0].Text);
        Assert.Equal(3, original[0].Changes!.Length);
        Assert.Equal("rule", original[0].Changes![1].Reason);
        var restored = JsonSerializer.Deserialize<RoomState>(JsonSerializer.Serialize(room, Database.Json), Database.Json)!;
        foreach (var state in new[] { room, restored })
        foreach (var seat in new string?[] { "p2", null })
        {
            var result = Assert.Single(StoryVisibility.Log(state, seat, []));
            Assert.Equal("任务效果生效", result.Text);
            Assert.Null(result.Seat);
            Assert.Collection(result.Changes!,
                c => Assert.Equal(new LogChange("damage", "hero", Amount: 2, Order: 1), c),
                c => Assert.Equal(new LogChange("strain", "hero", Amount: 1, Order: 2), c));
        }
        restored.Seats["p1"] = new("甲");
        var undone = RoomService.RecordOperation(restored with { Seq = 1 }, "p1", "撤销", undoneSeq: 1);
        var replayed = RoomService.RecordOperation(undone, "p1", line.Text, audience: line.Audience,
            kind: line.Kind, changes: [.. line.Changes!, .. room.Log[1].Changes!]);
        foreach (var seat in new string?[] { "p2", null })
        {
            var entries = StoryVisibility.Log(replayed, seat, []);
            Assert.True(entries[0].Undone);
            Assert.False(entries[^1].Undone);
            Assert.Equal(entries[0].Changes, entries[^1].Changes);
        }

        room.Log.Insert(0, line with { Text = "触发剧情", Audience = null, Changes = null });
        var trigger = Assert.Single(StoryVisibility.Log(room, "p2", []));
        Assert.Equal("触发剧情", trigger.Text);
        Assert.Equal(2, trigger.Changes!.Length);
    }

    [Fact]
    public async Task HiddenDrawOnlyReportsThePublicCount()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var room = new RoomState("room", "code", "训练场", "skirmish", package, "supplies",
            DateTimeOffset.UnixEpoch, [], new(package.Maps[0], 1, "p1"));
        var board = room.Board;
        var deck = board.Zones.Single(z => z.Id == "p1-deck");
        var hand = board.Zones.Single(z => z.Id == "p1-hand");
        var card = new CardView("instance", "private", false, false);
        var draw = RuleBatchContext.CardChange(board, deck, hand, card, card, "only:p1", null)!;
        room.Log.Add(new(1, room.UpdatedAt, "p1", "秘密抽牌", false)
        {
            Audience = "only:p1", BatchId = "one",
            Changes = [draw with { Order = 1 }, draw with { Order = 2 }]
        });
        foreach (var seat in new string?[] { "p2", null })
        {
            var result = Assert.Single(StoryVisibility.Log(room, seat, []));
            Assert.Equal("效果生效", result.Text);
            Assert.Equal(new LogChange("cardMove", Amount: 2, Order: 1)
                { FromZoneId = deck.Id, ToZoneId = hand.Id }, Assert.Single(result.Changes!));
        }
    }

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
