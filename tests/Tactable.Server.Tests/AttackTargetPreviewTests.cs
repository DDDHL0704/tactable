using Tactable.Server.Content;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class AttackTargetPreviewTests
{
    [Fact]
    public void RequiredTargetDoesNotRecomputeEveryOtherAttack()
    {
        var die = new DieDef("training", "训练骰", "#008844", "attack", [new(1, 0, 3, 0, 0, 0, null)]);
        var unit = new UnitDef("guard", "护卫", null, null, 1, new(1, 1), 10, 3, 3,
            [], new("ranged", [die.Id]), [], 0, null);
        var map = new MapDef("yard", "训练场", 8, 8, Enumerable.Repeat("........", 8).ToArray(), [], null);
        var scene = new ScenarioDef("training", "演习", map.Id, [], [], null);
        var package = new PackageDef("training", "演习", 1, null, [die], [], [unit], [], [], [map], [scene]);
        var room = RoomState.Create(new("训练场", "campaign", package.Id, scene.Id), package, scene, "ABC", null);
        var board = room.Board;
        for (var i = 0; i < 32; i++)
        {
            BoardActions.AddGroup(board, unit, i == 0 ? "p1" : "p2", "护卫");
            board.Figures[i] = board.Figures[i] with { X = i % 8, Y = i / 8 };
        }
        var actions = new BoardActions(room, board, "p1", default);
        var attacker = board.Figures[0];
        var required = new AttackTarget("figure", board.Figures[1].Id);
        var all = actions.AttackOptions(attacker).Targets;
        Assert.Contains(required.Id, all);
        Assert.Equal(required.Id, Assert.Single(actions.AttackOptions(attacker, required).Targets));
        Assert.Empty(actions.AttackOptions(attacker, new("token", required.Id)).Targets);
        Assert.Empty(actions.AttackOptions(attacker, new("figure", attacker.Id)).Targets);

        // 预热后比较同线程分配量，避免耗时断言受机器负载影响。
        long Allocations(AttackTarget? target)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 3; i++)
                actions.AttackOptions(attacker, target);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        var full = Allocations(null);
        var single = Allocations(required);
        Assert.True(single < full / 2, $"指定目标分配了 {single} 字节，全场为 {full} 字节");
    }
}
