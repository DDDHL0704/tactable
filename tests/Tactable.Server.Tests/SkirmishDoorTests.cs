using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

// 遭遇战场景的门组：几条边算一扇，单独配锁和生命，任务效果可以选一扇打开。
public sealed class SkirmishDoorTests
{
    private const string OpenOne = """
        [{"type":"forEachSeat","operations":[{"type":"openDoor","target":{"kind":"playerChoice","objectKind":"door"}}]}]
        """;

    // 东西两扇门，各两条边。
    private static async Task<PackageDef> Package(Game game, object east, params EffectDef[] effects)
    {
        var demo = await game.Demo();
        var doors = JsonSerializer.Deserialize<Stories.StoryDoor[]>(JsonSerializer.Serialize(new[]
        {
            east, new { id = "west", edgeIds = new[] { "v:3,0", "v:3,1" }, name = "西门", locked = true }
        }, Database.Json), Database.Json);
        return demo with
        {
            Maps = demo.Maps.Select(map => map.Id != "yard" ? map : map with
            {
                Edges = [.. map.Edges, .. new[] { "v:1,0", "v:1,1", "v:3,0", "v:3,1" }.Select(id => new EdgeDef(id, "door", false))]
            }).ToArray(),
            Scenarios = demo.Scenarios.Select(s => s.Id == "supplies" ? s with { Doors = doors } : s).ToArray(),
            Effects = effects
        };
    }

    private static EffectDef Effect(string id, string timing, string operations, string mode = "triggered", string? conditions = null) =>
        new(id, 1, new("scenario", "supplies"), mode, [timing], JsonSerializer.Deserialize<EffectOp[]>(operations, Database.Json)!)
        {
            Conditions = conditions is null ? null : JsonSerializer.Deserialize<ConditionExpr>(conditions, Database.Json)
        };

    private static async Task<string> Start(Game game, int x = 0, int y = 1)
    {
        var group = await game.Group("p1", 3);
        await game.Red.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Red.Apply(new { type = "activation.start", groupId = group.Id }, game.Token);
        return group.FigureIds[0];
    }

    private static bool[] Open(TableView view, params string[] edges) =>
        edges.Select(id => view.Map.Edges.Single(edge => edge.Id == id).Open).ToArray();

    [Theory]
    [InlineData("token.move")]
    [InlineData("token.flip")]
    [InlineData("token.remove")]
    [InlineData("door.toggle")]
    [InlineData("door.destroy")]
    [InlineData("object.adjust")]
    public async Task BothSeatsSeeManualObjectCorrection(string type)
    {
        await using var game = new Game();
        await game.Join(await Package(game, new
        {
            id = "east", edgeIds = new[] { "v:1,0", "v:1,1" }, attackable = new { health = 5 }
        }));
        var placed = await game.Red.Apply(new { type = "token.place", label = "备用标记", x = 2, y = 2 }, game.Token);
        var tokenId = placed.Tokens.Last().Id;
        const string correction = "补记上一步";
        var target = new { kind = "door", id = "east" };
        object change = type switch
        {
            "token.move" => new { type, tokenId, x = 2, y = 3, correction },
            "door.toggle" => new { type, doorId = "east", correction },
            "door.destroy" => new { type, target, correction },
            "object.adjust" => new { type, target, damage = 1, correction },
            _ => new { type, tokenId, correction }
        };
        var red = await game.Red.Apply(change, game.Token);
        var blue = await game.Blue.View(view => view.Seq == red.Seq, game.Token);
        foreach (var view in new[] { red, blue })
            Assert.Single(view.Log, entry => entry.Seq == red.Seq && entry.Text.Contains(correction));
    }

    [Fact]
    public async Task ManualToggleUsesEveryEdgeEvenForOldClientsAndHonorsLocks()
    {
        await using var game = new Game();
        await game.Join(await Package(game, new { id = "east", edgeIds = new[] { "v:1,0", "v:1,1" } }));
        Assert.False((await game.Red.Do(new { type = "door.toggle", doorId = "west" }, game.Token)).Ok);
        var opened = await game.Red.Apply(new { type = "door.toggle", doorId = "east" }, game.Token);
        Assert.Equal([true, true], Open(opened, "v:1,0", "v:1,1"));
        var closed = await game.Red.Apply(new { type = "door.toggle", edgeId = "v:1,1" }, game.Token);
        Assert.Equal([false, false], Open(closed, "v:1,0", "v:1,1"));
        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal([true, true], Open(undone, "v:1,0", "v:1,1"));
    }

