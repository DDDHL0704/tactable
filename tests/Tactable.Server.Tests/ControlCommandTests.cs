using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class ControlCommandTests
{
    [Theory]
    [InlineData("claim", 2, 0)]
    [InlineData("claim-back", 1, 0)]
    [InlineData("token-back", 0, 0)]
    [InlineData("token", 1, 0)]
    [InlineData("tile", 0, 1)]
    [InlineData("map", 0, 1)]
    [InlineData("map-two", 0, 0)]
    [InlineData("map-adjacent", 0, 0)]
    [InlineData("map-token", 1, 0)]
    [InlineData("overlap", 0, 1)]
    [InlineData("two", 0, 0)]
    [InlineData("same", 0, 0)]
    [InlineData("hidden", 0, 0)]
    public async Task ControlLastsUntilRoundChangeAndCountsEachInstanceOnce(string mode, int extra, int points)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var tile = new StoryRegion("dock", "平台", null, [[1, 1], [2, 1], [2, 2]], null) { ControlTile = true };
        var other = new StoryRegion("exit", "出口", null, [[1, 1]], null);
        var script = new MissionScript(new("练习", null), [], [tile, other], null, null, [], [], null);
        var fromMap = mode.StartsWith("map", StringComparison.Ordinal);
        var claim = mode is "claim" or "claim-back" or "same" or "hidden";
        var publicBack = mode is "claim-back" or "token-back";
        var award = new EffectDef("award", 1, new("scenario", "supplies"), "triggered", [RuleTiming.RoundEnd],
            [JsonSerializer.Deserialize<EffectOp>("""{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""", Database.Json)!])
        {
            Conditions = new("regionControlled") { Ref = tile.Id, Value = JsonSerializer.SerializeToElement("p1") }
        };
        var command = new EffectDef("operate", 1, new("card", "p1-card-01"), "triggered", [RuleTiming.CommandCardPlay],
            [new(claim ? "claimTerminals" : "reduceOpponentControl")]) { Cost = new("action", 1) };
        var package = demo with
        {
            Id = "control-command",
            Maps = demo.Maps.Select(m => fromMap || mode == "overlap" ? m with
            {
                TileCells = new()
                {
                    ["dock"] = mode == "overlap" ? [[4, 1]] : tile.Cells,
                    ["near"] = [[1, 2]],
                    ["far"] = [[5, 1]],
                    ["exit"] = [[1, 3]]
                }
            } : m).ToArray(),
            Scenarios = demo.Scenarios.Select(s => s.Id == "supplies" && !fromMap ? s with { Script = script } : s).ToArray(),
            Tokens = [.. demo.Tokens, new("panel", "面板", null, null) { Kind = "terminal", TwoSided = publicBack },
                new("terminal", "终端", null, null)],
            Cards = demo.Cards.Select(c => c.Id != "p1-card-01" ? c : c with
            {
                CommandUser = new(null, null, null) { AdjacentTerminal = claim, AnyFigure = !claim }
            }).ToArray(),
            Effects = [command, award]
        };
        using var result = await StoryDataTests.Import(http, JsonSerializer.SerializeToNode(package, Database.Json)!.AsObject());
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        var actor = await Place(red, "p1", 1, 1);
        await Place(blue, "p2", 2, 1);
        if (mode is "two" or "map-two")
            await Place(blue, "p2", 2, 2);
        var panel = await red.Apply(new { type = "token.place", defId = "panel", x = 1, y = mode == "same" ? 1 : 2,
            faceUp = !publicBack && mode != "hidden" }, token);
        var panelId = panel.Tokens[^1].Id;
        await red.Apply(new { type = "token.place", defId = "terminal", x = 3, y = 1 }, token);
        await red.Apply(new { type = "token.place", defId = "terminal", x = 1, y = 2, faceUp = false }, token);
        await red.Apply(new { type = "card.add", defId = "p1-card-02", zoneId = "p1-deck", count = 5 }, token);
        await red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-hand" }, token);
        await red.Apply(new { type = "skirmish.setupComplete" }, token);
        var start = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var cardId = Assert.Single(start.Zones.Single(z => z.Id == "p1-hand").Cards).Id;
        var play = new { type = "card.playCommands", plays = new[] { new { cardId, figureId = actor.FigureIds[0] } } };
        var option = Assert.Single((await red.Commands(token)).Cards);
        if (mode is "same" or "hidden")
        {
            Assert.False(option.Playable);
            Assert.Equal("没有相邻的终端", option.Reason);
            Assert.Equal(option.Reason, (await red.Do(play, token)).Error);
            return;
        }
        Assert.Contains(actor.FigureIds[0], option.FigureIds);
        var played = await red.Apply(play, token);
        if (!claim)
        {
            var choice = played.Action.Choice!;
            var expected = new List<string> { "tile:dock", "token:" + panelId };
            if (fromMap || mode == "overlap")
                expected.Add("tile:near");
            Assert.Equal(expected.Order(), choice.Options!.Select(o => o.Id).Order());
            var tokenOption = Assert.Single(choice.Options!, o => o.Id == "token:" + panelId);
            Assert.EndsWith(mode == "same" ? "（第 2 行第 2 列）" : "（第 3 行第 2 列）", tokenOption.Label);
            var selected = mode switch
            {
                "tile" or "map" or "map-two" or "overlap" => "tile:dock",
                "map-adjacent" => "tile:near",
                _ => "token:" + panelId
            };
            played = await red.Apply(new { type = "choice.resolve", choiceId = choice.Id,
                optionId = selected, seq = played.Seq,
                requestId = Guid.NewGuid().ToString("N") }, token);
        }
        Assert.Equal(1, played.Activation!.ActionsLeft);
        await red.Apply(new { type = "activation.end" }, token);
        var end = await red.Apply(new { type = "round.end" }, token);
        Assert.Equal(points, end.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(4 - extra, end.Zones.Single(z => z.Id == "p1-deck").Count);
        var next = await blue.Apply(new { type = "round.end" }, token);
        Assert.Equal(points, next.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(3 - extra, next.Zones.Single(z => z.Id == "p1-deck").Count);
        await blue.Apply(new { type = "undo" }, token);
        await red.Apply(new { type = "undo" }, token);
        var replay = await red.Apply(new { type = "round.end" }, token);
        Assert.Equal(points, replay.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(4 - extra, replay.Zones.Single(z => z.Id == "p1-deck").Count);

        async Task<GroupView> Place(TableSession seat, string owner, int x, int y)
        {
            var created = await seat.Apply(new { type = "group.create", owner, unitDefId = $"{owner}-unit-3" }, token);
            var group = created.Groups[^1];
            await seat.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y }, token);
            return group;
        }
    }
}
