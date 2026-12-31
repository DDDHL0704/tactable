using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class InstanceMarkerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompanionCanShareAChosenHeroSpaceWithoutChangingOwner(bool withHeroes)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var companion = demo.Units.Single(unit => unit.Id == "p1-unit-1") with
        {
            Id = "practice-drone",
            Name = "练习无人机",
            Figures = 1
        };
        var deploy = Effect("deploy-companion", "unit", "p1-unit-1", RuleTiming.ActivationStart,
            """[{"type":"deployCompanion","unitDefId":"practice-drone","owner":{"kind":"self"},"placement":"heroSpace"}]""") with
        {
            Conditions = new("compare")
            {
                Ref = "source.figure", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "activation.figure" })
            }
        };
        const string packageId = "companion-hero-space";
        using var imported = await http.PutAsJsonAsync($"/api/packages/{packageId}",
            demo with { Id = packageId, Units = [.. demo.Units, companion], Effects = [deploy] }, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var room = await TableSession.Create(http, token, "campaign", packageId);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var host = await Place(red, "p1", 1, token);
        if (withHeroes)
        {
            var first = await Place(blue, "p2", 3, token, "p2-unit-3");
            await Place(blue, "p2", 4, token, "p2-unit-4");
            await blue.Apply(new { type = "activation.start", groupId = first.Id }, token);
            await blue.Apply(new { type = "activation.end" }, token);
        }
        var started = await red.Apply(new { type = "activation.start", groupId = host.Id }, token);
        Assert.DoesNotContain(started.Groups, group => group.IsCompanion);
        if (!withHeroes)
        {
            Assert.Null(started.Action.Choice);
            return;
        }

        var options = started.Action.Choice!.Options!;
        Assert.Equal(["cell:3:1", "cell:4:1", "cell:5:1"], options.Select(option => option.Id).Order());
        Assert.All(options, option => Assert.NotNull(option.Cell));
        var placed = await Resolve(red, started, "cell:5:1", token);
        var drone = Assert.Single(placed.Groups, group => group.CompanionOfFigureId == host.FigureIds[0]);
        Assert.Equal("p1", drone.Owner);
        var figure = Assert.Single(placed.Figures, item => item.GroupId == drone.Id);
        Assert.Equal((5, 1), (figure.X, figure.Y));
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(started.Action.Choice.Id, undo.Action.Choice?.Id);
        Assert.DoesNotContain(undo.Groups, group => group.IsCompanion);
        Assert.Contains(placed.Figures, item => item.Owner == "p2" && item.X == 4 && item.Y == 1 && item.W == 2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompanionSharesMovementDestinationsWithoutHidingRegularOccupants(bool enterEnemy)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var companion = demo.Units.Single(unit => unit.Id == "p1-unit-1") with
        {
            Id = "practice-drone",
            Name = "练习无人机",
            Figures = 1
        };
        var deploy = Effect("deploy-companion", "unit", "p1-unit-1", RuleTiming.ActivationStart,
            """[{"type":"deployCompanion","unitDefId":"practice-drone","owner":{"kind":"self"}}]""");
        var activate = Effect("activate-companion", "unit", "p1-unit-1", RuleTiming.ActivationStart,
            """[{"type":"insertCompanionActivation"}]""");
        const string packageId = "companion-movement-test";
        using var imported = await http.PutAsJsonAsync($"/api/packages/{packageId}",
            demo with { Id = packageId, Units = [.. demo.Units, companion], Effects = [deploy, activate] }, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var room = await TableSession.Create(http, token, packageId: packageId);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var host = await Place(red, "p1", 1, token);
        var enemy = await Place(blue, "p2", 3, token);
        var started = await red.Apply(new { type = "activation.start", groupId = host.Id }, token);
        var id = Assert.IsType<string>(started.Activation!.FigureId);
        var occupied = await blue.Invoke<ReachView>("QueryReach", [enemy.FigureIds[0], 4], token);
        Assert.Contains(occupied.Cells, cell => cell is { X: 1, Y: 1, CanEnd: false, Cost: 3 });
        Assert.NotEqual(host.FigureIds[0], id);
        var reach = await red.Invoke<ReachView>("QueryReach", [id, 4], token);
        Assert.Contains(reach.Cells, cell => cell is { X: 3, Y: 1, CanEnd: true, Cost: 3 });
        var points = (await red.Apply(new { type = "action.move" }, token)).Action.MovementPoints;
        int[] steps = enterEnemy ? [2, 3] : [2];
        var moved = await red.Apply(new
        {
            type = "figure.move", figureId = id, x = steps[^1], y = 1,
            path = steps.Select(x => new { x, y = 1 }).ToArray()
        }, token);
        Assert.Equal(points - (enterEnemy ? 3 : 1), moved.Action.MovementPoints);
        if (enterEnemy)
        {
            var undone = await red.Apply(new { type = "undo" }, token);
            Assert.Equal(1, undone.Figures.Single(f => f.Id == id).X);
            Assert.Equal(points, undone.Action.MovementPoints);
            return;
        }

        await red.Apply(new { type = "activation.end" }, token);
        await red.Apply(new { type = "activation.end" }, token);
        var enemyId = enemy.FigureIds[0];
        await blue.Apply(new { type = "activation.start", groupId = enemy.Id }, token);
        var reverse = await blue.Invoke<ReachView>("QueryReach", [enemyId, 4], token);
        Assert.Contains(reverse.Cells, cell => cell is { X: 2, Y: 1, CanEnd: true, Cost: 1 });
        Assert.Contains(reverse.Cells, cell => cell is { X: 1, Y: 1, CanEnd: false, Cost: 3 });
        var ready = await blue.Apply(new { type = "action.move" }, token);
        var shared = await blue.Apply(new
        {
            type = "figure.move", figureId = enemyId, x = 2, y = 1, path = new[] { new { x = 2, y = 1 } }
        }, token);
        Assert.Equal(ready.Action.MovementPoints - 1, shared.Action.MovementPoints);
        Assert.Equal(2, shared.Figures.Count(f => f.X == 2 && f.Y == 1));
    }

    [Theory]
    [InlineData(RuleTiming.ActivationStart, false)]
    [InlineData(RuleTiming.ActivationGroupEnd, false)]
    [InlineData(RuleTiming.ActivationStart, true)]
    [InlineData(RuleTiming.ActivationGroupEnd, true)]
    public async Task BoundCompanionCanTakeAFreeIndependentActivationAtEitherHostBoundary(string timing, bool sharedLimit)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var companion = demo.Units.Single(unit => unit.Id == "p1-unit-1") with
        {
            Id = "practice-drone",
            Name = "练习无人机",
            Figures = 1
        };
        var effects = new[]
        {
            Effect("deploy-companion", "unit", "p1-unit-1", RuleTiming.ActivationStart,
                """[{"type":"deployCompanion","unitDefId":"practice-drone","owner":{"kind":"self"}}]"""),
            Effect("insert-companion", "unit", "p1-unit-1", timing,
                """[{"type":"insertCompanionActivation"}]""")
        };
        if (sharedLimit)
        {
            const string insertOnce = """[{"type":"insertCompanionActivation","oncePerHostActivation":true}]""";
            effects = [effects[0],
                Effect("insert-companion-early", "unit", "p1-unit-1", RuleTiming.ActivationStart,
                    """[{"type":"insertCompanionActivation","oncePerHostActivation":true,"optional":true}]"""),
                Effect("insert-companion-late", "unit", "p1-unit-1", RuleTiming.ActivationGroupEnd, insertOnce)];
        }
        const string packageId = "companion-independent-activation-test";
        using var imported = await http.PutAsJsonAsync($"/api/packages/{packageId}",
            demo with { Id = packageId, Units = [.. demo.Units, companion], Effects = effects }, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var room = await TableSession.Create(http, token, packageId: packageId);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var hero = await Place(red, "p1", 1, token);
        var enemy = await Place(blue, "p2", 4, token);

        var started = await red.Apply(new { type = "activation.start", groupId = hero.Id }, token);
        var companionGroup = Assert.Single(started.Groups, group => group.CompanionOfFigureId == hero.FigureIds[0]);
        var companionId = Assert.Single(companionGroup.FigureIds);
        if (sharedLimit)
            started = await Resolve(red, started, timing == RuleTiming.ActivationStart ? "activate" : "@skip", token);
        if (timing == RuleTiming.ActivationGroupEnd)
        {
            Assert.Equal(hero.FigureIds[0], started.Activation!.FigureId);
            started = await red.Apply(new { type = "activation.end" }, token);
        }

        Assert.Equal(companionId, started.Activation!.FigureId);
        Assert.Equal(companionGroup.Id, started.Activation.GroupId);
        Assert.Equal(2, started.Activation.ActionsLeft);
        Assert.Equal(0, started.Groups.Single(group => group.Id == companionGroup.Id).ActivationTokens);

        var endedCompanion = await red.Apply(new { type = "activation.end" }, token);
        if (timing == RuleTiming.ActivationStart)
        {
            Assert.Equal(hero.FigureIds[0], endedCompanion.Activation!.FigureId);
            Assert.Equal(2, endedCompanion.Activation.ActionsLeft);
            if (sharedLimit)
            {
                var endedHost = await red.Apply(new { type = "activation.end" }, token);
                Assert.Null(endedHost.Activation);
                Assert.Contains(enemy.Id, Assert.Single(endedHost.Action.Available!, action => action.Type == "activation.start").TargetIds!);
            }
        }
        else
        {
            Assert.Null(endedCompanion.Activation);
            Assert.Contains(enemy.Id, Assert.Single(endedCompanion.Action.Available!, action => action.Type == "activation.start").TargetIds!);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task CompanionCanActivateAtAnotherFriendlyGroupsBoundary(bool activateEarly, bool publicCard)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var companion = demo.Units.Single(unit => unit.Id == "p1-unit-1") with
        {
            Id = "practice-drone", Name = "练习无人机", Figures = 1
        };
        const string cardDefId = "p1-card-01";
        var sourceKind = publicCard ? "card" : "unit";
        var sourceRef = publicCard ? cardDefId : "p1-unit-1";
        var hostScope = publicCard ? "friendly" : "otherFriendly";
        var effects = new[]
        {
            Effect("deploy-companion", "unit", "p1-unit-1", RuleTiming.ActivationStart,
                """[{"type":"deployCompanion","unitDefId":"practice-drone","owner":{"kind":"self"}}]"""),
            Effect("insert-companion-early", sourceKind, sourceRef, RuleTiming.ActivationStart,
                $$"""[{"type":"insertCompanionActivation","hostScope":"{{hostScope}}","unitDefId":"practice-drone","oncePerHostActivation":true,"optional":true}]"""),
            Effect("insert-companion-late", sourceKind, sourceRef, RuleTiming.ActivationGroupEnd,
                $$"""[{"type":"insertCompanionActivation","hostScope":"{{hostScope}}","unitDefId":"practice-drone","oncePerHostActivation":true}]""")
        };

        const string packageId = "companion-cross-group-test";
        using var imported = await http.PutAsJsonAsync($"/api/packages/{packageId}",
            demo with { Id = packageId, Units = [.. demo.Units, companion], Effects = effects }, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: packageId);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var owner = await Place(red, "p1", 1, token);
        var ally = await Place(red, "p1", 2, token, "p1-unit-3");
        var enemy = await Place(blue, "p2", 5, token);
        var started = await red.Apply(new { type = "activation.start", groupId = owner.Id }, token);
        Assert.Null(started.Action.Choice);
        var companionGroup = Assert.Single(started.Groups, group => group.CompanionOfFigureId == owner.FigureIds[0]);
        var endedOwner = await red.Apply(new { type = "activation.end" }, token);
        Assert.Null(endedOwner.Activation);

        if (publicCard)
        {
            var added = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = cardDefId }, token);
            var card = Assert.Single(added.Zones.Single(zone => zone.Id == "p1-hand").Cards);
            await red.Apply(new { type = "card.move", cardId = card.Id, toZoneId = "p1-play", faceUp = true }, token);
        }

        var enemyStarted = await blue.Apply(new { type = "activation.start", groupId = enemy.Id }, token);
        Assert.Null(enemyStarted.Action.Choice);
        Assert.Equal(enemy.Id, enemyStarted.Activation!.GroupId);
        var enemyEnded = await blue.Apply(new { type = "activation.end" }, token);
        Assert.Null(enemyEnded.Activation);

        var allyStarted = await red.Apply(new { type = "activation.start", groupId = ally.Id }, token);
        var resolved = await Resolve(red, allyStarted, activateEarly ? "activate" : "@skip", token);
        if (activateEarly)
        {
            Assert.Equal(companionGroup.Id, resolved.Activation!.GroupId);
            resolved = await red.Apply(new { type = "activation.end" }, token);
        }
        Assert.Equal(ally.Id, resolved.Activation!.GroupId);
        Assert.Equal(2, resolved.Activation.ActionsLeft);
        var endedAlly = await red.Apply(new { type = "activation.end" }, token);
        if (!activateEarly)
        {
            Assert.Equal(companionGroup.Id, endedAlly.Activation!.GroupId);
            endedAlly = await red.Apply(new { type = "activation.end" }, token);
        }
        Assert.Null(endedAlly.Activation);
    }

    [Fact]
    public async Task CompanionCanActivateBetweenFiguresAndResumeTheSelectedNextFigure()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var ownerUnit = demo.Units.Single(unit => unit.Id == "p1-unit-1") with { Figures = 1 };
        var companionUnit = ownerUnit with { Id = "practice-drone", Name = "练习无人机" };
        var hostUnit = ownerUnit with { Id = "practice-patrol", Name = "练习巡逻队", Figures = 2 };
        const string cardDefId = "p1-card-01";
        var effects = new[]
        {
            Effect("deploy-companion", "unit", ownerUnit.Id, RuleTiming.ActivationStart,
                """[{"type":"deployCompanion","unitDefId":"practice-drone","owner":{"kind":"self"}}]"""),
            Effect("companion-between-figures", "card", cardDefId, RuleTiming.ActivationEnd,
                """
                [{"type":"insertCompanionActivation","hostScope":"friendly","unitDefId":"practice-drone",
                  "oncePerHostActivation":true,"optional":true}]
                """)
        };
        const string packageId = "companion-figure-end-test";
        using var imported = await http.PutAsJsonAsync($"/api/packages/{packageId}", demo with
        {
            Id = packageId,
            Units = [.. demo.Units.Select(unit => unit.Id == ownerUnit.Id ? ownerUnit : unit), companionUnit, hostUnit],
            Effects = effects
        }, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: packageId);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var owner = await Place(red, "p1", 1, token);
        var host = await Place(red, "p1", 2, token, hostUnit.Id);
        var second = host.FigureIds[1];
        await red.Apply(new { type = "figure.move", figureId = second, x = 3, y = 1 }, token);
        var opponent = await Place(blue, "p2", 5, token);

        var started = await red.Apply(new { type = "activation.start", groupId = owner.Id }, token);
        var companion = Assert.Single(started.Groups, group => group.CompanionOfFigureId == owner.FigureIds[0]);
        await red.Apply(new { type = "activation.end" }, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = cardDefId }, token);
        await blue.Apply(new { type = "activation.start", groupId = opponent.Id }, token);
        await blue.Apply(new { type = "activation.end" }, token);

        await red.Apply(new { type = "activation.start", groupId = host.Id, figureId = host.FigureIds[0] }, token);
        await red.Apply(new { type = "action.move" }, token);
        var choice = await red.Apply(new { type = "activation.figure", figureId = second }, token);
        Assert.NotNull(choice.Action.Choice);
        var inserted = await Resolve(red, choice, "activate", token);
        Assert.Equal(companion.Id, inserted.Activation!.GroupId);
        var paused = Assert.Single(inserted.Action.Suspended!);
        Assert.Equal(host.Id, paused.GroupId);
        Assert.Equal("随行激活", paused.SourceLabel);
        await using var returning = new TableSession(app, red.PlayerId);
        var current = await returning.Connect(room, "红方", token);
        Assert.Equal(paused, Assert.Single(current.Action.Suspended!));
        var moved = await returning.Apply(new { type = "action.move" }, token);
        var resumed = await returning.Apply(new { type = "activation.end" }, token);
        Assert.Null(resumed.Action.Suspended);
        var resume = Assert.Single(resumed.Log.SelectMany(l => l.Changes ?? []),
            c => c.Event == "resume" && c.From?.GroupId == companion.Id && c.To?.GroupId == host.Id);
        Assert.Equal(moved.Activation!.ActionsLeft, resume.From!.ActionsLeft);
        Assert.Equal(moved.Action.MovementPoints, resume.From.MovementPoints);
        Assert.Equal(host.Id, resumed.Activation!.GroupId);
        Assert.Equal(second, resumed.Activation.FigureId);
        Assert.Equal(host.FigureIds[..1], resumed.Activation.DoneFigureIds);
        Assert.Equal(2, resumed.Activation.ActionsLeft);
        var finished = await returning.Apply(new { type = "activation.end" }, token);
        Assert.Null(finished.Action.Choice);
        Assert.Null(finished.Activation);
        Assert.True(finished.Groups.Single(group => group.Id == host.Id).Activated);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DifferentBoundCompanionsCanBothActivateAtTheSameHostBoundary(bool atStart)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var prototype = demo.Units.Single(unit => unit.Id == "p1-unit-1");
        var drone = prototype with { Id = "practice-drone", Name = "练习无人机", Figures = 1 };
        var rover = prototype with { Id = "practice-rover", Name = "练习漫游车", Figures = 1 };
        const string insert = """
            [{"type":"insertCompanionActivation","unitDefId":"practice-drone","oncePerHostActivation":true},
             {"type":"insertCompanionActivation","unitDefId":"practice-rover","oncePerHostActivation":true}]
            """;
        var effects = new List<EffectDef>
        {
            Effect("deploy", "unit", "p1-unit-1", RuleTiming.ActivationStart, """
                [{"type":"deployCompanion","unitDefId":"practice-drone","owner":{"kind":"self"}},
                 {"type":"deployCompanion","unitDefId":"practice-rover","owner":{"kind":"self"}},
                 {"type":"deployCompanion","unitDefId":"practice-drone","owner":{"kind":"self"}},
                 {"type":"changeMarker","markerId":"charge","delta":1,
                  "target":{"kind":"context","selector":"source.companion.practice-rover"}}]
                """) with
            {
                Conditions = new("compare")
                {
                    Ref = "activation.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" })
                }
            }
        };
        if (atStart)
            effects.Add(Effect("start-companions", "unit", "p1-unit-1", RuleTiming.ActivationStart, insert));
        effects.Add(Effect("end-companions", "unit", "p1-unit-1", RuleTiming.ActivationGroupEnd, insert));
        const string packageId = "two-companion-test";
        using var imported = await http.PutAsJsonAsync($"/api/packages/{packageId}",
            demo with { Id = packageId, Units = [.. demo.Units, drone, rover], Effects = [.. effects] }, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var room = await TableSession.Create(http, token, packageId: packageId);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var host = await Place(red, "p1", 1, token);
        var enemy = await Place(blue, "p2", 4, token);

        var started = await red.Apply(new { type = "activation.start", groupId = host.Id }, token);
        var companions = started.Groups.Where(group => group.CompanionOfFigureId == host.FigureIds[0]).ToArray();
        Assert.Equal(2, companions.Length);
        var droneGroup = Assert.Single(companions, group => group.UnitDefId == drone.Id);
        var roverGroup = Assert.Single(companions, group => group.UnitDefId == rover.Id);
        Assert.Equal(1, Assert.Single(started.Figures.Single(figure => figure.GroupId == roverGroup.Id).Markers!).Count);
        Assert.Empty(started.Figures.Single(figure => figure.GroupId == droneGroup.Id).Markers ?? []);
        var end = new { type = "activation.end" };
        var droneTurn = atStart ? started : await red.Apply(end, token);
        Assert.Equal(droneGroup.Id, droneTurn.Activation!.GroupId);
        var roverTurn = await red.Apply(end, token);
        Assert.Equal(roverGroup.Id, roverTurn.Activation!.GroupId);
        var after = await red.Apply(end, token);
        if (atStart)
        {
            Assert.Equal(host.FigureIds[0], after.Activation!.FigureId);
            Assert.Equal(2, after.Activation.ActionsLeft);
            after = await red.Apply(end, token);
        }
        Assert.Null(after.Activation);
        var next = await blue.Apply(new { type = "activation.start", groupId = enemy.Id }, token);
        Assert.Equal(enemy.Id, next.Activation!.GroupId);
    }

    [Fact]
    public async Task OwnerActivationDeploysAndTargetsItsBoundCompanion()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var companion = demo.Units.First(unit => unit.Id == "p1-unit-1") with
        {
            Id = "companion",
            Name = "同伴",
            Figures = 1
        };
        var effects = new[]
        {
            Effect("deploy", "unit", "p1-unit-1", RuleTiming.ActivationStart,
                """[{"type":"deployCompanion","unitDefId":"companion","owner":{"kind":"self"}}]"""),
            Effect("mark-companion", "unit", "p1-unit-1", RuleTiming.ActivationStart,
                """
                [
                  {"type":"changeMarker","markerId":"companion-charge","delta":1,"target":{"kind":"context","selector":"source.companion"}},
                  {"type":"insertAction","target":{"kind":"context","selector":"source.companion"},"actionKind":"move","points":1}
                ]
                """)
        };
        const string packageId = "companion-test";
        using var imported = await http.PutAsJsonAsync($"/api/packages/{packageId}",
            demo with { Id = packageId, Units = [.. demo.Units, companion], Effects = effects }, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: packageId);
        await using var owner = new TableSession(app);
        await using var opponent = new TableSession(app);
        await owner.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var heroGroup = await Place(owner, "p1", 1, token);
        await Place(opponent, "p2", 4, token);

        var active = await owner.Apply(new { type = "activation.start", groupId = heroGroup.Id }, token);
        var companionGroup = Assert.Single(active.Groups, group => group.CompanionOfFigureId == heroGroup.FigureIds[0]);
        var companionFigure = Assert.Single(active.Figures, figure => figure.GroupId == companionGroup.Id);
        Assert.Equal((1, 1), (companionFigure.X, companionFigure.Y));
        Assert.Equal(1, Assert.Single(companionFigure.Markers!).Count);
        Assert.Equal("action.inserted", active.Action.Choice!.Kind);
        var destination = active.Action.Choice.Options!.First(option => option.Id.StartsWith("cell:")).Id;
        var moved = await owner.Apply(new
        {
            type = "choice.resolve",
            choiceId = active.Action.Choice.Id,
            optionId = destination,
            seq = active.Seq,
            requestId = "companion-move"
        }, token);
        Assert.NotEqual((companionFigure.X, companionFigure.Y),
            (moved.Figures.Single(figure => figure.Id == companionFigure.Id).X,
                moved.Figures.Single(figure => figure.Id == companionFigure.Id).Y));
    }

    [Fact]
    public async Task SharedCompanionCanActFirstAndBorrowOnlyTheCurrentGroupsSurges()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var infantry = demo.Units.Single(unit => unit.Id == "p1-unit-1") with
        {
            Surges = [new(1, 0, 1, "步兵校准")]
        };
        var scout = demo.Units.Single(unit => unit.Id == "p1-unit-2") with
        {
            Surges = [new(1, 1, 0, "巡线员校准")]
        };
        var companion = infantry with { Id = "practice-drone", Name = "练习无人机", Figures = 1, Surges = [] };
        var defenderDef = demo.Units.Single(unit => unit.Id == "p2-unit-1") with { Health = 30 };
        var dice = demo.Dice.Select(die => die.Id == "strike"
            ? die with { Faces = [.. die.Faces.Select(face => face with { Surge = 3 })] } : die).ToArray();
        var ownActivation = new ConditionExpr("compare")
        {
            Ref = "source.figure", Operator = "eq",
            Value = JsonSerializer.SerializeToElement(new { @ref = "activation.figure" })
        };
        var effects = new[]
        {
            Effect("deploy", "unit", infantry.Id, RuleTiming.ActivationStart, """
                [{"type":"deployCompanion","unitDefId":"practice-drone","owner":{"kind":"self"},
                  "placement":"adjacent","sharedActivationWith":["p1-unit-1","p1-unit-2"]}]
                """) with { Conditions = ownActivation },
            Effect("reference", "unit", scout.Id, RuleTiming.ActivationStart, """
                [{"type":"changeMarker","markerId":"companion-charge","delta":1,
                  "target":{"kind":"context","selector":"source.companion"}}]
                """) with { Conditions = ownActivation },
            Effect("assist", "unit", scout.Id, RuleTiming.EffectActivate, """
                [{"type":"insertAction","target":{"kind":"context","selector":"source.companion"}}]
                """) with { Mode = "activated", Cost = new("action", 1), Conditions = ownActivation },
            Effect("surge", "unit", scout.Id, RuleTiming.AttackSurgeResolve, """
                [{"type":"changeMarker","markerId":"calibration","delta":1,"target":{"kind":"self"}}]
                """) with { Mode = "activated", Cost = new("surge", 1), NameZh = "现场校准" }
        };
        const string packageId = "shared-companion-test";
        using var imported = await http.PutAsJsonAsync($"/api/packages/{packageId}", demo with
        {
            Id = packageId, Effects = effects, Dice = dice,
            Units = [.. demo.Units.Where(unit => unit.Id != infantry.Id && unit.Id != scout.Id
                && unit.Id != defenderDef.Id), infantry, scout, defenderDef, companion]
        }, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var room = await TableSession.Create(http, token, packageId: packageId);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var first = await Place(red, "p1", 1, token);
        var second = await Place(red, "p1", 4, token, scout.Id);
        var third = await Place(red, "p1", 1, token, y: 2);
        var defender = await Place(blue, "p2", 3, token);

        var deploying = await red.Apply(new { type = "activation.start", groupId = first.Id }, token);
        Assert.Equal("effect", deploying.Action.Choice?.Kind);
        Assert.DoesNotContain(deploying.Action.Choice!.Options!, option => option.Id == "cell:1:1");
        var placed = await Resolve(red, deploying, "cell:2:1", token);
        var droneGroup = Assert.Single(placed.Groups, group => group.UnitDefId == companion.Id);
        var drone = Assert.Single(droneGroup.FigureIds);
        Assert.Null(placed.Activation!.CompanionFigureIds);
        Assert.Null(placed.Action.Choice);
        Assert.Equal((2, 1), placed.Figures.Where(figure => figure.Id == drone)
            .Select(figure => (figure.X, figure.Y)).Single());

        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = defender.Id }, token);
        await blue.Apply(new { type = "activation.end" }, token);
        var selecting = await red.Apply(new { type = "activation.start", groupId = second.Id }, token);
        Assert.Null(selecting.Activation!.FigureId);
        Assert.Equal(drone, Assert.Single(selecting.Activation.CompanionFigureIds!));
        Assert.Contains(drone, Assert.Single(selecting.Action.Available!, action => action.Type == "activation.figure").TargetIds!);

        var acting = await red.Apply(new { type = "activation.figure", figureId = drone }, token);
        Assert.Equal(second.Id, acting.Activation!.GroupId);
        Assert.Equal(drone, acting.Activation.FigureId);
        Assert.Equal(2, acting.Activation.ActionsLeft);
        var attack = await red.Apply(new { type = "attack.declare", attackerFigureId = drone,
            target = new { kind = "figure", id = defender.FigureIds[0] } }, token);
        Assert.Equal("surge", attack.Action.Choice?.Kind);
        Assert.Contains(attack.Action.Choice!.Options!, option => option.Label.Contains("巡线员校准"));
        Assert.DoesNotContain(attack.Action.Choice.Options!, option => option.Label.Contains("步兵校准"));
        var ability = Assert.Single(attack.Action.Choice.Options!, option => option.Label.Contains("现场校准"));
        var purchased = await Resolve(red, attack, ability.Id, token);
        Assert.Contains(purchased.Figures.Single(figure => figure.Id == drone).Markers!,
            marker => marker.Id == "calibration");
        if (purchased.Action.Choice?.Kind == "surge")
            await Resolve(red, purchased, "finish", token);

        var scoutActing = await red.Apply(new { type = "activation.figure", figureId = second.FigureIds[0] }, token);
        Assert.Equal(drone, Assert.Single(scoutActing.Activation!.DoneFigureIds));
        Assert.Contains(scoutActing.Figures.Single(figure => figure.Id == drone).Markers!,
            marker => marker.Id == "companion-charge");
        var assist = Assert.Single(scoutActing.Action.Available!, action => action.Type == "effect.activate");
        var inserting = await red.Apply(new { type = "effect.activate", effectId = assist.Id }, token);
        Assert.Equal("action.inserted", inserting.Action.Choice?.Kind);
        Assert.Contains(inserting.Action.Choice!.Options!, option => option.Id == "attack");
        Assert.Contains(inserting.Action.Choice.Options!, option => option.Id.StartsWith("cell:"));
        var skipped = await Resolve(red, inserting, "pass", token);
        Assert.Equal(1, skipped.Activation!.ActionsLeft);
        await red.Apply(new { type = "activation.end" }, token);
        var readyAgain = await red.Apply(new { type = "activation.start", groupId = third.Id, figureId = drone }, token);
        Assert.Equal(drone, readyAgain.Activation!.FigureId);
        Assert.Empty(readyAgain.Activation.DoneFigureIds);

        var replacing = await red.Apply(new { type = "activation.figure", figureId = third.FigureIds[0] }, token);
        Assert.Equal("effect", replacing.Action.Choice?.Kind);
        Assert.Contains(replacing.Figures, figure => figure.Id == drone && (figure.X, figure.Y) == (2, 1));
        Assert.Contains(replacing.Action.Choice!.Options!, option => option.Id == "cell:2:1");
        var replaced = await Resolve(red, replacing, "cell:2:1", token);
        var newGroup = Assert.Single(replaced.Groups, group => group.UnitDefId == companion.Id);
        Assert.Equal(third.FigureIds[0], newGroup.CompanionOfFigureId);
        Assert.DoesNotContain(replaced.Figures, figure => figure.Id == drone);
        var replacement = Assert.Single(replaced.Figures, figure => figure.GroupId == newGroup.Id);
        Assert.Equal((2, 1), (replacement.X, replacement.Y));
        Assert.Empty(replacement.Markers ?? []);
        Assert.DoesNotContain(replaced.Action.Available!, action => action.Type == "activation.figure"
            && action.TargetIds?.Contains(replacement.Id) == true);
    }

    [Fact]
    public async Task EffectsTransferReadAndPayFromSpecificInstancesAndUndoTogether()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token,
            Effect("issue", "card", "p1-card-01", RuleTiming.ActivationStart, """
                [
                  {"type":"changeMarker","markerId":"charge","label":"充能标记","delta":3,"target":{"kind":"self"}},
                  {"type":"transferMarker","markerId":"charge","amount":2,"target":{"kind":"self"},"destinationCard":"source.card"},
                  {"type":"readMarker","markerId":"charge","card":"source.card","storeAs":"charges"},
                  {"type":"damage","amount":{"ref":"charges"},"target":{"kind":"self"}}
                ]
                """),
            Effect("consume", "card", "p1-card-01", RuleTiming.EffectActivate, """
                [{"type":"changeMarker","markerId":"charge","delta":1,"target":{"kind":"self"}}]
                """) with
            {
                Mode = "activated",
                NameZh = "消耗充能",
                Cost = new("marker", 2) { Marker = new("charge", Card: "source.card") }
            });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-02" }, token);

        var view = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var figure = view.Figures.Single(figure => figure.Id == group.FigureIds[0]);
        var cards = view.Zones.Single(zone => zone.Id == "p1-play").Cards;
        Assert.Equal(new InstanceMarkerView("charge", "充能标记", 1), Assert.Single(figure.Markers!));
        Assert.Equal(2, figure.Damage);
        Assert.Equal(2, Assert.Single(cards.Single(card => card.DefId == "p1-card-01").Markers!).Count);
        Assert.Null(cards.Single(card => card.DefId == "p1-card-02").Markers);
        var option = Assert.Single(view.Action.Available, item => item.Type == "effect.activate");
        Assert.Equal("消耗充能", option.Label);
        var effectId = option.Id;

        var paid = await red.Apply(new { type = "effect.activate", effectId }, token);
        Assert.Equal(2, Assert.Single(paid.Figures.Single(figure => figure.Id == group.FigureIds[0]).Markers!).Count);
        Assert.All(paid.Zones.Single(zone => zone.Id == "p1-play").Cards, card => Assert.Null(card.Markers));
        Assert.DoesNotContain(paid.Action.Available, effect => effect.Id == effectId);
        Assert.Contains(paid.Log, entry => entry.Text.Contains("花费 2 枚充能标记"));
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(2, Assert.Single(undone.Zones.Single(zone => zone.Id == "p1-play").Cards
            .Single(card => card.DefId == "p1-card-01").Markers!).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeploymentGroupMarkerConditionTotalsDifferentPowerTypesAcrossOpenGroups(bool stockSecondGroup)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0]],"deployment":{"seat":"p1","active":true}}]
            """);
        var operations = JsonSerializer.Deserialize<EffectOp[]>("""
            [
              {"type":"choose","choiceId":"first","source":{"kind":"playerChoice",
                "objectKind":"deploymentGroup","deploymentState":"open"},"required":true,"prompt":"选择备战组"},
              {"type":"changeMarker","markerId":"power.damage","delta":1,
                "target":{"kind":"context","objectKind":"deploymentGroup","selector":"choice.first"}},
              {"type":"changeMarker","markerId":"supply","delta":4,
                "target":{"kind":"context","objectKind":"deploymentGroup","selector":"choice.first"}},
              {"type":"changeMarker","markerId":"power.block","delta":1,
                "target":{"kind":"playerChoice","objectKind":"deploymentGroup","deploymentState":"open",
                  "excludeRef":"choice.first"}},
              {"type":"if","condition":{"type":"markerCount","markerId":"power","operator":"gte","value":2,
                "target":{"kind":"playerChoice","objectKind":"deploymentGroup","deploymentState":"open","limit":1}},
                "then":[{"type":"changeMarker","markerId":"ready","delta":1,
                  "target":{"kind":"context","objectKind":"deploymentGroup","selector":"choice.first"}}]}
            ]
            """, Database.Json)!;
        if (!stockSecondGroup)
            operations = [.. operations[..3], operations[^1]];
        package["effects"] = JsonSerializer.SerializeToNode(new[]
        {
            new EffectDef("stock", 1, new("scenario", "supplies"), "triggered", [RuleTiming.RoundStatus], operations)
        }, Database.Json);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输员", token);
        await using var officer = new TableSession(app);
        await officer.Join(room, "指挥员", "p1", token);
        var create = new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" };
        var first = (await officer.Apply(create, token)).Groups[^1];
        var second = (await officer.Apply(create, token)).Groups[^1];
        var picking = await officer.Apply(new { type = "round.end" }, token);
        var settled = await Resolve(officer, picking, first.Id, token);
        if (settled.Action.Choice is not null)
            settled = await Resolve(officer, settled, second.Id, token);

        var firstMarkers = settled.Groups.Single(group => group.Id == first.Id).Markers!;
        Assert.Equal(1, firstMarkers.Single(marker => marker.Id == "power.damage").Count);
        Assert.Equal(stockSecondGroup, firstMarkers.Any(marker => marker.Id == "ready"));
        var secondMarkers = settled.Groups.Single(group => group.Id == second.Id).Markers ?? [];
        Assert.Equal(stockSecondGroup, secondMarkers.Any(marker => marker.Id == "power.block"));
    }

    [Fact]
    public async Task DeploymentGroupMarkersFollowTheSelectedInstanceThroughPlacementAndUndo()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0]],"deployment":{"seat":"p1","active":true}}]
            """);
        package["effects"] = JsonSerializer.SerializeToNode(new[]
        {
            Effect("stock", "scenario", "supplies", RuleTiming.RoundStatus, """
                [
                  {"type":"choose","choiceId":"group","source":{"kind":"playerChoice",
                    "objectKind":"deploymentGroup","deploymentState":"open"},"required":true,"prompt":"选择备战组"},
                  {"type":"changeMarker","markerId":"power.damage","delta":2,
                    "target":{"kind":"context","objectKind":"deploymentGroup","selector":"choice.group"}},
                  {"type":"changeMarker","markerId":"power.block","delta":1,
                    "target":{"kind":"context","objectKind":"deploymentGroup","selector":"choice.group"}}
                ]
                """),
            Effect("issue", "scenario", "supplies", RuleTiming.DeployAfter, """
                [
                  {"type":"readMarker","markerId":"power.damage","storeAs":"remaining",
                    "target":{"kind":"context","objectKind":"deploymentGroup","selector":"deploy.groupId"}},
                  {"type":"transferMarker","markerId":"power","amount":"all",
                    "target":{"kind":"context","objectKind":"deploymentGroup","selector":"deploy.groupId"},
                    "destination":{"kind":"playerChoice","objectKind":"figure","sameGroupAs":"deploy.groupId"}},
                  {"type":"changeMarker","markerId":"reserve","delta":{"ref":"remaining"},
                    "target":{"kind":"context","selector":"deploy.figure"}}
                ]
                """)
        }, Database.Json);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输员", token);
        await using var officer = new TableSession(app);
        await officer.Join(room, "指挥员", "p1", token);
        var create = new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" };
        var first = (await officer.Apply(create, token)).Groups[^1];
        var second = (await officer.Apply(create, token)).Groups[^1];
        var picking = await officer.Apply(new { type = "round.end" }, token);
        Assert.Equal(new[] { first.Id, second.Id }.Order(), picking.Action.Choice!.Options!.Select(item => item.Id).Order());
        Assert.Equal(2, picking.Action.Choice.Options!.Select(item => item.Label).Distinct().Count());
        var stocked = await Resolve(officer, picking, first.Id, token);
        Assert.Equal(3, stocked.Groups.Single(group => group.Id == first.Id).Markers!.Sum(marker => marker.Count));
        Assert.Null(stocked.Groups.Single(group => group.Id == second.Id).Markers);
        await officer.Apply(new { type = "tracker.set", trackerId = "threat", value = 8 }, token);

        var figureId = first.FigureIds[0];
        var choosingRecipient = await officer.Apply(new { type = "status.deploy", groupId = first.Id }, token);
        var transferring = await Resolve(officer, choosingRecipient, figureId, token);
        Assert.Equal(new[] { "power.damage", "power.block" }, transferring.Action.Choice!.Options!.Select(item => item.Id));
        var afterFirst = await Resolve(officer, transferring, "power.damage", token);
        Assert.Equal(2, afterFirst.Groups.Single(group => group.Id == first.Id).Markers!.Sum(marker => marker.Count));
        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, officer.PlayerId);
        var resumed = await restored.Connect(room, "指挥员", token);
        Assert.Equal(afterFirst.Action.Choice!.Id, resumed.Action.Choice!.Id);
        var choosingSecond = await Resolve(restored, resumed, figureId, token);
        var afterSecond = await Resolve(restored, choosingSecond, "power.damage", token);
        var keeping = await Resolve(restored, afterSecond, figureId, token);
        var placed = await Resolve(restored, keeping, "0", token);
        Assert.Null(placed.Action.Choice);
        var figure = placed.Figures.Single(item => item.Id == figureId);
        Assert.Equal(new[] { "power.block", "power.damage", "reserve" }, figure.Markers!.Select(marker => marker.Id));
        Assert.Equal(new[] { 1, 1, 2 }, figure.Markers!.Select(marker => marker.Count));
        Assert.Null(placed.Groups.Single(group => group.Id == first.Id).Markers);
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(3, undone.Groups.Single(group => group.Id == first.Id).Markers!.Sum(marker => marker.Count));
        Assert.Null(undone.Figures.Single(item => item.Id == figure.Id).Markers);
        Assert.Null(undone.Figures.Single(item => item.Id == figure.Id).X);
    }

    [Fact]
    public async Task DefeatedFigureSharesItsRemainingMarkersAcrossResponsesAndRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token,
            Effect("stock", "card", "p1-card-01", RuleTiming.ActivationStart, """
                [
                  {"type":"changeMarker","markerId":"power.damage","delta":1,"target":{"kind":"self"}},
                  {"type":"changeMarker","markerId":"power.block","delta":1,"target":{"kind":"self"}},
                  {"type":"changeMarker","markerId":"charge","delta":2,"target":{"kind":"self"}}
                ]
                """),
            Effect("pass-power", "card", "p1-card-01", RuleTiming.FigureDefeated, """
                [{"type":"transferMarker","markerId":"power","amount":"all",
                  "target":{"kind":"context","selector":"defeat.figure","relation":"self"},
                  "destination":{"kind":"playerChoice","relation":"ally","anchor":"defeat.origin","range":3}}]
                """) with
            {
                Conditions = new("markerCount") { Ref = "defeat.figure", MarkerId = "power.damage", Operator = "gte",
                    Value = JsonSerializer.SerializeToElement(1) }
            },
            Effect("read-remainder", "card", "p1-card-01", RuleTiming.FigureDefeated, """
                [
                  {"type":"readMarker","markerId":"charge","storeAs":"remaining",
                    "target":{"kind":"context","selector":"defeat.figure"}},
                  {"type":"transferMarker","markerId":"charge","amount":{"ref":"remaining"},
                    "target":{"kind":"context","selector":"defeat.figure"},"destinationCard":"source.card"}
                ]
                """) with
            {
                Conditions = new("markerCount") { Ref = "defeat.figure", MarkerId = "power.damage", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(0) }
            });
        await using var player = new TableSession(app);
        await player.Join(room, "指挥员", "p1", token);
        var group = await Place(player, "p1", 1, token);
        var defeatedId = group.FigureIds[0];
        var firstId = (await Place(player, "p1", 2, token)).FigureIds[0];
        var secondId = (await Place(player, "p1", 3, token)).FigureIds[0];
        await Place(player, "p1", 8, token);
        await player.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        await player.Apply(new { type = "activation.end" }, token);
        app.Services.GetRequiredService<RuleHooks>().Register(RuleTiming.RoundEnd, RuleHookScope.Mission, 0,
            "test.lethalDamage", (rules, _) => FigureDamage.ApplyDamage(rules, defeatedId, 8));

        var picking = await player.Apply(new { type = "round.end" }, token);
        Assert.True(picking.Figures.Single(figure => figure.Id == defeatedId).Defeated);
        Assert.Null(picking.Figures.Single(figure => figure.Id == defeatedId).Markers);
        Assert.Equal(new[] { firstId, secondId }.Order(), picking.Action.Choice!.Options!.Select(item => item.Id).Order());
        var selectingPower = await Resolve(player, picking, firstId, token);
        Assert.Equal(new[] { "power.damage", "power.block" }, selectingPower.Action.Choice!.Options!.Select(item => item.Id));
        var transferred = await Resolve(player, selectingPower, "power.damage", token);
        Assert.Equal("power.damage", Assert.Single(transferred.Figures.Single(figure => figure.Id == firstId).Markers!).Id);

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, player.PlayerId);
        var resumed = await restored.Connect(room, "指挥员", token);
        Assert.Equal(transferred.Action.Choice!.Id, resumed.Action.Choice!.Id);
        var finished = await Resolve(restored, resumed, secondId, token);
        Assert.Null(finished.Action.Choice);
        Assert.Equal("power.block", Assert.Single(finished.Figures.Single(figure => figure.Id == secondId).Markers!).Id);
        Assert.Null(finished.Figures.Single(figure => figure.Id == defeatedId).Markers);
        Assert.Equal(2, Assert.Single(Assert.Single(finished.Zones.Single(zone => zone.Id == "p1-play").Cards).Markers!).Count);

        var undone = await restored.Apply(new { type = "undo" }, token);
        var original = undone.Figures.Single(figure => figure.Id == defeatedId);
        Assert.False(original.Defeated);
        Assert.Equal(4, original.Markers!.Sum(marker => marker.Count));
        Assert.All(undone.Figures.Where(figure => figure.Id != defeatedId), figure => Assert.Null(figure.Markers));
        Assert.Null(Assert.Single(undone.Zones.Single(zone => zone.Id == "p1-play").Cards).Markers);
    }

    [Theory]
    [InlineData("p1", "p2")]
    [InlineData("p2", "p1")]
    public async Task AHiddenCardKeepsItsMarkersThroughMovementAndOmitsThemFromOpponentView(string seat, string otherSeat)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var defId = $"{seat}-card-01";
        var room = await Create(http, token, Effect("record", "card", defId, RuleTiming.CardDraw, """
            [{"type":"changeMarker","markerId":"record","label":"侦察标记","delta":1,"card":"source.card"}]
            """) with { NameZh = "秘密侦察" });
        await using var owner = new TableSession(app);
        await using var other = new TableSession(app);
        await owner.Join(room, "持有方", seat, token);
        await other.Join(room, "另一方", otherSeat, token);
        await owner.Apply(new { type = "card.add", zoneId = $"{seat}-deck", defId }, token);

        var drawn = await owner.Apply(new { type = "card.draw", fromZoneId = $"{seat}-deck", toZoneId = $"{seat}-hand", count = 1 }, token);
        var card = Assert.Single(drawn.Zones.Single(zone => zone.Id == $"{seat}-hand").Cards);
        Assert.Equal("record", Assert.Single(card.Markers!).Id);
        Assert.Contains(drawn.Log, entry => entry.Text.Contains("侦察标记"));
        Assert.Contains(drawn.Log, entry => entry.Text.Contains("秘密侦察"));
        var opponent = await other.View(view => view.Seq == drawn.Seq, token);
        Assert.All(opponent.Zones.Single(zone => zone.Id == $"{seat}-hand").Cards, card => Assert.Null(card.Markers));
        Assert.DoesNotContain(opponent.Log, entry => entry.Text.Contains("侦察标记") || entry.Text.Contains("秘密侦察"));

        var moved = await owner.Apply(new { type = "card.move", cardId = card.Id, toZoneId = $"{seat}-play", faceUp = true }, token);
        Assert.Equal(card.Markers, Assert.Single(moved.Zones.Single(zone => zone.Id == $"{seat}-play").Cards).Markers);
    }

    [Fact]
    public async Task AttackCanBorrowSurgeAbilityFromNearbyAllyAfterSpendingPower()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var donor = demo.Units.Single(unit => unit.Id == "p1-unit-2") with
        {
            Surges = [new(1, 3, 0, "校准打击")]
        };
        // 固定能命中的骰面，否则随机未命中或大防御会让借来的加伤也免问。
        var dice = demo.Dice.Select(die => die with
        {
            Faces = [.. die.Faces.Select(_ => die.Id == "strike"
                ? new DieFace(1, 2, 3, 0, 0, 0, null) : new DieFace(0, 0, 0, 0, 0, 0, null))]
        }).ToArray();
        var effects = new[]
        {
            Effect("grant-marker", "unit", "p1-unit-1", RuleTiming.ActivationStart,
                """[{"type":"changeMarker","markerId":"power.damage","delta":1,"target":{"kind":"self"}}]"""),
            Effect("borrow-surge", "unit", "p1-unit-1", RuleTiming.AttackPowerMarker,
                """[{"type":"addSurgeFromFigure","target":{"kind":"range","relation":"ally","objectKind":"figure","range":3,"anchor":"attack.powerMarker.figure"}}]""")
                with { Conditions = new("compare") { Ref = "attack.powerMarker.field", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement("damage") } }
        };
        const string packageId = "borrow-surge-test";
        using var imported = await http.PutAsJsonAsync($"/api/packages/{packageId}",
            demo with { Id = packageId, Effects = effects,
                Units = [.. demo.Units.Where(unit => unit.Id != donor.Id), donor], Dice = dice }, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: packageId);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, token);
        var donorFigure = (await Place(red, "p1", 4, token, "p1-unit-2")).FigureIds[0];
        var defender = (await Place(blue, "p2", 3, token)).FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = group.Id }, token);

        var pending = await red.Apply(new { type = "attack.declare", attackerFigureId = group.FigureIds[0],
            target = new { kind = "figure", id = defender } }, token);
        Assert.Equal("attack.powerMarker", pending.Action.Choice?.Kind);
        var selectingFigure = await Resolve(red, pending, "power.damage", token);
        Assert.Equal("effect", selectingFigure.Action.Choice?.Kind);
        Assert.Equal(donorFigure, Assert.Single(selectingFigure.Action.Choice!.Options!).Id);
        var selectingAbility = await Resolve(red, selectingFigure, donorFigure, token);
        Assert.Equal("effect", selectingAbility.Action.Choice?.Kind);
        Assert.Contains("校准打击", Assert.Single(selectingAbility.Action.Choice!.Options!).Label);
        var rolling = await Resolve(red, selectingAbility, "0", token);
        Assert.Equal("surge", rolling.Action.Choice?.Kind);
        Assert.Contains(rolling.Action.Choice!.Options!, option => option.Label.Contains("校准打击"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PowerLimitAndSpendingAskTheControllingSeatAndResumeWithoutDoubleSpending(bool spendDefense)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, Effect("prepare", "unit", "p1-unit-1", RuleTiming.ActivationStart, """
            [
              {"type":"changeMarker","markerId":"power.damage","delta":2,"target":{"kind":"self"}},
              {"type":"changeMarker","markerId":"power","delta":1,"target":{"kind":"self"}},
              {"type":"changeMarker","markerId":"power.block","delta":1,"target":{"kind":"enemy","objectKind":"figure"}}
            ]
            """));
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, token);
        var attacker = group.FigureIds[0];
        var defender = (await Place(blue, "p2", 2, token)).FigureIds[0];
        var grant = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var attackerLabel = grant.Figures.Single(figure => figure.Id == attacker).Label;
        var defenderLabel = grant.Figures.Single(figure => figure.Id == defender).Label;
        Assert.Equal("步兵 1", attackerLabel);
        Assert.Equal($"{attackerLabel}第1/1枚强化选哪种？", grant.Action.Choice?.Prompt);
        var keep = await Resolve(red, grant, "power.surge", token);
        Assert.Equal($"{attackerLabel}最多留2枚强化标记，留哪2枚？", keep.Action.Choice?.Prompt);
        var selected = Assert.Single(keep.Action.Choice!.Options!, option => option.Label == "保留伤害强化标记和电强化标记");
        var ready = await Resolve(red, keep, selected.Id, token);
        Assert.Contains(ready.Log, entry => entry.Text.Contains($"{attackerLabel}获得 1 枚自选强化标记，选了电强化标记。{attackerLabel}持有"));
        Assert.Equal(2, ready.Figures.Single(figure => figure.Id == attacker).Markers!.Sum(marker => marker.Count));

        var pending = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker, target = new { kind = "figure", id = defender }
        }, token);
        Assert.Equal("attack.powerMarker", pending.Action.Choice?.Kind);
        Assert.Equal($"{attackerLabel}正在攻击，要不要花1枚强化标记？", pending.Action.Choice?.Prompt);
        Assert.Empty(pending.Rolls);
        var defend = await Resolve(red, pending, "power.damage", token);
        Assert.Equal("p2", defend.Action.WaitingFor);
        Assert.Contains(defend.Log, entry => entry.Text.Contains($"{attackerLabel} 花费 1 枚伤害强化标记"));

        await using var restarted = new TactableApp(app.DataPath);
        await using var restoredBlue = new TableSession(restarted, blue.PlayerId);
        var resumed = await restoredBlue.Connect(room, "蓝方", token);
        Assert.Equal(defend.Seq, resumed.Seq);
        Assert.Equal("attack.powerMarker", resumed.Action.Choice?.Kind);
        Assert.Equal($"{defenderLabel}正在防守，要不要花1枚强化标记？", resumed.Action.Choice?.Prompt);
        await Resolve(restoredBlue, resumed, spendDefense ? "power.block" : "finish", token);
        await using var restoredRed = new TableSession(restarted, red.PlayerId);
        var resolved = await restoredRed.Connect(room, "红方", token);
        if (resolved.Action.Choice is { Kind: "surge" })
            resolved = await Resolve(restoredRed, resolved, "finish", token);
        Assert.Equal("power.surge", Assert.Single(resolved.Figures.Single(figure => figure.Id == attacker).Markers!).Id);
        var defenseMarkers = resolved.Figures.Single(figure => figure.Id == defender).Markers;
        if (spendDefense)
            Assert.Null(defenseMarkers);
        else
            Assert.Equal("power.block", Assert.Single(defenseMarkers!).Id);
        var roll = Assert.Single(resolved.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(1, roll.Modifiers.Damage);
        Assert.Equal(spendDefense ? 1 : 0, roll.Modifiers.Block);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task FixedPowerCanStopEvenWithOnlyOneRecipient(int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("support", "unit", "p1-unit-1", RuleTiming.ActivationStart, """
            [{"type":"distributePowerMarkers","amount":2,"powerId":"power.block","allowStop":true,
              "target":{"kind":"playerChoice","objectKind":"figure"}}]
            """);
        var room = await Create(http, token, effect);
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var source = await Place(player, "p1", 1, token);
        var figure = source.FigureIds[0];
        var view = await player.Apply(new { type = "activation.start", groupId = source.Id }, token);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(0, MarkerCount(view, figure));
            var options = view.Action.Choice!.Options!;
            Assert.Equal(2, options.Length);
            var stop = Assert.Single(options, option => option.Label == "停止分配");
            view = await Resolve(player, view, i == count ? stop.Id : figure, token);
            if (i == count)
                break;
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(count, MarkerCount(view, figure));
        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Equal(0, MarkerCount(undone, figure));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PowerDistributionUsesEachRecipientsDefenseDice(bool hasRecipients)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var extra = demo.Dice.Single(die => die.Id == "guard") with { Id = "shield" };
        var effect = Effect("support", "unit", "p1-unit-1", RuleTiming.ActivationStart, """
            [{"type":"distributePowerMarkers","amount":2,
              "powerByDefenseDie":{"guard":"power.block","shield":"power.evade"},
              "target":{"kind":"playerChoice","objectKind":"figure"}}]
            """) with { Cost = new("action", 0) { Optional = true } };
        var package = demo with
        {
            Id = "defense-markers", Dice = [.. demo.Dice, extra], Effects = [effect],
            Units = demo.Units.Select(unit => unit.Id switch
            {
                "p1-unit-1" => unit with { Defense = [] },
                "p1-unit-3" => unit with { Defense = ["guard", "shield"] },
                _ => unit
            }).ToArray()
        };
        using var response = await http.PutAsJsonAsync($"/api/packages/{package.Id}", package, token);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, "skirmish", package.Id);
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var source = await Place(player, "p1", 1, token);
        var start = new { type = "activation.start", groupId = source.Id };
        if (!hasRecipients)
        {
            var ready = await player.Apply(start, token);
            Assert.Null(ready.Action.Choice);
            Assert.Equal(source.Id, ready.Activation?.GroupId);
            return;
        }
        var single = (await Place(player, "p1", 2, token, "p1-unit-2")).FigureIds[0];
        var mixed = (await Place(player, "p1", 3, token, "p1-unit-3")).FigureIds[0];
        var offer = await player.Apply(start, token);
        var first = await Resolve(player, offer, "pay", token);
        Assert.Equal(new[] { single, mixed }.Order(), first.Action.Choice!.Options!.Select(item => item.Id).Order());
        var second = await Resolve(player, first, single, token);
        Assert.All(second.Figures, figure => Assert.Null(figure.Markers));
        var types = await Resolve(player, second, mixed, token);
        Assert.Equal(new[] { "power.block", "power.evade" }, types.Action.Choice!.Options!.Select(item => item.Id));
        var result = await Resolve(player, types, "power.block", token);
        Assert.Null(result.Action.Choice);
        foreach (var id in new[] { single, mixed })
        {
            Assert.Equal(1, MarkerCount(result, id));
            Assert.Equal("power.block", result.Figures.Single(figure => figure.Id == id).Markers![0].Id);
        }
    }

    [Fact]
    public async Task DistinctPowerDistributionCountsUsedHeroTokensAndResumesEachRecipientsRetention()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1],[3,1]]");
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"distribute","schemaVersion":1,"source":{"kind":"card","ref":"p1-card-01"},
              "mode":"triggered","timing":["activation.beforeStart"],"limits":{"perRound":1},
              "cost":{"type":"action","amount":0,"optional":true},
              "conditions":{"type":"all","all":[
                {"type":"compare","ref":"activation.seat","operator":"eq","value":{"ref":"source.seat"}},
                {"type":"compare","ref":"heroActivationsUsed.p2","operator":"gt","value":0}]},
              "operations":[
                {"type":"forEachTarget","limit":3,"target":{"kind":"playerChoice","objectKind":"figure","sameGroupAs":"activation.groupId"},
                 "operations":[{"type":"changeMarker","markerId":"power.damage","delta":2}]},
                {"type":"distributePowerMarkers","amount":{"ref":"heroActivationsUsed.p2"},
                 "target":{"kind":"playerChoice","objectKind":"figure","sameGroupAs":"activation.groupId"}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var heroes = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, heroes.PlayerId, token);
        var initial = await heroes.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var heroGroups = initial.Groups.Where(group => group.Owner == "p2").ToArray();
        Assert.Equal(2, heroGroups.Length);
        await heroes.Apply(new { type = "group.setActivationTokens", groupId = heroGroups[0].Id, tokens = 2 }, token);
        foreach (var group in new[] { heroGroups[0], heroGroups[0], heroGroups[1] })
            await heroes.Apply(new { type = "group.setActivated", groupId = group.Id, activated = true }, token);
        var allied = (await heroes.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token)).Groups[^1];
        await heroes.Apply(new { type = "group.setActivated", groupId = allied.Id, activated = true }, token);
        var other = await Place(officer, "p1", 4, token, "p1-unit-2");
        await officer.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);

        var guard = Assert.Single(initial.Groups, group => group.Owner == "p1");
        var first = guard.FigureIds[0];
        var second = guard.FigureIds[1];
        var start = new { type = "activation.start", groupId = guard.Id };
        var offer = await officer.Apply(start, token);
        var skipped = await Resolve(officer, offer, Assert.Single(offer.Action.Choice!.Options!, option => option.Id != "pay").Id, token);
        Assert.Equal(guard.Id, skipped.Activation?.GroupId);
        Assert.All(skipped.Figures, figure => Assert.Null(figure.Markers));
        await officer.Apply(new { type = "undo" }, token);

        offer = await officer.Apply(start, token);
        var recipient = await Resolve(officer, offer, "pay", token);
        Assert.Equal(guard.FigureIds.Order(), recipient.Action.Choice!.Options!.Select(option => option.Id).Order());
        var type = await Resolve(officer, recipient, first, token);
        recipient = await Resolve(officer, type, "power.surge", token);
        type = await Resolve(officer, recipient, second, token);
        Assert.DoesNotContain(type.Action.Choice!.Options!, option => option.Id == "power.surge");
        recipient = await Resolve(officer, type, "power.block", token);
        type = await Resolve(officer, recipient, first, token);
        Assert.Equal(["power.damage", "power.evade"], type.Action.Choice!.Options!.Select(option => option.Id));
        var retainFirst = await Resolve(officer, type, "power.evade", token);
        Assert.All(retainFirst.Figures.Where(figure => figure.GroupId == guard.Id),
            figure => Assert.Equal(2, Assert.Single(figure.Markers!).Count));

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, officer.PlayerId);
        var restoredChoice = await restored.Connect(room, "守卫", token);
        Assert.Equal(retainFirst.Action.Choice!.Id, restoredChoice.Action.Choice!.Id);
        var selected = Assert.Single(restoredChoice.Action.Choice.Options!,
            option => option.Label == "保留抗电强化标记和电强化标记");
        var retainSecond = await Resolve(restored, restoredChoice, selected.Id, token);
        Assert.NotEqual(retainFirst.Action.Choice.Prompt, retainSecond.Action.Choice!.Prompt);
        var retained = Assert.Single(retainSecond.Action.Choice.Options!, option => option.Label.Contains("格挡"));
        var complete = await Resolve(restored, retainSecond, retained.Id, token);
        Assert.Null(complete.Action.Choice);
        Assert.Equal(guard.Id, complete.Activation?.GroupId);
        Assert.Equal(["power.evade", "power.surge"], complete.Figures.Single(figure => figure.Id == first)
            .Markers!.Select(marker => marker.Id).Order());
        Assert.Equal(["power.block", "power.damage"], complete.Figures.Single(figure => figure.Id == second)
            .Markers!.Select(marker => marker.Id).Order());
        Assert.All(complete.Figures.Where(figure => figure.GroupId == other.Id), figure => Assert.Null(figure.Markers));
    }

    [Fact]
    public async Task AttackDeclarationOnlyOffersMarkedTargetEffectForTheExactFigure()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token,
            Effect("mark-target", "unit", "p1-unit-1", RuleTiming.ActivationStart, """
                [{"type":"changeMarker","markerId":"spotted","delta":1,"target":{"kind":"range","range":1,"relation":"enemy","objectKind":"figure"}}]
                """),
            Effect("bonus", "card", "p1-card-01", RuleTiming.AttackDeclare, """
                [{"type":"exhaust","card":"source.card"},{"type":"addDie","pool":"attack","die":"strike","count":1}]
                """) with
            {
                Mode = "activated",
                Conditions = new("markerCount")
                {
                    Ref = "attack.target", MarkerId = "spotted", Operator = "gte",
                    Value = JsonSerializer.SerializeToElement(1)
                }
            });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, token);
        var attacker = group.FigureIds[0];
        var defenders = await Place(blue, "p2", 2, token);
        var marked = defenders.FigureIds[0];
        var unmarked = defenders.FigureIds[1];
        await blue.Apply(new { type = "figure.move", figureId = unmarked, x = 3, y = 2 }, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);

        var ready = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Equal("spotted", Assert.Single(ready.Figures.Single(figure => figure.Id == marked).Markers!).Id);
        Assert.Null(ready.Figures.Single(figure => figure.Id == unmarked).Markers);
        Task<TableView> Declare(string targetId) => red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker, target = new { kind = "figure", id = targetId }
        }, token);

        var withoutBonus = await Declare(unmarked);
        Assert.NotEqual("effect", withoutBonus.Action.Choice?.Kind);
        if (withoutBonus.Action.Choice?.Kind == "surge")
            withoutBonus = await Resolve(red, withoutBonus, "finish", token);
        Assert.Equal(2, withoutBonus.Rolls.Single().Dice.Count(die => die.Pool == "attack"));
        Assert.False(Assert.Single(withoutBonus.Zones.Single(zone => zone.Id == "p1-play").Cards).Exhausted);
        await red.Apply(new { type = "undo" }, token);

        var pending = await Declare(marked);
        Assert.Equal("effect", pending.Action.Choice?.Kind);
        var withBonus = await Resolve(red, pending, "use", token);
        if (withBonus.Action.Choice?.Kind == "surge")
            withBonus = await Resolve(red, withBonus, "finish", token);
        Assert.Equal(3, withBonus.Rolls.Single().Dice.Count(die => die.Pool == "attack"));
        Assert.True(Assert.Single(withBonus.Zones.Single(zone => zone.Id == "p1-play").Cards).Exhausted);
    }

    [Fact]
    public async Task RaisedPowerLimitAppliesToOneFigureAndResumesWhenChoosingWhichMarkersToKeep()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token,
            Effect("raise-capacity", "unit", "p1-unit-1", RuleTiming.ActivationStart, """
                [
                  {"type":"modifyStat","stat":"powerLimit","delta":1,"target":{"kind":"self"},"duration":{"type":"task"}},
                  {"type":"changeMarker","markerId":"power.damage","delta":3,"target":{"kind":"self"}},
                  {"type":"changeMarker","markerId":"power.block","delta":3,"target":{"kind":"enemy","objectKind":"figure"}}
                ]
                """),
            Effect("transfer", "card", "p1-card-01", RuleTiming.EffectActivate, """
                [{"type":"transferMarker","markerId":"power.surge","amount":2,"card":"source.card","destination":{"kind":"self"}}]
                """) with
            {
                Mode = "activated",
                Conditions = new("markerCount")
                {
                    Card = "source.card", MarkerId = "power.surge", Operator = "gte",
                    Value = JsonSerializer.SerializeToElement(2)
                }
            },
            Effect("stock", "card", "p1-card-01", RuleTiming.ActivationStart, """
                [{"type":"changeMarker","markerId":"power.surge","delta":2,"card":"source.card"}]
                """));
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, token);
        var figureId = group.FigureIds[0];
        var enemy = (await Place(blue, "p2", 3, token)).FigureIds[0];
        await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        var ready = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Null(ready.Action.Choice);
        Assert.Equal(3, Assert.Single(ready.Figures.Single(figure => figure.Id == figureId).Markers!).Count);
        Assert.Equal(2, Assert.Single(ready.Figures.Single(figure => figure.Id == enemy).Markers!).Count);

        var option = Assert.Single(ready.Action.Available, action => action.Type == "effect.activate");
        var pending = await red.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        Assert.Contains("最多持有 3 枚", pending.Action.Choice?.Prompt);
        Assert.Equal(3, Assert.Single(pending.Figures.Single(figure => figure.Id == figureId).Markers!).Count);
        Assert.Equal(2, Assert.Single(Assert.Single(pending.Zones.Single(zone => zone.Id == "p1-play").Cards).Markers!).Count);

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, red.PlayerId);
        var resumed = await restored.Connect(room, "红方", token);
        Assert.Equal(pending.Action.Choice?.Id, resumed.Action.Choice?.Id);
        var settled = await Resolve(restored, resumed, "1", token);
        Assert.Null(settled.Action.Choice);
        var kept = settled.Figures.Single(figure => figure.Id == figureId).Markers!;
        Assert.Equal(1, kept.Single(marker => marker.Id == "power.damage").Count);
        Assert.Equal(2, kept.Single(marker => marker.Id == "power.surge").Count);
        Assert.Null(Assert.Single(settled.Zones.Single(zone => zone.Id == "p1-play").Cards).Markers);
        Assert.DoesNotContain(settled.Action.Available, action => action.Type == "effect.activate");

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(3, Assert.Single(undone.Figures.Single(figure => figure.Id == figureId).Markers!).Count);
        Assert.Equal(2, Assert.Single(Assert.Single(undone.Zones.Single(zone => zone.Id == "p1-play").Cards).Markers!).Count);
    }

    [Fact]
    public async Task RestWindowCanDistinguishFiguresOfTheSameUnit()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, "campaign",
            Effect("rest-gain", "unit", "p2-unit-1", RuleTiming.RestAfter, """
                [{"type":"changeMarker","markerId":"power.damage","delta":2,"target":{"kind":"self"}}]
                """) with
            {
                Conditions = new("compare")
                {
                    Ref = "rest.figure", Operator = "eq", Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" })
                }
            });
        await using var player = new TableSession(app);
        await player.Join(room, "蓝方", "p2", token);
        var group = await Place(player, "p2", 1, token);
        var resting = group.FigureIds[0];
        var other = group.FigureIds[1];
        await player.Apply(new { type = "figure.move", figureId = other, x = 2, y = 1 }, token);
        await player.Apply(new { type = "activation.start", groupId = group.Id, figureId = resting }, token);

        var settled = await player.Apply(new { type = "figure.rest", figureId = resting }, token);

        Assert.Equal(2, Assert.Single(settled.Figures.Single(figure => figure.Id == resting).Markers!).Count);
        Assert.Null(settled.Figures.Single(figure => figure.Id == other).Markers);
    }

    [Fact]
    public async Task RestAndDefeatWindowsKnowWhoIsActivating()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        EffectDef DuringOwnActivation(string id, string timing) => Effect(id, "unit", "p2-unit-1", timing, """
            [{"type":"changeMarker","markerId":"MARKER","delta":1,"target":{"kind":"self"}}]
            """.Replace("MARKER", id)) with
        {
            Conditions = new("compare")
            {
                Ref = "activation.figure", Operator = "eq", Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" })
            }
        };
        var strike = Effect("strike", "unit", "p2-unit-1", RuleTiming.EffectActivate, """
            [{"type":"forEachTarget","target":{"kind":"enemy","objectKind":"figure"},"limit":9,"operations":[
              {"type":"damage","amount":99,"target":{"kind":"context","selector":"iteration.target"}}]}]
            """) with { Mode = "activated" };
        var room = await Create(http, token, "campaign",
            DuringOwnActivation("rested", RuleTiming.RestAfter), DuringOwnActivation("scored", RuleTiming.FigureDefeated), strike);
        await using var player = new TableSession(app);
        await player.Join(room, "蓝方", "p2", token);
        var group = await Place(player, "p2", 1, token);
        var active = group.FigureIds[0];
        var other = group.FigureIds[1];
        await player.Apply(new { type = "figure.move", figureId = other, x = 2, y = 1 }, token);
        await Place(player, "p1", 5, token);
        static int Count(TableView view, string figureId, string marker) =>
            view.Figures.Single(figure => figure.Id == figureId).Markers?.FirstOrDefault(item => item.Id == marker)?.Count ?? 0;

        await player.Apply(new { type = "activation.start", groupId = group.Id, figureId = active }, token);
        var rested = await player.Apply(new { type = "figure.rest", figureId = active }, token);
        var effect = Assert.Single(rested.Action.Available, item => item.Type == "effect.activate");
        var defeated = await player.Apply(new { type = "effect.activate", effectId = effect.Id }, token);

        Assert.Equal(1, Count(rested, active, "rested"));
        Assert.Equal(0, Count(rested, other, "rested"));
        Assert.True(Count(defeated, active, "scored") > 0);
        Assert.Equal(0, Count(defeated, other, "scored"));
    }

    [Theory]
    [InlineData("p1", RuleTiming.AttackBeforePowerMarker)]
    [InlineData("p2", RuleTiming.AttackBeforePowerMarker)]
    [InlineData("p1", RuleTiming.AttackPowerMarker)]
    [InlineData("p2", RuleTiming.AttackPowerMarker)]
    public async Task DefenderMarkerWindowStillOffersAttackerFirst(string attackerSeat, string timing)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        EffectDef Response(string side) => Effect("response-" + side, "unit", side + "-unit-1", timing,
            """[{"type":"changeMarker","markerId":"paid","delta":1,"target":{"kind":"attacker"}}]""") with
        {
            NameZh = "观察防御", Mode = "activated",
            Conditions = new("compare") { Ref = "attack.powerMarker.role", Operator = "eq",
                Value = JsonSerializer.SerializeToElement("defender") }
        };
        var room = await Create(http, token,
            Effect("grant", "unit", attackerSeat + "-unit-1", RuleTiming.ActivationStart,
                """[{"type":"changeMarker","markerId":"power.block","delta":1,"target":{"kind":"enemy","objectKind":"figure"}}]"""),
            Response("p1"), Response("p2"));
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var first = await Place(red, "p1", 1, token);
        var second = await Place(blue, "p2", 2, token);
        var (attacker, defender, group, target) = attackerSeat == "p1"
            ? (red, blue, first, second) : (blue, red, second, first);
        if (attackerSeat == "p2")
        {
            await red.Apply(new { type = "activation.start", groupId = first.Id }, token);
            await red.Apply(new { type = "activation.end" }, token);
        }
        await attacker.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var pending = await attacker.Apply(new { type = "attack.declare", attackerFigureId = group.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] } }, token);
        if (timing == RuleTiming.AttackPowerMarker)
        {
            Assert.Equal(target.Owner, pending.Action.WaitingFor);
            var payment = await defender.View(v => v.Seq == pending.Seq && v.Action.Choice?.Options is not null, token);
            var paid = await Resolve(defender, payment, "power.block", token);
            Assert.Null(paid.Action.Choice?.Options);
            Assert.Equal(attackerSeat, paid.Action.WaitingFor);
            pending = await attacker.View(v => v.Seq == paid.Seq && v.Action.Choice?.Options is not null, token);
        }
        Assert.Equal("effect", pending.Action.Choice?.Kind);
        Assert.NotNull(pending.Action.Choice!.Options);
        var next = await Resolve(attacker, pending, "@skip", token);
        Assert.Equal(target.Owner, next.Action.WaitingFor);
        var response = await defender.View(v => v.Seq == next.Seq && v.Action.Choice?.Options is not null, token);
        Assert.Equal("effect", response.Action.Choice!.Kind);
        await Resolve(defender, response, "@skip", token);
    }

    [Fact]
    public async Task PowerMarkerPaymentRunsItsWindowAndExposesCumulativeValues()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token,
            Effect("grant", "unit", "p1-unit-1", RuleTiming.ActivationStart,
                "[{\"type\":\"changeMarker\",\"markerId\":\"power.damage\",\"delta\":1,\"target\":{\"kind\":\"self\"}}]"),
            Effect("add-defense", "unit", "p1-unit-1", RuleTiming.AttackDeclare,
                """[{"type":"addDie","pool":"defense","die":"aim","count":1}]"""),
            Effect("paid", "unit", "p1-unit-1", RuleTiming.AttackPowerMarker,
                "[{\"type\":\"changeMarker\",\"markerId\":\"paid\",\"delta\":1,\"target\":{\"kind\":\"self\"}}]"),
            Effect("remove-defense", "unit", "p1-unit-1", RuleTiming.AttackPowerMarker,
                """[{"type":"removeDie","pool":"defense","count":1,"choose":"required"}]""") with
            {
                Conditions = new ConditionExpr("compare")
                {
                    Ref = "attack.dicePool.defense", Operator = "eq", Value = JsonSerializer.SerializeToElement(2)
                }
            },
            Effect("after", "unit", "p1-unit-1", RuleTiming.AttackAfter,
                "[{\"type\":\"changeMarker\",\"markerId\":\"seen\",\"delta\":{\"ref\":\"attack.powerMarker.total\"},\"target\":{\"kind\":\"self\"}}]") with
            {
                Conditions = new ConditionExpr("compare") { Ref = "attack.powerMarker.total", Operator = "gte", Value = JsonSerializer.SerializeToElement(1) }
            });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, token);
        var defender = (await Place(blue, "p2", 3, token)).FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var attacker = group.FigureIds[0];
        var pending = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker,
            target = new { kind = "figure", id = defender }
        }, token);
        Assert.Equal("attack.powerMarker", pending.Action.Choice?.Kind);
        var paid = await Resolve(red, pending, "power.damage", token);
        Assert.Empty(paid.Rolls);
        var remove = Assert.IsType<ChoiceView>(paid.Action.Choice);
        Assert.Equal("effect", remove.Kind);
        Assert.Equal(new[] { "0", "1" }, remove.Options!.Select(option => option.Id));
        paid = await Resolve(red, paid, "1", token);
        while (paid.Action.Choice is { } choice)
        {
            var option = choice.Kind is "surge" or "attack.powerMarker" ? "finish" : choice.Options!.First().Id;
            paid = await Resolve(red, paid, option, token);
        }

        var figure = paid.Figures.Single(item => item.Id == attacker);
        Assert.Equal(1, figure.Markers!.Single(marker => marker.Id == "paid").Count);
        Assert.Equal(1, figure.Markers!.Single(marker => marker.Id == "seen").Count);
        var defense = Assert.Single(Assert.Single(paid.Rolls).Dice, die => die.Pool == "defense");
        Assert.Equal("guard", defense.DieId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AttackCanBorrowAndConvertPowerMarkers(bool defenseDonorInRange)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token,
            Effect("grant-surge", "unit", "p1-unit-2", RuleTiming.ActivationStart,
                """[{"type":"changeMarker","markerId":"power.surge","delta":1,"target":{"kind":"self"}}]"""),
            Effect("grant-block", "unit", "p2-unit-2", RuleTiming.ActivationStart,
                """
                [
                  {"type":"changeMarker","markerId":"power.block","delta":1,"target":{"kind":"self"}},
                  {"type":"changeMarker","markerId":"power.damage","delta":1,"target":{"kind":"self"}}
                ]
                """),
            Effect("borrow-offense", "unit", "p1-unit-1", RuleTiming.AttackBeforePowerMarker,
                """
                [
                  {"type":"allowPowerMarker","target":{"kind":"range","objectKind":"figure","range":1,"anchor":"attack.powerMarker.figure"}},
                  {"type":"convertPowerMarker","markerId":"power.surge","as":"power.damage"}
                ]
                """) with { Conditions = Compare("attack.powerMarker.role", "attacker") },
            Effect("borrow-defense", "card", "p2-card-01", RuleTiming.AttackBeforePowerMarker,
                """
                [
                  {"type":"allowPowerMarker","markerIds":["power.block","power.evade"],
                    "target":{"kind":"range","objectKind":"figure","range":1,"anchor":"attack.powerMarker.figure"}},
                  {"type":"exhaust","card":"self"}
                ]
                """) with { Mode = "activated", Conditions = Compare("attack.powerMarker.role", "defender") },
            Effect("receipt", "unit", "p1-unit-1", RuleTiming.AttackPowerMarker,
                """
                [
                  {"type":"changeMarker","markerId":"used","delta":1,
                    "target":{"kind":"context","selector":"attack.powerMarker.figure"}},
                  {"type":"changeMarker","markerId":"lent","delta":1,
                    "target":{"kind":"context","selector":"attack.powerMarker.source"}}
                ]
                """) with
            {
                Conditions = new ConditionExpr("any")
                {
                    Any =
                    [
                        new("all") { All = [Compare("attack.powerMarker.id", "power.surge"),
                            Compare("attack.powerMarker.field", "damage")] },
                        Compare("attack.powerMarker.id", "power.block")
                    ]
                }
            });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 2, token);
        var attacker = group.FigureIds[0];
        var near = (await Place(red, "p1", 1, token, "p1-unit-2")).FigureIds[0];
        var far = (await Place(red, "p1", 8, token, "p1-unit-2")).FigureIds[0];
        var defender = (await Place(blue, "p2", 3, token)).FigureIds[0];
        var defenseDonor = (await Place(blue, "p2", defenseDonorInRange ? 4 : 5, token, "p2-unit-2")).FigureIds[0];
        await blue.Apply(new { type = "card.add", zoneId = "p2-play", defId = "p2-card-01" }, token);
        await red.Apply(new { type = "activation.start", groupId = group.Id }, token);

        var pending = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker, target = new { kind = "figure", id = defender }
        }, token);
        Assert.Equal("attack.powerMarker", pending.Action.Choice?.Kind);
        var offers = pending.Action.Choice!.Options!;
        Assert.Equal(3, offers.Length);
        Assert.All(offers.Where(option => option.Id != "finish"),
            option => Assert.Contains("花掉巡线员", option.Label));
        var converted = Assert.Single(offers, option => option.Label.EndsWith("+1【伤害】"));
        await using var restarted = new TactableApp(app.DataPath);
        await using var restoredRed = new TableSession(restarted, red.PlayerId);
        await using var restoredBlue = new TableSession(restarted, blue.PlayerId);
        var resumed = await restoredRed.Connect(room, "红方", token);
        Assert.Equal(offers, resumed.Action.Choice!.Options);
        var settled = await Resolve(restoredRed, resumed, converted.Id, token);
        if (defenseDonorInRange)
        {
            Assert.Equal("p2", settled.Action.WaitingFor);
            Assert.Null(settled.Action.Choice!.Options);
            var response = await restoredBlue.Connect(room, "蓝方", token);
            Assert.Equal("effect", response.Action.Choice?.Kind);
            var defense = await Resolve(restoredBlue, response, "activate", token);
            Assert.Equal("attack.powerMarker", defense.Action.Choice?.Kind);
            var block = Assert.Single(defense.Action.Choice!.Options!, option => option.Id != "finish");
            Assert.Contains("花掉测绘员", block.Label);
            Assert.EndsWith("+1【格挡】", block.Label);
            var paid = await Resolve(restoredBlue, defense, block.Id, token);
            settled = await restoredRed.View(view => view.Seq == paid.Seq && view.Rolls.Count == 1, token);
        }
        if (settled.Action.Choice is { Kind: "surge" })
            settled = await Resolve(restoredRed, settled, "finish", token);

        var roll = Assert.Single(settled.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(1, roll.Modifiers.Damage);
        Assert.Equal(0, roll.Modifiers.Surge);
        Assert.Equal(defenseDonorInRange ? 1 : 0, roll.Modifiers.Block);
        Assert.Equal(1, Count(settled, attacker, "used"));
        Assert.Equal(1, Count(settled, near, "lent"));
        Assert.Equal(0, Count(settled, near, "power.surge"));
        Assert.Equal(1, Count(settled, far, "power.surge"));
        Assert.Equal(defenseDonorInRange ? 1 : 0, Count(settled, defender, "used"));
        Assert.Equal(defenseDonorInRange ? 1 : 0, Count(settled, defenseDonor, "lent"));
        Assert.Equal(defenseDonorInRange ? 0 : 1, Count(settled, defenseDonor, "power.block"));
        Assert.Equal(1, Count(settled, defenseDonor, "power.damage"));
        Assert.Equal(defenseDonorInRange, Assert.Single(settled.Zones.Single(zone => zone.Id == "p2-play").Cards).Exhausted);

        var undone = await restoredRed.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(1, Count(undone, near, "power.surge"));
        Assert.Equal(1, Count(undone, defenseDonor, "power.block"));
        Assert.Equal(0, Count(undone, attacker, "used"));
        Assert.False(Assert.Single(undone.Zones.Single(zone => zone.Id == "p2-play").Cards).Exhausted);

        static int Count(TableView view, string figureId, string markerId) =>
            InstanceMarkers.Count(view.Figures.Single(figure => figure.Id == figureId).Markers, markerId);

        static ConditionExpr Compare(string reference, string value) =>
            new("compare") { Ref = reference, Operator = "eq", Value = JsonSerializer.SerializeToElement(value) };
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    public async Task AttackMarkerBonusesResumePerPaymentAndUndoWithTheAttack(int defenseSpends, int attackSpends)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token,
            Effect("grant", "unit", "p1-unit-1", RuleTiming.ActivationStart, """
                [
                  {"type":"changeMarker","markerId":"charge","label":"充能标记","delta":3,"target":{"kind":"self"}},
                  {"type":"changeMarker","markerId":"charge","label":"充能标记","delta":2,
                    "target":{"kind":"enemy","objectKind":"figure"}}
                ]
                """),
            Effect("defend", "card", "p2-card-01", RuleTiming.DefenseResolve, """
                [{"type":"spendMarkerForRoll","markerId":"charge","figure":"attack.target","fields":["block","evade"]}]
                """) with { NameZh = "应急防护" },
            Effect("offense", "unit", "p1-unit-1", RuleTiming.AttackResolve, """
                [{"type":"spendMarkerForRoll","markerId":"charge","figure":"attack.attacker","fields":["damage"]}]
                """));
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, token);
        var attacker = group.FigureIds[0];
        var defender = (await Place(blue, "p2", 3, token)).FigureIds[0];
        await blue.Apply(new { type = "card.add", zoneId = "p2-play", defId = "p2-card-01" }, token);
        await red.Apply(new { type = "activation.start", groupId = group.Id }, token);

        var waiting = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker, target = new { kind = "figure", id = defender }
        }, token);
        while (waiting.Action.Choice is { Kind: "surge" })
            waiting = await Resolve(red, waiting, "finish", token);
        var redChoice = Assert.IsType<ChoiceView>(waiting.Action.Choice);
        Assert.Equal("p2", waiting.Action.WaitingFor);
        Assert.Null(redChoice.Options);
        var defending = await blue.View(view => view.Seq == waiting.Seq && view.Action.Choice?.Options is not null, token);
        var fullChoice = defending.Action.Choice!;
        Assert.Equal("effect", fullChoice.Kind);
        Assert.Equal(Assert.Single(defending.Rolls).Id, fullChoice.RollId);
        Assert.Equal(new[] { "block", "evade", "finish" }, fullChoice.Options!.Select(option => option.Id));
        Assert.Contains("应急防护", fullChoice.Prompt);
        if (defenseSpends > 0)
        {
            defending = await Resolve(blue, defending, "block", token);
            Assert.Equal(1, MarkerCount(defending, defender));
            Assert.Contains("剩余 1 枚", defending.Action.Choice!.Prompt);
        }

        await using var restarted = new TactableApp(app.DataPath);
        await using var restoredBlue = new TableSession(restarted, blue.PlayerId);
        var resumed = await restoredBlue.Connect(room, "蓝方", token);
        Assert.Equal(defending.Action.Choice!.Id, resumed.Action.Choice!.Id);
        await Resolve(restoredBlue, resumed, defenseSpends == 2 ? "evade" : "finish", token);

        await using var restoredRed = new TableSession(restarted, red.PlayerId);
        var current = await restoredRed.Connect(room, "红方", token);
        for (var paid = 0; paid < attackSpends; paid++)
        {
            Assert.Equal(new[] { "damage", "finish" }, current.Action.Choice!.Options!.Select(option => option.Id));
            current = await Resolve(restoredRed, current, "damage", token);
            Assert.Equal(2 - paid, MarkerCount(current, attacker));
        }
        if (attackSpends < 3)
            current = await Resolve(restoredRed, current, "finish", token);
        Assert.Null(current.Action.Choice);
        Assert.Equal(2 - defenseSpends, MarkerCount(current, defender));
        var roll = Assert.Single(current.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(defenseSpends > 0 ? 1 : 0, roll.Modifiers.Block);
        Assert.Equal(defenseSpends == 2 ? 1 : 0, roll.Modifiers.Evade);
        Assert.Equal(attackSpends, roll.Modifiers.Damage);
        Assert.Equal(defenseSpends + attackSpends, current.Log.Count(entry => entry.Text.Contains("花费 1 枚充能标记")));

        var undone = await restoredRed.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(3, MarkerCount(undone, attacker));
        Assert.Equal(2, MarkerCount(undone, defender));
        Assert.Equal(2, undone.Action.ActionsLeft);
    }

    [Theory]
    [InlineData(false, 3, 2)]
    [InlineData(true, 3, 0)]
    [InlineData(true, 0, 0)]
    [InlineData(true, 3, 3)]
    [InlineData(false, 40, 37)]
    public async Task MarkerPaymentStoresTheAmountAndCanBeUndone(bool onCard, int balance, int amount)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var holder = onCard ? "\"card\":\"source.card\"" : "\"target\":{\"kind\":\"self\"}";
        var room = await Create(http, token,
            Effect("pay", "card", "p1-card-01", RuleTiming.ActivationStart, $$$"""
                [
                  {"type":"changeMarker","markerId":"charge","label":"充能标记","delta":{{{balance}}},{{{holder}}}},
                  {"type":"spendMarker","markerId":"charge","storeAs":"paid",{{{holder}}}},
                  {"type":"changeMarker","markerId":"receipt","delta":{"ref":"paid"},"target":{"kind":"self"}}
                ]
                """));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);

        var waiting = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (balance == 0)
        {
            Assert.Null(waiting.Action.Choice);
        }
        else
        {
            Assert.Equal(balance, Count(waiting, "charge", onCard));
            if (balance == 40)
            {
                Assert.Contains(waiting.Action.Choice!.Options!, option => option.Id == "36" && option.Label == "36–38 枚");
                waiting = await Resolve(red, waiting, "36", token);
                Assert.Equal(balance, Count(waiting, "charge", onCard));
                Assert.Equal(new[] { "36", "37", "38" }, waiting.Action.Choice!.Options!.Select(option => option.Id));
            }
            else
                Assert.Equal(new[] { "0", "1", "2", "3" }, waiting.Action.Choice!.Options!.Select(option => option.Id));
        }

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, red.PlayerId);
        var current = await restored.Connect(room, "红方", token);
        Assert.Equal(waiting.Action.Choice?.Id, current.Action.Choice?.Id);
        if (current.Action.Choice is not null)
            current = await Resolve(restored, current, amount.ToString(System.Globalization.CultureInfo.InvariantCulture), token);
        Assert.Null(current.Action.Choice);
        Assert.Equal(balance - amount, Count(current, "charge", onCard));
        Assert.Equal(amount, Count(current, "receipt", onCard: false));
        Assert.Equal(amount > 0 ? 1 : 0, current.Log.Count(entry => entry.Text.Contains($"花费 {amount} 枚充能标记")));

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(0, Count(undone, "charge", onCard));
        Assert.Equal(0, Count(undone, "receipt", onCard: false));

        int Count(TableView view, string id, bool onCard)
        {
            var markers = onCard ? view.Zones.Single(zone => zone.Id == "p1-play").Cards.Single().Markers
                : view.Figures.Single(figure => figure.Id == group.FigureIds[0]).Markers;
            return markers?.SingleOrDefault(marker => marker.Id == id)?.Count ?? 0;
        }
    }

    [Fact]
    public async Task FigureMarkerDiscardReportsActualPaymentsAndRemovalsInTheSameBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token,
            Effect("prepare", "unit", "p1-unit-1", RuleTiming.ActivationStart, """
                [{"type":"changeMarker","markerId":"charge","delta":4,"target":{"kind":"self"}}]
                """),
            Effect("use-charges", "unit", "p1-unit-1", RuleTiming.EffectActivate, """
                [
                  {"type":"transferMarker","markerId":"charge","amount":1,"target":{"kind":"self"},
                   "destination":{"kind":"ally","limit":1}},
                  {"type":"changeMarker","markerId":"charge","delta":-5,"target":{"kind":"self"}},
                  {"type":"changeMarker","markerId":"charge","delta":-1,"target":{"kind":"self"}}
                ]
                """) with
            {
                Mode = "activated",
                Cost = new("marker", 1) { Marker = new("charge", Figure: "source.figure") }
            },
            Effect("collect-charges", "unit", "p1-unit-2", RuleTiming.FigureMarkerDiscarded, """
                [{"type":"changeMarker","markerId":"receipt","delta":{"ref":"marker.amount"},"target":{"kind":"self"}}]
                """) with
            {
                Conditions = new("all")
                {
                    All =
                    [
                        new("compare") { Ref = "marker.id", Operator = "eq", Value = JsonSerializer.SerializeToElement("charge") },
                        new("hasTargets") { Target = new("context") { Selector = "marker.figure", Relation = "ally" } }
                    ]
                }
            });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", 1, token);
        var observer = await Place(red, "p1", 3, token, "p1-unit-2");
        var ready = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var effectId = Assert.Single(ready.Action.Available, option => option.Type == "effect.activate").Id;

        var resolved = await red.Apply(new { type = "effect.activate", effectId }, token);

        Assert.Null(resolved.Figures.Single(figure => figure.Id == actor.FigureIds[0]).Markers);
        var received = resolved.Figures.Single(figure => figure.Id == observer.FigureIds[0]).Markers!;
        Assert.Equal(1, Assert.Single(received, marker => marker.Id == "charge").Count);
        Assert.Equal(3, Assert.Single(received, marker => marker.Id == "receipt").Count);
        Assert.Equal(2, resolved.Log.Count(entry => entry.Text.Contains("生效") && entry.Text.Contains("collect-charges")));

        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(4, MarkerCount(undone, actor.FigureIds[0]));
        Assert.Null(undone.Figures.Single(figure => figure.Id == observer.FigureIds[0]).Markers);
    }

    [Fact]
    public async Task SharedCardAbilityChargesAndTracksEachActivatingFigure()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var room = await Create(http, token,
            Effect("prepare", "unit", "p1-unit-1", RuleTiming.ActivationStart, """
                [{"type":"changeMarker","markerId":"charge","delta":2,"target":{"kind":"self"}}]
                """) with
            {
                Conditions = new("compare")
                {
                    Ref = "source.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "activation.figure" })
                }
            },
            Effect("use-charge", "card", card, RuleTiming.EffectActivate, """
                [{"type":"changeMarker","markerId":"receipt","delta":1,"card":"source.card"}]
                """) with
            {
                Mode = "activated",
                Source = new("card", card) { GrantTo = new("ally") },
                Limits = new(PerActivation: 1),
                Cost = new("marker", 1) { Marker = new("charge", Figure: "source.figure"), Damage = 1 }
            });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, token);
        var first = group.FigureIds[0];
        var second = group.FigureIds[1];
        await red.Apply(new { type = "figure.move", figureId = second, x = 2, y = 1 }, token);
        var added = await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = card }, token);
        var cardId = Assert.Single(added.Zones.Single(zone => zone.Id == "p1-play").Cards).Id;
        var ready = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);

        var firstEffect = Assert.Single(ready.Action.Available, item => item.Type == "effect.activate");
        var used = await red.Apply(new { type = "effect.activate", effectId = firstEffect.Id }, token);
        Assert.Equal(1, MarkerCount(used, first));
        Assert.Equal(1, used.Figures.Single(figure => figure.Id == first).Damage);
        Assert.DoesNotContain(used.Action.Available, item => item.Type == "effect.activate");

        var next = await red.Apply(new { type = "activation.figure", figureId = second }, token);
        var secondEffect = Assert.Single(next.Action.Available, item => item.Type == "effect.activate");
        Assert.NotEqual(firstEffect.Id, secondEffect.Id);
        var both = await red.Apply(new { type = "effect.activate", effectId = secondEffect.Id }, token);
        Assert.Equal(1, MarkerCount(both, second));
        Assert.Equal(1, both.Figures.Single(figure => figure.Id == second).Damage);
        var source = both.Zones.Single(zone => zone.Id == "p1-play").Cards.Single(item => item.Id == cardId);
        Assert.Equal(2, Assert.Single(source.Markers!).Count);
    }

    [Fact]
    public async Task CardOwnerCanInterruptAnotherSeatWithoutTakingItsActivation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var interrupt = Effect("support", "card", card, RuleTiming.EffectActivate, """
            [{"type":"chooseTargets","target":{"kind":"playerChoice","objectKind":"figure","seat":"p1"},
              "maxCount":3,"storeAs":"units","prompt":"选择队员"},
             {"type":"forEachTarget","target":{"kind":"context","selector":"units"},"order":"selection","limit":3,
              "operations":[{"type":"insertAction","target":{"kind":"context","selector":"iteration.target"},"actionKind":"move"}]}]
            """) with
        {
            Mode = "activated", Cost = new() { ExhaustForTask = true },
            Source = new("card", card) { DuringAnyActivation = true }
        };
        var room = await Create(http, token, interrupt, interrupt with { Id = "normal", Source = new("card", card) });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var own = await Place(red, "p1", 1, token);
        var other = await Place(blue, "p2", 4, token, "p2-unit-3");
        var table = await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = card }, token);
        var normal = Assert.Single(table.Action.Available, o => o.Type == "effect.activate");
        var turn = await red.Apply(new { type = "activation.start", groupId = own.Id }, token);
        Assert.Equal(2, turn.Action.Available.Count(o => o.Type == "effect.activate"));
        await red.Apply(new { type = "activation.end" }, token);
        var active = await blue.Apply(new { type = "activation.start", groupId = other.Id }, token);
        Assert.DoesNotContain(active.Action.Available, o => o.Type == "effect.activate");
        var owner = await red.View(view => view.Seq == active.Seq, token);
        var option = Assert.Single(owner.Action.Available, o => o.Type == "effect.activate");
        Assert.NotEqual(normal.Id, option.Id);
        Assert.False((await red.Do(new { type = "effect.activate", effectId = normal.Id }, token)).Ok);
        Assert.False((await blue.Do(new { type = "effect.activate", effectId = option.Id }, token)).Ok);
        var pending = await red.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        var move = await red.Apply(new
        {
            type = "choice.resolve", choiceId = pending.Action.Choice!.Id, optionId = own.FigureIds[0],
            seq = pending.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
        Assert.Equal("action.inserted", move.Action.Choice!.Kind);
        var cell = move.Action.Choice.Options!.First(o => o.Id.StartsWith("cell:", StringComparison.Ordinal));
        var done = await red.Apply(new
        {
            type = "choice.resolve", choiceId = move.Action.Choice.Id, optionId = cell.Id,
            seq = move.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
        Assert.Null(done.Action.Choice);
        Assert.DoesNotContain(done.Action.Available, o => o.Type == "effect.activate");
        var resumed = await blue.View(view => view.Seq == done.Seq, token);
        Assert.Equal(active.Activation, resumed.Activation);
        Assert.Equal(active.Action.ActionsLeft, resumed.Action.ActionsLeft);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Contains(undone.Action.Available, o => o.Id == option.Id);
        Assert.Equal(1, undone.Figures.Single(f => f.Id == own.FigureIds[0]).X);
    }

    [Theory]
    [InlineData(true, "p1-play", true)]
    [InlineData(false, "p1-play", false)]
    [InlineData(true, "p1-hand", false)]
    public async Task PublicCardCanGrantAnotherSeatsActivatingFigureAnAbility(bool allowBothSeats, string zone, bool offered)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var room = await Create(http, token,
            Effect("receive-charge", "unit", "p2-unit-3", RuleTiming.ActivationStart, """
                [{"type":"changeMarker","markerId":"charge","delta":2,"target":{"kind":"self"}}]
                """) with
            {
                Conditions = JsonSerializer.Deserialize<ConditionExpr>(
                    """{"type":"compare","ref":"activation.seat","operator":"eq","value":"p2"}""", Database.Json)
            },
            Effect("release-charge", "card", card, RuleTiming.EffectActivate, """
                [{"type":"changeMarker","markerId":"receipt","delta":1,"card":"source.card"}]
                """) with
            {
                Mode = "activated",
                Source = new("card", card) { GrantTo = new("playerChoice"), GrantToAnySeat = allowBothSeats },
                Limits = new(PerActivation: 1),
                Cost = new("marker", 1) { Marker = new("charge", Figure: "source.figure"), Damage = 1 }
            });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var redGroup = await Place(red, "p1", 1, token);
        var blueGroup = await Place(blue, "p2", 3, token, "p2-unit-3");
        await red.Apply(new { type = "card.add", zoneId = zone, defId = card }, token);
        await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
        await red.Apply(new { type = "activation.end" }, token);
        var ready = await blue.Apply(new { type = "activation.start", groupId = blueGroup.Id }, token);
        var actor = blueGroup.FigureIds[0];
        Assert.Equal(2, MarkerCount(ready, actor));
        if (!offered)
        {
            Assert.DoesNotContain(ready.Action.Available, item => item.Type == "effect.activate");
            return;
        }

        var option = Assert.Single(ready.Action.Available, item => item.Type == "effect.activate");
        var opponent = await red.View(table => table.Seq == ready.Seq, token);
        Assert.DoesNotContain(opponent.Action.Available, item => item.Type == "effect.activate");
        var used = await blue.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        Assert.Equal(1, MarkerCount(used, actor));
        Assert.Equal(1, used.Figures.Single(figure => figure.Id == actor).Damage);
        Assert.Equal(0, used.Figures.Single(figure => figure.Id == redGroup.FigureIds[0]).Damage);
        Assert.Equal("receipt", Assert.Single(Assert.Single(used.Zones.Single(item => item.Id == zone).Cards).Markers!).Id);
        Assert.DoesNotContain(used.Action.Available, item => item.Type == "effect.activate");
    }

    [Fact]
    public async Task SharedMoveResponsePaysAndAddsPointsBeforeTakingAStep()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var room = await Create(http, token, "campaign",
            Effect("prepare", "unit", "p1-unit-1", RuleTiming.ActivationStart, """
                [{"type":"changeMarker","markerId":"charge","delta":1,"target":{"kind":"self"}}]
                """),
            Effect("boost-move", "card", card, RuleTiming.MoveAction, """
                [{"type":"extraMovement","points":2,"target":{"kind":"self"}}]
                """) with
            {
                Source = new("card", card) { GrantTo = new("ally") },
                Cost = new("marker", 1) { Marker = new("charge", Figure: "source.figure"), Strain = 1, Optional = true }
            });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, token);
        var figureId = group.FigureIds[0];
        await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = card }, token);
        await red.Apply(new { type = "activation.start", groupId = group.Id }, token);

        var offer = await red.Apply(new { type = "action.move" }, token);
        Assert.Equal(4, offer.Action.MovementPoints);
        Assert.Equal(1, MarkerCount(offer, figureId));
        Assert.NotNull(offer.Action.Choice);
        var declined = await Resolve(red, offer, "@skip", token);
        Assert.Equal(4, declined.Action.MovementPoints);
        Assert.Equal(1, MarkerCount(declined, figureId));

        var nextOffer = await red.Apply(new { type = "action.move" }, token);
        Assert.NotNull(nextOffer.Action.Choice);
        var paid = await Resolve(red, nextOffer, "pay", token);
        Assert.Equal(10, paid.Action.MovementPoints);
        Assert.Equal(0, MarkerCount(paid, figureId));
        var moved = paid.Figures.Single(figure => figure.Id == figureId);
        Assert.Equal((1, 1), (moved.X, moved.Y));
        Assert.Equal(1, moved.Damage);
        Assert.Equal(0, moved.Strain);

        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(4, undone.Action.MovementPoints);
        Assert.Equal(1, MarkerCount(undone, figureId));
        Assert.Equal(0, undone.Figures.Single(figure => figure.Id == figureId).Damage);
    }

    private static int MarkerCount(TableView view, string figureId) =>
        view.Figures.Single(figure => figure.Id == figureId).Markers?.Single().Count ?? 0;

    private static Task<TableView> Resolve(TableSession player, TableView view, string option, CancellationToken token) =>
        player.Apply(new { type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId = option,
            seq = view.Seq, requestId = Guid.NewGuid().ToString("N") }, token);

    private static EffectDef Effect(string id, string source, string reference, string timing, string operations) =>
        new(id, 1, new(source, reference), "triggered", [timing],
            JsonSerializer.Deserialize<EffectOp[]>(operations, Database.Json)!);

    private static Task<string> Create(HttpClient http, CancellationToken token, params EffectDef[] effects) =>
        Create(http, token, "skirmish", effects);

    private static async Task<string> Create(HttpClient http, CancellationToken token, string mode, params EffectDef[] effects)
    {
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        const string packageId = "marker-test";
        // 守方存活，掷骰结果才不会影响检验未花费的标记。
        var units = demo.Units.Select(unit => unit.Id == "p2-unit-1"
            ? unit with { Health = 30, Strain = mode == "campaign" ? 4 : unit.Strain } : unit).ToArray();
        using var response = await http.PutAsJsonAsync($"/api/packages/{packageId}",
            demo with { Id = packageId, Effects = effects, Units = units }, token);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
        return await TableSession.Create(http, token, mode, packageId);
    }

    private static async Task<GroupView> Place(TableSession player, string seat, int x, CancellationToken token,
        string? unitDefId = null, int y = 1)
    {
        var created = await player.Apply(new { type = "group.create", unitDefId = unitDefId ?? seat + "-unit-1", owner = seat }, token);
        var group = created.Groups[^1];
        await player.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y,
            reason = created.Story is not null && seat == "p1" ? "补记指挥官方站位" : null }, token);
        return group;
    }
}