    [Fact]
    public async Task ManualToggleCannotBypassOpeningRestrictionsBySelectingAnEdge()
    {
        await using var game = new Game();
        await game.Join(await Package(game, new { id = "east", edgeIds = new[] { "v:1,0", "v:1,1" }, openSeats = new[] { "p1" } }));
        Assert.Contains("门已锁", (await game.Red.Do(new { type = "door.toggle", edgeId = "v:3,1" }, game.Token)).Error);
        Assert.Contains("互动", (await game.Red.Do(new { type = "door.toggle", edgeId = "v:1,1" }, game.Token)).Error);
        Assert.Contains("本方不能", (await game.Blue.Do(new { type = "door.toggle", doorId = "east" }, game.Token)).Error);
        var restored = await game.Restart();
        Assert.Equal([false, false, false, false], Open(restored, "v:1,0", "v:1,1", "v:3,0", "v:3,1"));
    }

    [Fact]
    public async Task ManualClosureWaitsForOwnerAndUndoRestoresDoorAndFigure()
    {
        await using var game = new Game();
        await game.Join(await game.Demo());
        var toggle = new { type = "door.toggle", edgeId = "v:6,4" };
        await game.Red.Apply(toggle, game.Token);
        var figureId = (await game.Group("p2", 4)).FigureIds.Single();
        await game.Blue.Apply(new { type = "figure.move", figureId, x = 5, y = 4 }, game.Token);
        var waiting = await game.Red.Apply(toggle, game.Token);
        Assert.True(Open(waiting, "v:6,4").Single());
        var restored = await game.Restart();
        Assert.Equal("door.push", restored.Action.Choice!.Kind);
        Assert.Contains(restored.Action.Choice.Options!, option => option.Id == "cell:4:4");
        var closed = await game.Choose(game.Blue, restored, "cell:4:4");
        Assert.False(Open(closed, "v:6,4").Single());
        Assert.Equal(4, closed.Figures.Single(f => f.Id == figureId).X);
        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.True(Open(undone, "v:6,4").Single());
        Assert.Equal(5, undone.Figures.Single(f => f.Id == figureId).X);
    }

    [Fact]
    public async Task InteractingOpensEveryEdgeOfTheDoorAndUndoClosesIt()
    {
        await using var game = new Game();
        await game.Join(await Package(game, new { id = "east", edgeIds = new[] { "v:1,0", "v:1,1" }, name = "东门" }));
        var figureId = await Start(game);
        var interact = new { type = "interact", figureId, target = new { kind = "door", id = "east" } };
        var view = await game.Red.Apply(interact, game.Token);
        Assert.Equal([true, true, false, false], Open(view, "v:1,0", "v:1,1", "v:3,0", "v:3,1"));
        view = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal([false, false], Open(view, "v:1,0", "v:1,1"));
        // 双方都看得到门组和锁。
        view = await game.Restart();
        Assert.Equal([("east", "东门", null), ("west", "西门", (bool?)true)], view.Doors!.Select(door => (door.Id, door.Name, door.Locked)));
        view = await game.Red.Apply(interact, game.Token);
        Assert.Equal([true, true], Open(view, "v:1,0", "v:1,1"));
    }

    [Fact]
    public async Task EffectLetsEachSeatOpenOneLockedDoor()
    {
        await using var game = new Game();
        await game.Join(await Package(game, new { id = "east", edgeIds = new[] { "v:1,0", "v:1,1" }, name = "东门", locked = true },
            Effect("open", RuleTiming.RoundEnd, OpenOne)));
        var figureId = await Start(game);
        var locked = await game.Red.Do(new { type = "interact", figureId, target = new { kind = "door", id = "east" } }, game.Token);
        Assert.Contains("锁", locked.Error);
        var view = await game.Red.Apply(new { type = "round.end" }, game.Token);
        // 地图上另有一扇不成组的门，也在候选里。
        Assert.Equal(["east", "v:6,4", "west"], view.Action.Choice!.Options!.Select(option => option.Id).Order());
        await game.Restart();
        view = await game.Red.View(v => v.Action.Choice?.Options is not null, game.Token);
        view = await game.Choose(game.Red, view, "west");
        Assert.Equal([false, false, true, true], Open(view, "v:1,0", "v:1,1", "v:3,0", "v:3,1"));
        var blue = await game.Pending(game.Blue, view);
        Assert.DoesNotContain(blue.Action.Choice!.Options!, option => option.Id == "west");
        view = await game.Choose(game.Blue, blue, "east");
        Assert.Equal([true, true, true, true], Open(view, "v:1,0", "v:1,1", "v:3,0", "v:3,1"));
        Assert.Equal(2, view.Round);
    }

