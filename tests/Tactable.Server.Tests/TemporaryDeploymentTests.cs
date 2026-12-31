using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class TemporaryDeploymentTests
{
    [Fact]
    public async Task RoundStartMayDeployWithoutLinkButCannotDuplicateTheGroup()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"entry","name":"入口","cells":[[2,0]],"deployment":{"seat":"p1","active":true}}
            """));
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-2")!["figures"] = 1;
        package["effects"] = JsonNode.Parse("""
            [{"id":"round-support","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","visibility":"owner","timing":["round.start"],"operations":[
                {"type":"deployTemporaryUnit","unitDefId":"p1-unit-2","attackRestriction":"noneAllowed"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await officer.Join(room, "守卫", "p1", token);
        var first = Assert.Single(initial.Figures, f => f.UnitDefId == "p1-unit-2");
        Assert.Equal(2, first.X);
        Assert.Equal(0, first.Y);
        await officer.Apply(new { type = "round.end" }, token);
        var next = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(first.Id, Assert.Single(next.Figures, f => f.UnitDefId == "p1-unit-2").Id);
    }

    [Theory]
    [InlineData("linkedFigureOnly")]
    [InlineData("noneAllowed")]
    [InlineData(null)]
    public async Task TemporaryGroupUsesSelectedFigureAndLeavesOnDefeat(string? restriction)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["statusPlacementAnywhere"] = true;
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-2")!["figures"] = 1;
        package["effects"] = JsonNode.Parse("""
            [{"id":"support","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","visibility":"owner","timing":["round.end"],"operations":[
                {"type":"deployTemporaryUnit","unitDefId":"p1-unit-2","prompt":"选择关联棋子",
                 "linkTo":{"kind":"enemy","objectKind":"hero"}}]}]
            """);
        var op = package["effects"]![0]!["operations"]![0]!;
        if (restriction is not null)
            op["attackRestriction"] = restriction;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var ids = initial.Figures.Where(f => f.Owner == "p2").Select(f => f.Id).ToArray();
        for (var x = 0; x < 2; x++)
            await hero.Apply(new { type = "figure.move", figureId = ids[x], x, y = 0, reason = "演练就位" }, token);
        await officer.Apply(new { type = "round.end" }, token);
        var waiting = await officer.Apply(new { type = "round.statusDone" }, token);
        Task<TableView> Choose(TableView view, string id) => officer.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId = id,
            seq = view.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
        var observing = await hero.View(view => view.Seq == waiting.Seq && view.Action.Choice is not null, token);
        Assert.Equal(0, observing.Action.Choice!.OptionCount);
        var linking = await Choose(waiting, "cell:1:1");
        await using var watcher = new TableSession(app);
        Assert.Equal(0, (await watcher.Connect(room, "旁观", token)).Action.Choice!.OptionCount);
        Assert.Equal("选择关联棋子", linking.Action.Choice!.Prompt);
        Assert.DoesNotContain(linking.Groups, g => g.UnitDefId == "p1-unit-2");
        var deployed = await Choose(linking, ids[1]);
        var guest = Assert.Single(deployed.Figures, f => f.UnitDefId == "p1-unit-2");
        Assert.NotNull(guest.X);
        var firstAttack = await officer.Do(new
        {
            type = "attack.roll", attackerFigureId = guest.Id, targetFigureId = ids[0],
            attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>()
        }, token);
        Assert.Equal(restriction is null, firstAttack.Ok);
        var linkedAttack = await officer.Do(new
        {
            type = "attack.roll", attackerFigureId = guest.Id, targetFigureId = ids[1],
            attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>()
        }, token);
        Assert.Equal(restriction != "noneAllowed", linkedAttack.Ok);
        var other = await hero.Apply(new { type = "figure.adjust", figureId = ids[0], flags = new { wounded = true } }, token);
        Assert.NotNull(other.Figures.Single(f => f.Id == guest.Id).X);
        var gone = await hero.Apply(new { type = "figure.adjust", figureId = ids[1], flags = new { wounded = true } }, token);
        var removed = gone.Figures.Single(f => f.Id == guest.Id);
        Assert.Null(removed.X);
        Assert.False(removed.Defeated);
        var undo = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal(guest.X, undo.Figures.Single(f => f.Id == guest.Id).X);

        if (undo.Action.ActiveSeat == "p2")
            await hero.Apply(new { type = "activation.passTurn", seat = "p1", reason = "检查支援组" }, token);
        var active = await officer.Apply(new { type = "activation.start", groupId = guest.GroupId }, token);
        var targets = active.Action.Available.Where(item => item.Type == "attack" && item.Enabled)
            .SelectMany(item => item.TargetIds ?? []).ToArray();
        Assert.Equal(restriction is null, targets.Contains(ids[0]));
        Assert.Equal(restriction != "noneAllowed", targets.Contains(ids[1]));
        if (restriction is not null)
        {
            var rejected = await officer.Do(new
            {
                type = "attack.declare", attackerFigureId = guest.Id, target = new { kind = "figure", id = ids[0] }
            }, token);
            Assert.False(rejected.Ok);
            Assert.Contains("该棋子", rejected.Error);
        }
    }
}
