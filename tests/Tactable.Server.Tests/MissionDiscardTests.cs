using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Tests;

public sealed class MissionDiscardTests
{
    [Fact]
    public void DiscardLeavesVacanciesWithoutDefeatAndReturnsTheGroup()
    {
        var unit = new UnitDef("guard", "哨兵", "p1", null, 2, new(1, 1), 5, null, 3,
            [], new("melee", []), [], 4, null) { ReinforceCost = 2 };
        var map = new MapDef("yard", "场地", 3, 1, ["..."], [], null);
        var scene = new ScenarioDef("drill", "演习", map.Id, [], [], null);
        var package = new PackageDef("drill", "演习", 1, null, [], [], [unit], [], [], [map], [scene]);
        var room = RoomState.Create(new("场地", "campaign", package.Id, scene.Id), package, scene, "ABC", null);
        room = room with { Board = room.Board with { Story = new("drill", "drill", 1) } };
        var board = room.Board;
        var group = BoardActions.AddGroup(board, unit, "p1", "哨兵");
        var batch = new RuleBatch("撤走哨兵");
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), batch);
        for (int i = 0; i < 2; i++)
        {
            board.Figures[i] = board.Figures[i] with { X = i, Y = 0, Damage = 1, Conditions = ["slow"] };
            board.StoredMovementPoints[board.Figures[i].Id] = 1;
        }

        board.Zones.Single(z => z.Id == "p1-play").Cards.Add(
            new CardView("item", "badge", true, false) { AttachedToGroupId = group.Id });
        var op = JsonSerializer.Deserialize<EffectOp>("""{"type":"discardFigure"}""", Database.Json)!;
        var effect = new EffectDef("leave", 1, new("scenario", scene.Id), "triggered", ["round.end"], [op]);
        var source = new ActiveEffect(effect.Id, RuleHookScope.Mission, 0, effect, "演习结束", "p1", null);
        foreach (var id in group.FigureIds)
        {
            var state = new EffectContinuation(source, new("round.end", "drill", null), new(Values: []));
            state.Steps.Add(new(op, id));
            new EffectExecution(rules, state).Continue();
            var figure = FigureDamage.RequireFigure(board, id);
            Assert.Null(figure.X);
            Assert.False(figure.Defeated);
            Assert.True(figure.IsGroupVacancy);
            Assert.Empty(figure.Conditions);
            Assert.Equal(0, figure.Damage);
            Assert.False(board.StoredMovementPoints.ContainsKey(id));
            var last = id == group.FigureIds[^1];
            Assert.Equal(last ? 1 : 0, (rules.TakeChanges() ?? []).Count(c => c.Event == "detach" && c.GroupId == group.Id));
            Assert.Equal((last, !last), StatusDeployment.Options(board, package, group, unit, [.. board.Figures]));
            Assert.Empty(batch.Queue);
            Assert.Empty(batch.Scheduled);
        }
        BoardActions.WriteStatusPlacement(board, board.Figures[0], new(0, 0));
        Assert.False(board.Figures[0].IsGroupVacancy);
    }
}