    [Fact]
    public async Task DoorSharesHealthAndDisappearsWholeWhenDestroyed()
    {
        await using var game = new Game();
        var package = await Package(game, new
        {
            id = "east", edgeIds = new[] { "v:1,0", "v:1,1" }, name = "东门", locked = true,
            attackable = new { health = 5, defense = new { block = 1 } }
        });
        await game.Join(package with
        {
            Units = package.Units.Select(unit => unit.Id == "p1-unit-3" ? unit with { Attack = new("melee", ["strike"]) } : unit).ToArray(),
            Dice = package.Dice.Select(die => die.Id != "strike" ? die : die with
            {
                Faces = Enumerable.Repeat(new DieFace(4, 0, 0, 0, 0, 0, null), 6).ToArray()
            }).ToArray()
        });
        var figureId = await Start(game);
        // 自动攻击会算上门的固定格挡，4 伤害减 1。
        Task<TableView> Attack() => game.Red.Apply(new { type = "attack.declare", attackerFigureId = figureId,
            target = new { kind = "door", id = "east" } }, game.Token);
        var view = await Attack();
        var door = view.Doors!.Single(item => item.Id == "east");
        Assert.Equal((5, 3), (door.Health, door.Damage));
        // 每次激活只能攻击一次，下一轮再打。
        await game.Red.Apply(new { type = "round.end" }, game.Token);
        await game.Red.Apply(new { type = "initiative.set", seat = "p1" }, game.Token);
        await game.Red.Apply(new { type = "activation.start", groupId = view.Groups.Single().Id }, game.Token);
        view = await Attack();
        Assert.Equal(["west"], view.Doors!.Select(item => item.Id));
        Assert.DoesNotContain(view.Map.Edges, edge => edge.Id is "v:1,0" or "v:1,1");
        await game.Restart();
        view = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(3, view.Doors!.Single(item => item.Id == "east").Damage);
        Assert.Equal([false, false], Open(view, "v:1,0", "v:1,1"));
    }

    [Theory]
    [InlineData(0, 1, false)]
    [InlineData(0, 3, true)]
    public async Task MissionCanForbidOpeningDoorsOutsideDeploymentZones(int x, int y, bool inside)
    {
        await using var game = new Game();
        var package = await Package(game, new { id = "east", edgeIds = new[] { "v:1,0", "v:1,1", "v:1,3" }, name = "东门" },
            Effect("zone-only", RuleTiming.InteractCheck, """[{"type":"blockInteraction"}]""", "passive", """
                {"type":"all","all":[{"type":"compare","ref":"interact.targetKind","operator":"eq","value":"door"},
                  {"type":"not","not":{"type":"any","any":[
                    {"type":"deploymentZone","ref":"interact.figure","zoneOwner":"self"},
                    {"type":"deploymentZone","ref":"interact.figure","zoneOwner":"opponent"}]}}]}
                """));
        await game.Join(package with
        {
            Maps = package.Maps.Select(map => map.Id == "yard" ? map with { Edges = [.. map.Edges, new("v:1,3", "door", false)] } : map).ToArray(),
            Scenarios = package.Scenarios.Select(s => s.Id == "supplies" ? s with { Tokens = [new("crate", 1, 2)] } : s).ToArray()
        });
        var figureId = await Start(game, x, y);
        var result = await game.Red.Do(new { type = "interact", figureId, target = new { kind = "door", id = "east" } }, game.Token);
        Assert.Equal(inside, result.Ok);
    }

