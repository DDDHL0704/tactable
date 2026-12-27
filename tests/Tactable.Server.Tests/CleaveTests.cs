using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class CleaveTests
{
    [Fact]
    public async Task RangedCleaveCanReachBeyondTheAttackAccuracy()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo", token))!;
        package["id"] = "cleave-range-test";
        var infantry = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        infantry["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"]}""");
        infantry["surges"] = JsonNode.Parse("""[{"cost":1,"cleave":2}]""");
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["defense"] = new JsonArray();
        package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!["faces"] =
            new JsonArray(Enumerable.Range(0, 6)
                .Select(_ => JsonNode.Parse("""{"damage":1,"surge":1,"accuracy":1}""")).ToArray());
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var room = await TableSession.Create(http, token, packageId: "cleave-range-test");
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "巡逻队", "p1", token);
        await opponent.Join(room, "运输队", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
        var distant = await Deploy(opponent, "p2-unit-1", "p2", 1, 4, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var spending = await player.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.Id, target = new { kind = "figure", id = target.Id }
        }, token);
        Assert.Equal("surge", spending.Action.Choice!.Kind);
        var choosing = await player.Apply(Choose(spending, "0"), token);

        Assert.Equal("attack.cleave", choosing.Action.Choice!.Kind);
        Assert.Contains(choosing.Action.Choice.Options!, option => option.Label.Contains(distant.Label));
        var settled = await player.Apply(Choose(choosing, "0"), token);
        Assert.Equal(2, settled.Figures.Single(figure => figure.Id == distant.Id).Damage);
    }

    [Theory]
    [InlineData("0", 2)]
    [InlineData("finish", 0)]
    public async Task AttackerCanChooseOrSkipItsOnlyCleaveTarget(string option, int expectedDamage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo", token))!;
        package["id"] = "cleave-test";
        var units = package["units"]!.AsArray();
        var infantry = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        infantry["attack"] = JsonNode.Parse("""{"type":"melee","dice":["strike"]}""");
        infantry["surges"] = JsonNode.Parse("""[{"cost":1,"cleave":2}]""");
        var guard = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
        guard["defense"] = JsonNode.Parse("[]");
        var strike = package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!;
        strike["faces"] = new JsonArray(Enumerable.Range(0, 6)
            .Select(_ => JsonNode.Parse("""{"damage":1,"surge":1}""")).ToArray());
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var room = await TableSession.Create(http, token, packageId: "cleave-test");
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "巡逻队", "p1", token);
        await opponent.Join(room, "运输队", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
        var secondary = await Deploy(opponent, "p2-unit-1", "p2", 1, 2, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var spending = await player.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.Id, target = new { kind = "figure", id = target.Id }
        }, token);
        Assert.Equal("surge", spending.Action.Choice!.Kind);
        var choosing = await player.Apply(Choose(spending, "0"), token);
        Assert.Equal("attack.cleave", choosing.Action.Choice!.Kind);
        Assert.Equal(new[] { "0", "finish" }, choosing.Action.Choice.Options!.Select(item => item.Id));

        var settled = await player.Apply(Choose(choosing, option), token);
        Assert.Null(settled.Action.Choice);
        Assert.Equal(1, settled.Figures.Single(figure => figure.Id == target.Id).Damage);
        Assert.Equal(expectedDamage, settled.Figures.Single(figure => figure.Id == secondary.Id).Damage);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    public async Task StackedTokenChoicesIdentifyTheVisibleInstance(bool cleave, int ordinal)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo", token))!;
        package["id"] = "stacked-targets";
        package["tokens"]!.AsArray().Add(JsonNode.Parse(
            """{"id":"relay","name":"中继器","color":"#334455","attackable":{"health":6}}"""));
        var units = package["units"]!.AsArray();
        var infantry = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        infantry["attack"] = JsonNode.Parse("""{"type":"melee","dice":["strike"]}""");
        infantry["surges"] = JsonNode.Parse("""[{"cost":1,"cleave":2}]""");
        units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!["defense"] = new JsonArray();
        package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!["faces"] =
            new JsonArray(Enumerable.Range(0, 6)
                .Select(_ => JsonNode.Parse("""{"damage":1,"surge":1}""")).ToArray());
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var room = await TableSession.Create(http, token, packageId: "stacked-targets");
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "巡逻队", "p1", token);
        await opponent.Join(room, "运输队", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var guard = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
        async Task<string> Place(int damage)
        {
            var placed = await player.Apply(new { type = "token.place", defId = "relay", x = 1, y = 2 }, token);
            var id = placed.Tokens[^1].Id;
            await player.Apply(new { type = "object.adjust", target = new { kind = "token", id }, damage }, token);
            return id;
        }
        var first = await Place(1);
        // 两枚之间夹一枚对方暗放的同名标记，不占序号，也不能让单枚出现序号。
        await opponent.Apply(new { type = "token.place", defId = "relay", x = 1, y = 2, faceUp = false }, token);
        var second = ordinal == 0 ? null : await Place(3);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var view = await player.Apply(new { type = "attack.declare", attackerFigureId = attacker.Id }, token);
        Assert.Equal("attack.target", view.Action.Choice!.Kind);
        if (cleave)
        {
            var primary = Assert.Single(view.Action.Choice.Options!, item => item.Label.Contains(guard.Label));
            view = await player.Apply(Choose(view, primary.Id), token);
            view = await player.Apply(Choose(view, "0"), token);
            Assert.Equal("attack.cleave", view.Action.Choice!.Kind);
        }

        var options = view.Action.Choice.Options!.Where(item => item.Label.StartsWith("中继器")).ToArray();
        if (second is null)
        {
            Assert.Equal("中继器（第 3 行第 2 列）", Assert.Single(options).Label);
            return;
        }
        Assert.Equal(new[] { "中继器（第 1 枚，剩余生命 5）（第 3 行第 2 列）",
            "中继器（第 2 枚，剩余生命 3）（第 3 行第 2 列）" }, options.Select(item => item.Label));
        view = await player.Apply(Choose(view, options[ordinal - 1].Id), token);
        if (!cleave)
            view = await player.Apply(Choose(view, "finish"), token);
        Assert.Null(view.Action.Choice);
        var damage = cleave ? 2 : 1;
        Assert.Equal(1 + (ordinal == 1 ? damage : 0), view.Tokens.Single(t => t.Id == first).Damage);
        Assert.Equal(3 + (ordinal == 2 ? damage : 0), view.Tokens.Single(t => t.Id == second).Damage);
    }

    private static object Choose(TableView view, string optionId) => new
    {
        type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, seq = view.Seq,
        requestId = Guid.NewGuid().ToString()
    };

    private static async Task<FigureView> Deploy(TableSession player, string unit, string seat,
        int x, int y, CancellationToken token)
    {
        var created = await player.Apply(new { type = "group.create", unitDefId = unit, owner = seat }, token);
        var id = created.Groups[^1].FigureIds[0];
        var placed = await player.Apply(new { type = "figure.move", figureId = id, x, y }, token);
        return placed.Figures.Single(figure => figure.Id == id);
    }
}
