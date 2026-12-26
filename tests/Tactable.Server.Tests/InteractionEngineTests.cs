using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class InteractionEngineTests
{
    [Fact]
    public void ListsInteractionsForObjectsInTheSameOrAdjacentSpace()
    {
        var figure = new Figure("步兵", "p1", [new(0, 0)]);
        var geometry = new BoardGeometry(4, 1, ["...."], [], [figure]);
        InteractionTarget[] targets =
        [
            new("终端", InteractionTargetKind.Terminal, [new(0, 0)]),
            new("补给箱", InteractionTargetKind.Crate, [new(1, 0)]),
            new("远处目标", InteractionTargetKind.Objective, [new(3, 0)]),
            new("近处目标", InteractionTargetKind.Objective, [new(1, 0)]),
            new("另一终端", InteractionTargetKind.Terminal, [new(1, 0)])
        ];
        InteractionRule[] rules =
        [
            new("终端互动", InteractionTargetKind.Terminal, "查看终端", TargetId: "终端",
                Check: new("technical", 1)),
            new("补给互动", InteractionTargetKind.Crate, "领取补给"),
            new("目标互动", InteractionTargetKind.Objective, "检查目标")
        ];

        var options = InteractionEngine.LegalInteractions(geometry, figure, targets, rules);

        Assert.Equal(3, options.Count);
        Assert.Equal(("终端", 0), (options[0].TargetId, options[0].Distance));
        Assert.Equal(new AttributeCheck("technical", 1), options[0].Rule.Check);
        Assert.Equal(("补给箱", 1), (options[1].TargetId, options[1].Distance));
        Assert.Equal(("近处目标", 1), (options[2].TargetId, options[2].Distance));
    }

    [Fact]
    public void DoorInteractionRequiresSharingAnEdgeAndHonorsItsLock()
    {
        var figure = new Figure("步兵", "p1", [new(0, 0)]);
        var geometry = new BoardGeometry(3, 1, ["..."], [new("v:1,0", "door")], [figure]);
        InteractionTarget[] doors = [new("门", InteractionTargetKind.Door, [new(0, 0), new(1, 0)], Locked: true)];
        InteractionRule[] ordinary = [new("开门", InteractionTargetKind.Door, "打开门")];
        InteractionRule[] unlocked = [new("开锁", InteractionTargetKind.Door, "打开门", CanUseOnLockedDoor: true)];

        Assert.Empty(InteractionEngine.LegalInteractions(geometry, figure, doors, ordinary));
        var option = Assert.Single(InteractionEngine.LegalInteractions(geometry, figure, doors, unlocked));
        Assert.Equal(0, option.Distance);
        Assert.Single(InteractionEngine.LegalInteractions(geometry, figure, [doors[0] with { Locked = false }], ordinary));
        Assert.Empty(InteractionEngine.LegalInteractions(geometry, figure,
            [new("远门", InteractionTargetKind.Door, [new(1, 0), new(2, 0)])], ordinary));
    }

    [Fact]
    public void DoesNotInteractThroughAWallOrFromOffTheBoard()
    {
        var figure = new Figure("步兵", "p1", [new(0, 0)]);
        var geometry = new BoardGeometry(2, 1, [".."], [new("v:1,0", "wall")], [figure]);
        InteractionTarget[] targets = [new("补给箱", InteractionTargetKind.Crate, [new(1, 0)])];
        InteractionRule[] rules = [new("补给互动", InteractionTargetKind.Crate, "领取补给")];

        Assert.Empty(InteractionEngine.LegalInteractions(geometry, figure, targets, rules));
        Assert.Empty(InteractionEngine.LegalInteractions(geometry, new("后备步兵", "p1", []), targets, rules));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LookoutSpacesDoNotAllowInteractingThroughAWall(bool useTokenEndpoint)
    {
        var figure = new Figure("步兵", "p1", [new(0, 0)]);
        var geometry = new BoardGeometry(2, 2, ["..", ".."], [new("v:1,0", "wall"), new("v:1,1", "wall")], [figure],
            lookoutCells: [new(0, 0)]);
        InteractionTarget Crate(string id, Cell cell) => new(id, InteractionTargetKind.Crate, [cell],
            TokenEndpoint: useTokenEndpoint ? MeasureTarget.At(cell) : null);
        InteractionTarget[] targets = [Crate("隔墙的箱子", new(1, 0)), Crate("脚下的箱子", new(0, 0)), Crate("旁边的箱子", new(0, 1))];
        InteractionRule[] rules = [new("补给互动", InteractionTargetKind.Crate, "领取补给")];

        Assert.Equal([("脚下的箱子", 0), ("旁边的箱子", 1)],
            InteractionEngine.LegalInteractions(geometry, figure, targets, rules).Select(option => (option.TargetId, option.Distance)));
        // 加长互动距离的能力按数格，可以隔着墙够到。
        Assert.Equal(3, InteractionEngine.LegalInteractions(geometry, figure, targets, rules, objectRange: 2).Count);
    }

    [Fact]
    public void ResolvesTheCurrentAttributePoolAndCarriesFailedSuccessesToTheNextAttempt()
    {
        var unit = UnitWithAttributes(["blue", "red"]);
        var pool = InteractionEngine.DicePool(unit, wounded: false, "technical");
        var definitions = new Dictionary<string, DieDef>
        {
            ["blue"] = Die("blue", [2, 0, 1, 0, 1, 0]),
            ["red"] = Die("red", [0, 1, 0, 1, 0, 1])
        };

        var first = InteractionEngine.ResolveCheck(pool,
            [new("blue", "attribute", 0), new("red", "attribute", 0)], definitions,
            requiredSuccesses: 3, resultActionId: "完成");
        var second = InteractionEngine.ResolveCheck(pool,
            [new("blue", "attribute", 1), new("red", "attribute", 1)], definitions,
            requiredSuccesses: 3, resultActionId: "完成", retainedSuccesses: first.RetainedSuccesses);

        Assert.False(first.Passed);
        Assert.Null(first.ResultActionId);
        Assert.Equal(2, first.RolledSuccesses);
        Assert.Equal(2, first.RetainedSuccesses);
        Assert.True(second.Passed);
        Assert.Equal(1, second.RolledSuccesses);
        Assert.Equal("完成", second.ResultActionId);
        Assert.Equal(0, second.RetainedSuccesses);
    }

    [Fact]
    public void UsesTheWoundedFaceAttributePoolAndRejectsWrongDice()
    {
        var unit = UnitWithAttributes(["blue", "red"]) with
        {
            Wounded = new(null, null, null, null, null, new() { ["technical"] = ["red"] }, null, null, null)
        };

        Assert.Equal(["red"], InteractionEngine.DicePool(unit, wounded: true, "technical"));
        var error = Assert.Throws<ArgumentException>(() => InteractionEngine.ResolveCheck(["red"],
            [new("blue", "attribute", 0)], new Dictionary<string, DieDef>(), 1, "完成"));
        Assert.Contains("骰池", error.Message);
    }

    private static UnitDef UnitWithAttributes(string[] dice) =>
        new("步兵定义", "步兵", "p1", null, 1, new(1, 1), 3, null, 4, [], new("ranged", []), [], 0, null)
        {
            Attributes = new() { ["technical"] = dice }
        };

    private static DieDef Die(string id, int[] successes) => new(id, id, "#000000", "attack",
        successes.Select(success => new DieFace(0, success, 0, 0, 0, 0, null)).ToArray());
}