    // 一扇门只对室内的棋子上锁，别的门照常能开。
    [Theory]
    [InlineData("east", true, false)]
    [InlineData("east", false, true)]
    [InlineData("h:0,2", true, true)]
    public async Task MissionCanLockOneDoorForFiguresInside(string door, bool inside, bool opens)
    {
        await using var game = new Game();
        var package = await Package(game, new { id = "east", edgeIds = new[] { "v:1,0", "v:1,1" }, name = "东门" },
            Effect("inside-locked", RuleTiming.InteractCheck, """[{"type":"blockInteraction"}]""", "passive", """
                {"type":"all","all":[{"type":"compare","ref":"interact.target","operator":"eq","value":"east"},
                  {"type":"hasTargets","target":{"kind":"context","objectKind":"figure","selector":"interact.figure","exterior":false}}]}
                """));
        await game.Join(package with
        {
            Maps = package.Maps.Select(map => map.Id == "yard" ? map with
            {
                Edges = [.. map.Edges, new("h:0,2", "door", false)], InteriorCells = inside ? [[0, 0], [0, 1]] : [[5, 5]]
            } : map).ToArray()
        });
        var figureId = await Start(game, 0, 1);
        var result = await game.Red.Do(new { type = "interact", figureId, target = new { kind = "door", id = door } }, game.Token);
        Assert.Equal((opens, opens ? null : "该棋子当前不能互动"), (result.Ok, result.Error));
    }

    // 抽到的任务和开房场景部署区不同。棋子只在新部署区里，能开门说明用的是抽到的场景。
    [Fact]
    public async Task DrawnMissionBringsItsOwnDoorsAndZones()
    {
        await using var game = new Game();
        var package = await Package(game, new { id = "east", edgeIds = new[] { "v:1,0", "v:1,1" }, name = "东门" });
        var supplies = package.Scenarios.Single(s => s.Id == "supplies");
        await game.JoinStandard(package with
        {
            Scenarios = [supplies with { Doors = null, SkirmishMissionDecks = new() { ["p1"] = ["vault"], ["p2"] = ["vault"] } },
                supplies with { Id = "vault", Name = "库房", Zones = [new("p1", "北区", [[0, 0]]), new("p2", "南区", [[11, 9]])] }],
            Units = package.Units.Select(u => u.Id == "p2-unit-3" ? u with { Cost = 9 } : u).ToArray(),
            Effects = [new("zone-only", 1, new("scenario", "vault"), "passive", [RuleTiming.InteractCheck],
                JsonSerializer.Deserialize<EffectOp[]>("""[{"type":"blockInteraction"}]""", Database.Json)!)
            {
                Conditions = JsonSerializer.Deserialize<ConditionExpr>("""
                    {"type":"all","all":[{"type":"compare","ref":"interact.targetKind","operator":"eq","value":"door"},
                      {"type":"not","not":{"type":"deploymentZone","ref":"interact.figure","zoneOwner":"self"}}]}
                    """, Database.Json)
            }]
        });
        var red = await game.Group("p1", 3);
        await game.Group("p2", 3);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var view = await game.Choose(game.Red, await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token), "p1");
        Assert.Equal(["east", "west"], view.Doors!.Select(door => door.Id));
        view = await game.Choose(game.Red, view, "p1");
        view = await game.Choose(game.Red, view, "0,0");
        await game.Choose(game.Blue, await game.Pending(game.Blue, view), "11,9");
        await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        view = await game.Red.Apply(new { type = "interact", figureId = red.FigureIds[0], target = new { kind = "door", id = "east" } }, game.Token);
        Assert.Equal([true, true], Open(view, "v:1,0", "v:1,1"));
    }

    [Theory]
    [InlineData("missing", "v:9,9")]
    [InlineData("shared", "v:3,0")]
    public async Task RejectsInvalidDoors(string id, string edgeId)
    {
        await using var game = new Game();
        var package = await Package(game, new { id, edgeIds = new[] { edgeId } });
        using var http = game.App.CreateClient();
        using var result = await http.PutAsJsonAsync("/api/packages/doors", package with { Id = "doors" }, game.Token);
        Assert.False(result.IsSuccessStatusCode);
        Assert.Contains("doors 无效", JsonDocument.Parse(await result.Content.ReadAsStringAsync(game.Token)).RootElement.GetProperty("error").GetString());
    }
}
