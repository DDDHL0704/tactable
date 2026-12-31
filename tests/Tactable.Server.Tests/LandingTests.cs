using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed partial class EffectRuntimeTests
{
    private static EffectDef JumpAttack() =>
        Effect("jump", "unit", Unit, RuleTiming.EffectActivate,
            """
            {"type":"place","target":{"kind":"self"},"destination":{"kind":"range","range":3,"objectKind":"space"},
             "requireCandidate":true,"onPlaced":[{"type":"extraAttack","attacker":{"kind":"self"},"optional":true}]}
            """) with { Mode = "activated", NameZh = "跃击", Cost = new("action", 1) { CountsAsAttack = true } };

    [Fact]
    public async Task TargetReasonPathLeavesAnAttackAfterTakingAMoveAction()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [], package => package with
        {
            Maps = [package.Maps[0] with { Terrain = Enumerable.Repeat("............", 10).ToArray(), Edges = [] }],
            Units = package.Units.Select(u => u.Id == Unit
                ? u with { Figures = 1, Size = new(1, 1), Speed = 4, Attack = new("melee", ["strike"]) }
                : u with { Figures = 1 }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var figureId = group.FigureIds[0];
        var enemy = (await Place(red, "p2", 5, 1, token)).FigureIds[0];
        var start = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var query = new { figureId, action = "attack", target = new { kind = "figure", id = enemy } };
        var answer = await red.Invoke<TargetReasonView>("QueryTargetReason", [query], token);
        var plan = Assert.IsType<SuggestedPosition>(answer.Reason?.Nearest);
        Assert.True(plan.UsesMoveAction);
        Assert.Equal(3, plan.Cost);
        var paid = await red.Apply(new { type = "action.move" }, token);
        Assert.Equal(start.Seq + 1, paid.Seq);
        var moved = await red.Apply(new { type = "figure.move", figureId, x = plan.X, y = plan.Y, path = plan.Path }, token);
        Assert.Contains(enemy, Assert.Single(moved.Action.Available, a => a.Type == "attack" && a.Enabled).TargetIds!);
        Assert.True((await red.Invoke<TargetReasonView>("QueryTargetReason", [query], token)).Ok);
    }

    [Fact]
    public async Task LandingMatchesRealMovementAndTheNextAttackChoice()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var direct = Effect("strike-now", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"extraAttack","attacker":{"kind":"self"}}""")
            with { Mode = "activated", NameZh = "近击", Cost = new("action", 1) { CountsAsAttack = true } };
        var room = await Create(http, token, [JumpAttack(), direct], package => package with
        {
            Maps = [package.Maps[0] with { Terrain = Enumerable.Repeat("............", 10).ToArray(), Edges = [new("h:2,2", "wall", false), new("h:3,2", "wall", false)] }],
            Units = package.Units.Select(u => u.Id == Unit
                ? u with { Figures = 1, Size = new(2, 2), Attack = new("melee", ["strike"]) }
                : u with { Figures = 1 }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var group = await Place(red, "p1", 0, 2, token);
        var figureId = group.FigureIds[0];
        var near = (await Place(blue, "p2", 2, 4, token)).FigureIds[0];
        var blocked = (await Place(blue, "p2", 2, 1, token)).FigureIds[0];
        var edge = (await Place(blue, "p2", 8, 2, token)).FigureIds[0];
        var far = (await Place(blue, "p2", 9, 2, token)).FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var before = await red.Apply(new { type = "action.move" }, token);
        var reason = await red.Invoke<TargetReasonView>("QueryTargetReason",
            [new { figureId, action = "attack", target = new { kind = "figure", id = near } }], token);
        Assert.Equal(before.ViewOrder, reason.ViewOrder);
        Assert.True(reason.Ok);
        var abilityId = Assert.Single(before.Action.Available, a => a.Type == "effect.activate" && a.Label == "近击").Id;
        var ability = await red.Invoke<TargetReasonView>("QueryTargetReason",
            [new { figureId, action = "effect.activate", effectId = abilityId, target = new { kind = "figure", id = near } }], token);
        Assert.True(ability.Ok);
        Task<LandingView> Ask(TableSession who, int x, int y) =>
            who.Invoke<LandingView>("QueryLanding", [new { figureId, x, y }], token);

        Assert.Empty((await Ask(blue, 2, 2)).Effects);
        Assert.Empty((await Ask(blue, 2, 2)).AttackTargetIds);
        Assert.Empty((await Ask(red, 2, 4)).Effects);
        Assert.Empty((await Ask(red, 11, 2)).AttackTargetIds);
        var preview = await Ask(red, 2, 2);
        Assert.Equal(before.ViewOrder, preview.ViewOrder);
        Assert.Equal([near], preview.AttackTargetIds);
        Assert.DoesNotContain(blocked, preview.AttackTargetIds);
        Assert.Equal([near], Assert.Single(preview.Effects, e => e.Label == "近击").TargetIds);
        var jump = Assert.Single(preview.Effects, e => e.Label == "跃击");
        Assert.Equal(jump.TargetIds.Distinct(), jump.TargetIds);
        Assert.Contains(edge, jump.TargetIds);
        Assert.DoesNotContain(far, jump.TargetIds);
        var moved = await red.Apply(new { type = "figure.move", figureId, x = 2, y = 2 }, token);
        Assert.Equal(before.Seq + 1, moved.Seq);
        Assert.Equal(Assert.Single(moved.Action.Available, a => a.Type == "attack").TargetIds, preview.AttackTargetIds);
        var button = Assert.Single(moved.Action.Available, a => a.Type == "effect.activate" && a.Id == jump.Id);
        Assert.Equal((button.Id, button.Label), (jump.Id, jump.Label));
        var table = await red.Apply(new { type = "effect.activate", effectId = jump.Id }, token);
        var pending = await Ask(red, 6, 2);
        Assert.Equal([edge], pending.AttackTargetIds);
        Assert.Empty(pending.Effects);
        Assert.Empty((await Ask(red, 7, 2)).AttackTargetIds);
        table = await red.Apply(Choose(table, "cell:6:2"), token);
        Assert.Contains(table.Action.Choice!.Options!, o => o.Id == "attack");
        red.ConfirmAttacks = false;
        table = await red.Apply(Choose(table, "attack"), token);
        Assert.Equal(edge, table.Action.Choice!.Attack!.Target!.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LandingSkipsVoluntaryMovementWhenBlocked(bool blocked)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var stop = Effect("no-move", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"setActivationActionAvailability","target":{"kind":"self"},"actions":["move"],"available":false}""");
        var advance = Effect("advance", "unit", Unit, RuleTiming.EffectActivate,
            """
            {"type":"move","target":{"kind":"self"},"mode":"voluntarySpaces","points":2,"allowStay":true,
             "destination":{"kind":"playerChoice","objectKind":"space"}}
            """,
            """{"type":"extraAttack","attacker":{"kind":"self"},"optional":true}""")
            with { Mode = "activated", Cost = new("action", 1) { CountsAsAttack = true } };
        var room = await Create(http, token, blocked ? [stop, advance] : [advance], package => package with
        {
            Maps = [package.Maps[0] with { Terrain = Enumerable.Repeat("............", 10).ToArray(), Edges = [] }],
            Units = package.Units.Select(u => u.Id == Unit
                ? u with { Figures = 1, Size = new(1, 1), Attack = new("melee", ["strike"]) }
                : u with { Figures = 1 }).ToArray()
        });
        await using var red = new TableSession(app) { ConfirmAttacks = false };
        await red.Join(room, "甲", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var near = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var far = (await Place(red, "p2", 1, 4, token)).FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var preview = await red.Invoke<LandingView>("QueryLanding", [new { figureId = group.FigureIds[0], x = 1, y = 1 }], token);
        var ability = Assert.Single(preview.Effects);
        Assert.Contains(near, ability.TargetIds);
        Assert.Equal(!blocked, ability.TargetIds.Contains(far));
        if (blocked)
        {
            var prompt = await red.Apply(new { type = "effect.activate", effectId = ability.Id }, token);
            var attack = await red.Apply(Choose(prompt, "attack"), token);
            Assert.Equal(near, attack.Action.Choice!.Attack!.Target!.Id);
        }
    }

    [Fact]
    public void LandingUsesVisiblePiecesVacatesTheOldBaseAndRespectsAttackLimit()
    {
        var die = new DieDef("training", "训练骰", "#008844", "attack", [new(1, 0, 5, 0, 0, 0, null)]);
        var unit = new UnitDef(Unit, "护卫", null, null, 1, new(1, 1), 10, null, 4,
            [], new("ranged", [die.Id]), [], 0, null);
        var map = new MapDef("yard", "训练场", 8, 1, ["........"], [], null);
        var scene = new ScenarioDef("training", "演习", map.Id, [], [], null);
        var package = new PackageDef("training", "演习", 1, null, [die], [], [unit], [], [], [map], [scene]);
        var room = RoomState.Create(new("训练场", "campaign", package.Id, scene.Id), package, scene, "ABC", null);
        var board = room.Board with { Story = new("yard", "training", 1) };
        room = room with { Board = board };
        foreach (var (owner, x) in new[] { ("p2", 2), ("p1", 4), ("p1", 6) })
        {
            BoardActions.AddGroup(board, unit, owner, "护卫");
            board.Figures[^1] = board.Figures[^1] with { X = x, Y = 0 };
        }
        var (actor, hidden, enemy) = (board.Figures[0], board.Figures[1], board.Figures[2]);
        board.Activation = new(actor.GroupId, actor.Owner, actor.Id, 0, []);
        board.Story.UnrevealedReserveGroups[hidden.GroupId] = [hidden.Id];
        board.Tokens.Add(new("box", "box", "箱子", null, 1, 0, false, null) { Health = 3 });
        board.Story.Tokens["box"] = new(null, "only:p1");
        var request = new LandingRequest(actor.Id, 0, 0);
        var view = RoomService.Landing(room, "p2", 10, request);
        Assert.Equal([enemy.Id], view.AttackTargetIds);
        Assert.Same(actor, board.Figures[0]);
        Assert.Empty(RoomService.Landing(room, null, 10, request).AttackTargetIds);
        board.Story.Tokens["box"] = new(null, null, RevealOnAttackOrDamage: true);
        Assert.Contains("box", RoomService.Landing(room, "p2", 10, request).AttackTargetIds);
        board.ActionState = board.ActionState with { AttackActionUsed = true };
        Assert.Empty(RoomService.Landing(room, "p2", 10, request).AttackTargetIds);
    }
}
