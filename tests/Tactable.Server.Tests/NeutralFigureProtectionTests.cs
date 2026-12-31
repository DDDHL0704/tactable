using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Tests;

public sealed class NeutralFigureProtectionTests
{
    [Theory]
    [InlineData("move")]
    [InlineData(null)]
    public void GroupWaitsForEventEvenWhenGivenAnInsertedAction(string? kind)
    {
        var room = NewRoom();
        var board = room.Board;
        var actor = board.Figures[2];
        var rules = Context(room);
        board.Story!.GroupStats[actor.GroupId] = JsonSerializer.Deserialize<StoryGroupStats>(
            """{"preventMoveAndAttackUntilEventId":"online"}""", Database.Json)!;
        var order = new InsertedAction(actor.Id, kind, 2, null);
        order.Offer(rules);
        Assert.False(rules.IsPaused);
        Assert.False(order.CanAttack(rules, actor));
        Assert.NotNull(ActionEngine.MoveBlocked(room, board, actor));
        Assert.Contains(actor.Id, new BoardActions(room, board, "p2", default, rules)
            .AttackOptions(board.Figures[0]).Targets);

        board.Story.Events.Add(new("online", 1, []));
        Assert.Null(ActionEngine.MoveBlocked(room, board, actor));
        Assert.True(order.CanAttack(rules, actor));
        order.Offer(rules);
        Assert.True(rules.IsPaused);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void MissionExceptionsIndependentlyPermitAttackTargetsAndDamage(bool targeting, bool damage)
    {
        var room = NewRoom();
        var actor = room.Board.Figures[0];
        var neutral = room.Board.Figures[1];
        room.Board.Story!.GroupStats[neutral.GroupId] = new()
        {
            AllowNeutralTargeting = targeting, AllowNeutralDamage = damage
        };
        // 按实际存档格式恢复，例外由组实例保存。
        room = room with { Board = room.Board with { Story = Restore(room.Board.Story) } };
        var rules = Context(room);
        var actions = new BoardActions(room, room.Board, "p2", default, rules);
        Assert.Equal(targeting, actions.AttackOptions(actor).Targets.Contains(neutral.Id));
        Assert.Contains(room.Board.Figures[2].Id, actions.AttackOptions(actor).Targets);
        Assert.Equal(damage ? 2 : 0, FigureDamage.ApplyDamage(rules, neutral.Id, 2).Damage);
        Assert.Equal(2, FigureDamage.ApplyDamage(rules, room.Board.Figures[2].Id, 2).Damage);
    }

    [Fact]
    public void NeutralAttackExceptionIsLimitedToOneSideAndPrimaryDamage()
    {
        var room = NewRoom();
        var board = room.Board;
        var ally = board.Figures[0];
        var neutral = board.Figures[1];
        var guard = board.Figures[2];
        board.Figures[1] = neutral = neutral with { X = 1, Y = 1 };
        board.Story!.GroupStats[neutral.GroupId] = new()
        {
            NeutralAttackSeat = "p1", ProtectedByHealthyHero = true
        };
        var rules = Context(room);
        Assert.Contains(neutral.Id, new BoardActions(room, board, "p1", default, rules).AttackOptions(guard).Targets);
        Assert.DoesNotContain(neutral.Id, new BoardActions(room, board, "p2", default, rules).AttackOptions(ally).Targets);
        Assert.False(FigureRules.CanBeTargeted(board, neutral));
        Assert.Equal(0, FigureDamage.ApplyDamage(rules, neutral.Id, 2, sourceFigureId: guard.Id).Damage);
        Execution(room, """{"type":"changeMarker","markerId":"focus","delta":1}""", neutral.Id).Continue();
        Assert.Equal(0, InstanceMarkers.Count(board.Figures[1].Markers, "focus"));
        Assert.Equal(0, FigureDamage.ApplyDamage(rules, neutral.Id, 2, primaryAttackSeat: "p2").Damage);
        Assert.Equal(2, FigureDamage.ApplyDamage(rules, neutral.Id, 2, primaryAttackSeat: "p1").Damage);
        board.Story.HeroGroups.Add(ally.GroupId);
        Assert.Equal(2, FigureDamage.ApplyDamage(rules, neutral.Id, 2, primaryAttackSeat: "p1").Damage);
    }

    [Fact]
    public void ProtectedNeutralCannotBeSubmittedAsAnAttackTarget()
    {
        var room = NewRoom();
        var actor = room.Board.Figures[0];
        room.Board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []);
        room.Board.ActionState = new() { BaseActions = 2 };
        var input = new OperationInput(JsonSerializer.SerializeToElement(new
        {
            attackerFigureId = actor.Id,
            target = new { kind = "figure", id = room.Board.Figures[1].Id }
        }, Database.Json));
        var error = Assert.Throws<OperationError>(() =>
            new BoardActions(room, room.Board, "p2", input, Context(room)).Apply("attack.declare"));
        Assert.Contains("中立棋子", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DamageProtectionCoversInteractionStoryAndStrainOverflow(bool allowed)
    {
        var room = NewRoom();
        var neutral = room.Board.Figures[1];
        room.Board.Story!.GroupStats[neutral.GroupId] = new() { AllowNeutralDamage = allowed };
        var rules = Context(room);
        FigureDamage.ApplyDamage(rules, neutral.Id, 1, fromInteractionCheck: true);
        FigureDamage.AdjustFromStory(rules, FigureDamage.RequireFigure(room.Board, neutral.Id), 1, 0, [], [], null);
        FigureDamage.ChangeStrain(rules, neutral.Id, StrainMode.Suffer, 4);
        Assert.Equal(allowed ? 6 : 0, FigureDamage.RequireFigure(room.Board, neutral.Id).Damage);
    }

    [Fact]
    public void ExistingSaveWithoutExceptionsDefaultsToProtection()
    {
        var room = NewRoom();
        var neutral = room.Board.Figures[1];
        room.Board.Story!.GroupStats[neutral.GroupId] = JsonSerializer.Deserialize<StoryGroupStats>("{}", Database.Json)!;
        room = room with { Board = room.Board with { Story = Restore(room.Board.Story) } };
        Assert.False(FigureRules.CanBeTargeted(room.Board, neutral));
        Assert.Equal(0, FigureDamage.SufferedDamage(room.Board, neutral, room.Package, 8));
        // 裁定修正过的伤害值不会使一次被保护的剧情伤害触发击败。
        room.Board.Figures[1] = neutral with { Damage = 10 };
        FigureDamage.AdjustFromStory(Context(room), room.Board.Figures[1], 1, 0, [], [], null);
        Assert.False(room.Board.Figures[1].Defeated);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EffectSelectionAndDirectContextRespectTargetProtection(bool allowed)
    {
        var room = NewRoom();
        var neutral = room.Board.Figures[1];
        room.Board.Story!.GroupStats[neutral.GroupId] = new() { AllowNeutralTargeting = allowed };
        var direct = Execution(room, """
            {"type":"changeMarker","markerId":"focus","delta":1}
            """, neutral.Id);
        direct.Continue();
        Assert.Equal(allowed ? 1 : 0, InstanceMarkers.Count(room.Board.Figures[1].Markers, "focus"));

        var batch = new RuleBatch("保护测试");
        var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), batch);
        Execution(room, """
            {"type":"chooseTargets","target":{"kind":"playerChoice","objectKind":"figure","seat":"neutral"},
            "prompt":"选择棋子","maxCount":1,"storeAs":"selected"}
            """, rules: rules).Continue();
        Assert.Equal(allowed, batch.Choice is not null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EffectIterationFiltersProtectedNeutralWhileQueriesStillSeeIt(bool allowed)
    {
        var room = NewRoom();
        var neutral = room.Board.Figures[1];
        room.Board.Story!.GroupStats[neutral.GroupId] = new() { AllowNeutralTargeting = allowed };
        var execution = Execution(room, """
            {"type":"forEachTarget","limit":8,
             "target":{"kind":"playerChoice","objectKind":"figure","limit":8},
             "operations":[{"type":"changeMarker","markerId":"focus","delta":1}]}
            """);
        Assert.True(execution.Matches(new ConditionExpr("hasTargets")
        {
            Target = new("adjacent") { ObjectKind = "figure", Seat = "neutral", MinCount = 1 }
        }));
        execution.Continue();
        Assert.Equal(allowed ? 1 : 0, InstanceMarkers.Count(room.Board.Figures[1].Markers, "focus"));
        Assert.Equal(1, InstanceMarkers.Count(room.Board.Figures[2].Markers, "focus"));
    }

    [Fact]
    public void DamageProtectionTracksCurrentHeroPositionAndWoundsWithoutBlockingTargeting()
    {
        var room = NewRoom();
        var board = room.Board;
        var hero = board.Figures[0];
        var neutral = board.Figures[1];
        board.Story!.GroupStats[neutral.GroupId] = new()
        {
            AllowNeutralTargeting = true, AllowNeutralDamage = true, ProtectedByHealthyHero = true
        };
        var rules = Context(room);
        Assert.Equal(1, FigureDamage.ApplyDamage(rules, neutral.Id, 1).Damage);
        board.Story.HeroGroups.Add(hero.GroupId);
        Assert.Contains(neutral.Id, new BoardActions(room, board, "p2", default, rules).AttackOptions(hero).Targets);
        FigureDamage.ApplyDamage(rules, neutral.Id, 1, fromInteractionCheck: true);
        FigureDamage.AdjustFromStory(rules, board.Figures[1], 1, 0, [], [], null);
        FigureDamage.ChangeStrain(rules, neutral.Id, StrainMode.Suffer, 4);
        Assert.Equal(1, board.Figures[1].Damage);
        board.Figures[0] = hero with { X = 3 };
        Assert.Equal(2, FigureDamage.ApplyDamage(rules, neutral.Id, 1).Damage);
        board.Figures[0] = hero;
        Assert.Equal(2, FigureDamage.ApplyDamage(rules, neutral.Id, 1).Damage);
        board.Figures[0] = hero with { Flags = new() { ["wounded"] = true } };
        Assert.Equal(3, FigureDamage.ApplyDamage(rules, neutral.Id, 1).Damage);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    public void StrainImmuneGroupIgnoresStrainButStillSuffersDamage(bool immune, int fromStrain)
    {
        var room = NewRoom();
        var board = room.Board;
        var neutral = board.Figures[1];
        board.Story!.GroupStats[neutral.GroupId] = new() { AllowNeutralDamage = true, StrainImmune = immune };
        var rules = Context(room);
        Assert.Equal(fromStrain, FigureDamage.ChangeStrain(rules, neutral.Id, StrainMode.Suffer, 2).Damage);
        FigureDamage.AdjustFromStory(rules, board.Figures[1], 0, 1, [], [], null);
        Assert.Equal(immune ? 0 : 3, board.Figures[1].Damage);
        Assert.Equal(immune ? 1 : 4, FigureDamage.ApplyDamage(rules, neutral.Id, 1).Damage);
    }

    [Fact]
    public void ObjectCanRequireAHeroEvenWhenAnotherAttackerHasTheSameSeat()
    {
        var room = NewRoom();
        var board = room.Board;
        var actor = board.Figures[0];
        var target = AttackableOptions.Initialize(new TokenView("box", null, "箱子", null, 1, 1, true, null),
            new AttackableDef(3) { HeroAttackersOnly = true });
        var updated = AttackableOptions.Update(JsonSerializer.SerializeToElement(new { health = 5 }),
            target.Health, target.AttackRules);
        Assert.True(updated.Rules!.HeroAttackersOnly);
        board.Tokens.Add(target with { Health = updated.Health, AttackRules = updated.Rules });
        var actions = new BoardActions(room, board, "p2", default, Context(room));
        Assert.DoesNotContain(target.Id, actions.AttackOptions(actor).Targets);
        board.Story!.HeroGroups.Add(actor.GroupId);
        Assert.Contains(target.Id, actions.AttackOptions(actor).Targets);
        board.Tokens[0] = target with { AttackRules = updated.Rules with { AttackerSeats = ["p1"] } };
        Assert.DoesNotContain(target.Id, actions.AttackOptions(actor).Targets);
    }

    [Fact]
    public void GuardedRoleRestrictsDeclarationsOnlyWhileAHealthyAllyIsAdjacent()
    {
        var room = NewRoom();
        var board = room.Board;
        var hero = board.Figures[0];
        var ally = board.Figures[1] with { Owner = "p2" };
        board.Figures[1] = ally;
        var enemy = board.Figures[2];
        board.Story!.HeroGroups.Add(hero.GroupId);
        var check = new ConditionExpr("hasTargets")
        {
            Target = new("context") { ObjectKind = "figure", Selector = "mission.role.lead", MinCount = 1 }
        };
        var execution = Execution(room, """{"type":"changeMarker","markerId":"focus","delta":1}""");
        Assert.False(execution.Matches(check));
        board.Story.HeroRoles.Add("lead", new(hero.Id, "领队", true));
        Assert.True(execution.Matches(check));
        var actions = new BoardActions(room, board, "p1", default, Context(room));
        Assert.DoesNotContain(hero.Id, actions.AttackOptions(enemy).Targets);
        var query = new TargetReasonRequest(enemy.Id, "attack", new("figure", hero.Id));
        var copy = room with { Board = board with { Activation = new(enemy.GroupId, "p1", enemy.Id, 2, []) } };
        var reason = RoomService.ExplainTarget(copy, "p1", 1, query).Reason!;
        Assert.Equal("protected", reason.Code);
        Assert.Equal(ally.Id, reason.ProtectorId);
        Assert.Equal(1, FigureDamage.ApplyDamage(Context(room), hero.Id, 1).Damage);
        board.Figures[1] = ally with { Flags = new() { ["wounded"] = true } };
        Assert.Contains(hero.Id, actions.AttackOptions(enemy).Targets);
        board.Figures[1] = ally with { X = 3 };
        Assert.Contains(hero.Id, actions.AttackOptions(enemy).Targets);
        board.Figures[1] = ally;
        board.Story.HeroRoles["lead"] = new(hero.Id, "领队");
        Assert.Contains(hero.Id, actions.AttackOptions(enemy).Targets);
    }

    private static EffectExecution Execution(RoomState room, string json, string? target = null,
        RuleBatchContext? rules = null)
    {
        var actor = room.Board.Figures[0];
        var operation = JsonSerializer.Deserialize<EffectOp>(json, Database.Json)!;
        var effect = new EffectDef("training", 1, new("unit", actor.UnitDefId), "triggered",
            [RuleTiming.ActivationStart], [operation]);
        var source = new ActiveEffect(effect.Id, RuleHookScope.P2, 0, effect, "演习效果", "p2", actor.Id);
        var state = new EffectContinuation(source, new(RuleTiming.ActivationStart, "training", null),
            new(FigureId: actor.Id, Values: []));
        state.Steps.Add(new(operation, target));
        return new(rules ?? Context(room), state);
    }

    private static RuleBatchContext Context(RoomState room) =>
        new(room, room.Board, "p2", null, new RuleHooks(), new RuleBatch("保护测试"));

    private static T Restore<T>(T value) => JsonSerializer.Deserialize<T>(
        JsonSerializer.SerializeToUtf8Bytes(value, Database.Json), Database.Json)!;

    private static RoomState NewRoom()
    {
        var die = new DieDef("training", "训练骰", "#008844", "attack", [new(1, 0, 0, 0, 0, 0, null)]);
        var unit = new UnitDef("soldier", "步兵", null, null, 1, new(1, 1), 10, 3, 3,
            [], new("melee", [die.Id]), [], 0, null);
        var map = new MapDef("workshop", "工坊", 4, 2, ["....", "...."], [], null);
        var scene = new ScenarioDef("training", "演习", map.Id, [], [], null);
        var package = new PackageDef("workshop", "工坊", 1, null, [die], [], [unit], [], [], [map], [scene]);
        var room = RoomState.Create(new("工坊", "campaign", package.Id, scene.Id), package, scene, "ABC", null);
        room = room with { Board = room.Board with { Story = new("training", "training", 1) } };
        foreach (var owner in new[] { "p2", "neutral", "p1" })
            BoardActions.AddGroup(room.Board, unit, owner, "步兵");
        room.Board.Figures[0] = room.Board.Figures[0] with { X = 1, Y = 0 };
        room.Board.Figures[1] = room.Board.Figures[1] with { X = 0, Y = 0 };
        room.Board.Figures[2] = room.Board.Figures[2] with { X = 2, Y = 0 };
        return room;
    }
}
