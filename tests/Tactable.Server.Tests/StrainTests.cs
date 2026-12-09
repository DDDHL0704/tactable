using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StrainTests
{
    [Fact]
    public async Task CampaignHeroCanSpendOneSurgeToRecoverStrainWithoutAWeaponAbility()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
        unit["strain"] = 4;
        unit["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"]}""");
        unit["surges"] = new JsonArray();
        var strike = package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!;
        foreach (var face in strike["faces"]!.AsArray())
        {
            face!["accuracy"] = 0;
            face["surge"] = 2;
        }
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        await using var opponent = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "巡线员", token);
        await opponent.Join(roomId, "守卫", "p1", token);
        var figure = initial.Figures.First(item => item.Owner == "p2");
        var created = await opponent.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var target = created.Groups[^1].FigureIds[0];
        await hero.Apply(new { type = "figure.move", figureId = figure.Id, x = 1, y = 1, reason = "布置测试棋子" }, token);
        await opponent.Apply(new { type = "figure.move", figureId = target, x = 3, y = 1 }, token);
        await hero.Apply(new { type = "figure.strain", figureId = figure.Id, amount = 2, mode = "pay" }, token);
        await hero.Apply(new { type = "activation.start", groupId = figure.GroupId }, token);

        var attack = await hero.Apply(new
        {
            type = "attack.declare", attackerFigureId = figure.Id, target = new { kind = "figure", id = target }
        }, token);
        var choice = attack.Action.Choice!;
        Assert.Equal("surge", choice.Kind);
        var recovery = Assert.Single(choice.Options!, option => option.Label.Contains("恢复 1 点疲劳"));
        var settled = await hero.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = recovery.Id, attack.Seq,
            requestId = Guid.NewGuid().ToString()
        }, token);
        var roll = Assert.Single(settled.Rolls);
        Assert.True(roll.Applied);
        Assert.False(roll.Tally!.Hit);
        Assert.Equal(1, roll.Modifiers.SurgeSpent);
        Assert.Null(settled.Action.Choice);
        Assert.Equal(1, settled.Figures.Single(item => item.Id == figure.Id).Strain);
    }

    [Fact]
    public async Task CampaignStrainSeparatesPaymentSufferingAndRecoveryAndRestSpendsAnAction()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var definition = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
        definition["strain"] = 4;
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(roomId, "巡线员", token);
        var figure = view.Figures.First(item => item.Owner == "p2");
        var figureId = figure.Id;

        Assert.False((await hero.Do(new { type = "figure.rest", figureId }, token)).Ok);
        view = await Strain("pay", 3);
        Check(view, strain: 3, damage: 0);
        Assert.False((await hero.Do(new { type = "figure.strain", figureId, amount = 2, mode = "pay" }, token)).Ok);
        Assert.False((await hero.Do(new { type = "figure.strain", figureId, amount = -1, mode = "suffer" }, token)).Ok);

        view = await Strain("suffer", 3);
        Check(view, strain: 4, damage: 2);
        Assert.Contains(view.Log, entry => entry.Seq == view.Seq && entry.Text.Contains("承受 3 点疲劳，疲劳 3 → 4，伤害 0 → 2"));
        Check(await Strain("recover", 5), strain: 0, damage: 1);
        Check(await hero.Apply(new { type = "undo" }, token), strain: 4, damage: 2);

        await hero.Apply(new { type = "figure.adjust", figureId, strain = -2, damage = 1 }, token);
        await hero.Apply(new { type = "figure.move", figureId, x = 1, y = 1, reason = "布置测试棋子" }, token);
        view = await hero.Apply(new { type = "activation.start", groupId = figure.GroupId, figureId }, token);
        Assert.Equal(figureId, view.Activation?.FigureId);
        var otherHeroId = view.Figures.First(item => item.Owner == "p2" && item.GroupId != figure.GroupId).Id;
        Assert.False((await hero.Do(new { type = "figure.rest", figureId = otherHeroId }, token)).Ok);
        view = await hero.Apply(new { type = "figure.rest", figureId }, token);
        Check(view, strain: 0, damage: 1);
        Assert.Equal(1, view.Activation?.ActionsLeft);
        var undone = await hero.Apply(new { type = "undo" }, token);
        Check(undone, strain: 2, damage: 3);
        Assert.Equal(2, undone.Activation?.ActionsLeft);

        view = await hero.Apply(new { type = "group.create", unitDefId = figure.UnitDefId, owner = "p2" }, token);
        var ally = view.Figures[^1];
        view = await hero.Apply(new { type = "figure.strain", figureId = ally.Id, amount = 2, mode = "suffer" }, token);
        var hurtAlly = view.Figures.Single(item => item.Id == ally.Id);
        Assert.Equal(2, hurtAlly.Damage);
        Assert.Equal(0, hurtAlly.Strain);

        Task<TableView> Strain(string mode, int amount) =>
            hero.Apply(new { type = "figure.strain", figureId, amount, mode }, token);

        void Check(TableView table, int strain, int damage)
        {
            var current = table.Figures.Single(item => item.Id == figureId);
            Assert.Equal(strain, current.Strain);
            Assert.Equal(damage, current.Damage);
        }
    }
}
