using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class MissionRuleTests
{
    private static EffectOp Decide(string prompt) => JsonSerializer.Deserialize<EffectOp>($$"""
        {"type":"choose","choiceId":"direction","chooseSeat":"mission","prompt":"{{prompt}}",
         "required":true,"source":["东","西"]}
        """, Database.Json)!;

    [Theory]
    [InlineData("campaign")]
    [InlineData("skirmish")]
    public async Task CommanderOrInitiativeHolderOrdersSimultaneousMissionRulesAndBreaksTies(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var campaign = mode == "campaign";
        EffectDef Rule(string id, string name) =>
            new(id, 1, new("scenario", "supplies"), "triggered",
                [campaign ? RuleTiming.RoundStatus : RuleTiming.RoundEnd], [Decide(name)])
            {
                OrderBy = "mission", NameZh = name,
                Conditions = new("round") { Round = campaign ? 1 : 2 }
            };
        var package = demo with { Id = "mission-order", Effects = [Rule("first", "补给方向"), Rule("second", "联络方向")] };
        using var result = await http.PutAsJsonAsync("/api/packages/mission-order", package, token);
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, mode, package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        var chooser = campaign ? red : blue;
        var actor = campaign ? blue : red;
        if (!campaign)
            Assert.Equal("p2", (await red.Apply(new { type = "round.end" }, token)).Initiative);

        var waiting = await actor.Apply(new { type = "round.end" }, token);
        Assert.Null(waiting.Action.Choice!.Options);
        var order = await chooser.View(v => v.Seq == waiting.Seq && v.Action.Choice?.Options is not null, token);
        Assert.Equal(2, order.Action.Choice!.OptionCount);
        var chosen = order.Action.Choice.Options!.Single(o => o.Label == "联络方向");
        var second = await Resolve(order, chosen.Id);
        Assert.Equal("联络方向", second.Action.Choice!.Prompt);
        var first = await Resolve(second, "东");
        Assert.Equal("补给方向", first.Action.Choice!.Prompt);
        var done = await Resolve(first, "西");
        Assert.Null(done.Action.Choice);
        Assert.Equal(campaign ? 1 : 3, done.Round);
        var undone = await actor.Apply(new { type = "undo" }, token);
        Assert.Equal(campaign ? 1 : 2, undone.Round);
        Assert.Equal("activation", undone.Phase);
        Assert.Equal("p2", undone.Initiative);

        async Task<TableView> Resolve(TableView view, string optionId)
        {
            var choice = view.Action.Choice!;
            var response = await chooser.Do(new { type = "choice.resolve", choiceId = choice.Id, optionId,
                seq = view.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
            Assert.True(response.Ok, response.Error);
            return await chooser.View(v => v.Seq == response.Seq && v.Action.Choice?.Id != choice.Id, token);
        }
    }

    [Theory]
    [InlineData(1, 4, false, 1)]
    [InlineData(1, 3, false, 0)]
    [InlineData(1, 3, true, 1)]
    [InlineData(0, 4, false, 0)]
    public async Task RegionControlUsesOverlappingFootprintsAndExcludesBlockedFigures(int redX, int blueX, bool blocked, int points)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var region = new StoryRegion("dock", "平台", null, [[2, 1], [3, 1]], null);
        var script = new MissionScript(new("练习", null), [], [region], null, null, [], [], null);
        var award = new EffectDef("award", 1, new("scenario", "supplies"), "triggered", [RuleTiming.RoundEnd],
            [JsonSerializer.Deserialize<EffectOp>("""{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""", Database.Json)!])
        {
            Conditions = new("regionControlled") { Ref = region.Id, Value = JsonSerializer.SerializeToElement("p1") }
        };
        var block = new EffectDef("blocked", 1, new("unit", "p2-unit-3"), "passive",
            [RuleTiming.ControlCheck], [new("blockControl")]);
        var package = demo with
        {
            Id = "region-control",
            Scenarios = demo.Scenarios.Select(s => s.Id == "supplies" ? s with { Script = script } : s).ToArray(),
            Effects = blocked ? [award, block] : [award]
        };
        // 场景区域随剧本一起从 ZIP 导入。公开编辑入口不写剧本。
        using var result = await StoryDataTests.Import(http, JsonSerializer.SerializeToNode(package, Database.Json)!.AsObject());
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        var group = await red.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-4" }, token);
        var large = Assert.Single(group.Figures);
        Assert.Equal(2, large.W);
        await red.Apply(new { type = "figure.move", figureId = large.Id, x = redX, y = 1 }, token);
        var other = await blue.Apply(new { type = "group.create", owner = "p2", unitDefId = "p2-unit-3" }, token);
        await blue.Apply(new { type = "figure.move", figureId = other.Figures[^1].Id, x = blueX, y = 1 }, token);
        var end = await blue.Apply(new { type = "round.end" }, token);
        Assert.Equal(points, end.Trackers.Single(t => t.Id == "vp-p1").Value);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undone.Trackers.Single(t => t.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData("private")]
    [InlineData("wrong-source")]
    [InlineData("wrong-chooser")]
    [InlineData("recursive")]
    public async Task ImportRejectsPrivateOrderingWrongSourcesAndCircularControl(string kind)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var mission = new EffectDef("rule", 1, new("scenario", "supplies"), "triggered",
            [RuleTiming.RoundEnd], [Decide("方向")]) { OrderBy = "mission" };
        var unit = new EffectSource("unit", "p1-unit-3");
        var effect = kind switch
        {
            "private" => mission with { Visibility = "owner" },
            "wrong-source" => mission with { Source = unit, Operations = [JsonSerializer.Deserialize<EffectOp>(
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""", Database.Json)!] },
            "wrong-chooser" => mission with { Source = unit, OrderBy = null },
            _ => new EffectDef("cycle", 1, unit, "passive", [RuleTiming.ControlCheck], [new("blockControl")])
            {
                Conditions = new("not") { Not = new("regionControlled")
                    { Ref = "dock", Value = JsonSerializer.SerializeToElement("p2") } }
            }
        };
        var package = demo with { Id = "invalid-order", Effects = [effect] };
        using var result = await http.PutAsJsonAsync("/api/packages/invalid-order", package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Contains(kind switch { "recursive" => "regionControlled", "wrong-chooser" => "chooseSeat", _ => "orderBy" },
            await result.Content.ReadAsStringAsync());
    }
}
