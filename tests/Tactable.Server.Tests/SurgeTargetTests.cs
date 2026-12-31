using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed partial class EffectRuntimeTests
{
    private static object SurgeList(TableView view, string first, params string[] rest) => new
    {
        type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId = first,
        nextSurgeIds = rest, view.Seq, requestId = Guid.NewGuid().ToString()
    };

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public async Task RequiredSurgeTargetAfterExhaustionMustExistBeforePayment(bool adjacent, int damage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var heal = Effect("treat", "card", "p1-card-01", RuleTiming.AttackSurgeResolve,
            """{"type":"exhaust","card":"self"}""",
            """
            {"type":"choose","choiceId":"patient","required":true,"prompt":"选相邻队友",
             "source":{"kind":"adjacent","relation":"ally","objectKind":"figure"}}
            """,
            """
            {"type":"recover","amount":2,"resource":"damage","target":{"kind":"context","selector":"choice.patient"}}
            """) with { Mode = "activated", Cost = new("surge", 1), NameZh = "救护" };
        var earlier = Effect("care", "unit", Unit, RuleTiming.AttackSurgeResolve,
            """
            {"type":"recover","amount":1,"resource":"damage",
             "target":{"kind":"range","relation":"ally","objectKind":"figure","range":4}}
            """) with { Mode = "activated", Cost = new("surge", 1), NameZh = "休整" };
        var room = await Create(http, token, [earlier, heal], package => package with
        {
            Units = package.Units.Select(u => u with
            {
                Attack = new("melee", ["strike"]), Defense = [], Figures = 1, Surges = [new(1, 1, 0, "加伤")]
            }).ToArray(),
            Dice = package.Dice.Select(d => d.Id == "strike" ? d with
            {
                Faces = Enumerable.Repeat(new DieFace(1, 2, 0, 0, 0, 0, null), 6).ToArray()
            } : d).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var ally = (await Place(red, "p1", 1, adjacent ? 2 : 4, token)).FigureIds[0];
        var target = await Place(blue, "p2", 2, 1, token);
        if (damage > 0)
            await red.Apply(new { type = "figure.adjust", figureId = ally, damage }, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var attack = new
        {
            type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] }
        };
        var offered = await red.Apply(attack, token);
        var options = offered.Action.Choice!.Options!;
        Assert.False(Exhausted(offered));
        var care = Assert.Single(options, o => o.SurgeLabel == "休整");
        if (!adjacent || damage == 0)
        {
            Assert.DoesNotContain(options, o => o.SurgeLabel == "救护");
            var done = await red.Apply(Choose(offered, "finish"), token);
            Assert.False(Exhausted(done));
            Assert.Equal(0, Assert.Single(done.Rolls).Modifiers.SurgeSpent);
            return;
        }

        var treatment = Assert.Single(options, o => o.SurgeLabel == "救护");
        var preview = await red.Invoke<SurgePreview>("QuerySurgePreview",
            [new { choiceId = offered.Action.Choice.Id, surgeIds = new[] { treatment.Id } }], token);
        Assert.True(preview.Possible);
        Assert.Equal(1, preview.Estimate!.NetSurge);
        var add = Assert.Single(preview.Options!, o => o.Id == "0");
        Assert.True(add.Possible);
        Assert.Equal(preview.Estimate.NetDamage + 1, add.Estimate!.NetDamage);
        var original = CurrentRoom().PendingBatch!.Choice!;
        var pending = await red.Apply(SurgeList(offered, care.Id, treatment.Id), token);
        Assert.Equal(0, pending.Figures.Single(f => f.Id == ally).Damage);
        Assert.Equal(new[] { treatment.Id }, pending.Action.Choice!.NextSurgeIds);
        Assert.DoesNotContain(pending.Action.Choice.Options!, o => o.Id == treatment.Id);
        Assert.Equal(1, Assert.Single(pending.Rolls).Tally!.NetSurge);
        Assert.False(Exhausted(pending));

        // 旧程序可能存下已无对象的选项。用实战前一问的选项表，在当前局面复核两种提交方式。
        var now = CurrentRoom();
        var rules = new RuleBatchContext(now, now.Board, "p1", null, new RuleHooks(), now.PendingBatch!);
        var actions = BoardActions.ResumeAttack(rules);
        Assert.Throws<OperationError>(() => actions.SetSurgeOrder(rules, original, treatment.Id, null));
        Assert.Throws<OperationError>(() => actions.SetSurgeOrder(rules, original, treatment.Id, []));
        var changed = await red.Apply(Choose(pending, "0"), token);
        Assert.True(Assert.Single(changed.Rolls).Applied);
        Assert.False(Exhausted(changed));
        Assert.Equal(2, Assert.Single(changed.Rolls).Modifiers.SurgeSpent);

        await red.Apply(new { type = "undo" }, token);
        var replay = await red.Apply(attack, token);
        var selection = await red.Apply(SurgeList(replay, treatment.Id), token);
        Assert.Equal(ally, Assert.Single(selection.Action.Choice!.Options!).Id);
        var healed = await red.Apply(Choose(selection, ally), token);
        Assert.True(Exhausted(healed));
        Assert.Equal(1, Assert.Single(healed.Rolls).Modifiers.SurgeSpent);
        Assert.Equal(0, healed.Figures.Single(f => f.Id == ally).Damage);

        RoomState CurrentRoom() => app.Services.GetRequiredService<RoomStore>().LoadActive().Single(r => r.RoomId == room);
        static bool Exhausted(TableView table) => table.Zones.Single(z => z.Id == "p1-play").Cards.Single().Exhausted;
    }

    [Theory]
    [InlineData("legacy")]
    [InlineData("stop")]
    [InlineData("invalidated")]
    public async Task ReinforcementUnlocksNewSurgeOnlyWhenAskingAgain(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string adjacent = """
            {"kind":"adjacent","relation":"ally","objectKind":"figure","tags":["team"]}
            """;
        var newOption = Effect("signal", "unit", Unit, RuleTiming.AttackSurgeResolve,
            $$"""{"type":"choose","choiceId":"ally","source":{{adjacent}},"required":true,"prompt":"选择队员"}""",
            """{"type":"applyCondition","conditionId":"focused","target":{"kind":"context","selector":"choice.ally"}}""")
            with
            {
                Mode = "activated", NameZh = "支援", Cost = new("surge", 1),
                Conditions = new("hasTargets") { Target = JsonSerializer.Deserialize<TargetSpec>(adjacent, Database.Json) }
            };
        var reinforce = Effect("reinforce", "unit", Unit, RuleTiming.AttackSurgeSpend,
            """
            {"type":"choose","choiceId":"group","source":{"kind":"playerChoice","objectKind":"deploymentGroup",
             "deploymentState":"deployed","surgeDeployment":"reinforceAtPoint"},"required":true,"prompt":"选择小队"}
            """,
            """{"type":"deployWithSurge","groupRef":"choice.group","costKind":"reinforce","chooseDeploymentPoint":true}""")
            with { Mode = "activated", NameZh = "增援", Cost = new("surge", 1) };
        var otherOption = Effect("bonus", "unit", Unit, RuleTiming.AttackSurgeResolve,
            """{"type":"modifyRoll","roll":"attack","field":"damage","delta":1}""")
            with { Mode = "activated", NameZh = "加伤", Cost = new("surge", 1) };
        var room = await Create(http, token, [newOption, otherOption, reinforce], package => package with
        {
            Units = [.. package.Units.Select(u => u with
            {
                Figures = 1, Attack = new("ranged", ["aim"]), Defense = [], Surges = [new(2, 2, 0, "重击")]
            }), package.Units.Single(u => u.Id == Unit) with
                { Id = "team", Tags = ["team"], Figures = 2, Cost = 2, ReinforceCost = 2 },
                package.Units.Single(u => u.Id == Unit) with
                { Id = "cheap", Figures = 2, Cost = 2, ReinforceCost = 1 }],
            Conditions = [.. package.Conditions, new("focused", "专注", "green")],
            Scenarios = package.Scenarios.Select(s => s with
            {
                Zones = s.Zones.Select(z => z.Seat == "p1" ? z with { Cells = [[0, 1], [0, 3]] } : z).ToArray()
            }).ToArray(),
            Dice = package.Dice.Select(d => d.Id == "aim" ? d with
            {
                Faces = Enumerable.Repeat(new DieFace(1, 3, 5, 0, 0, 0, null), 6).ToArray()
            } : d).ToArray()
        }, mode: "campaign");
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var target = await Place(blue, "p2", 2, 1, token);
        var attacker = await Place(red, "p1", 1, 1, token);
        // 下单时有付得起的方案，实际选了较贵的组才需重问。
        var team = await MissingMember("team", 4);
        if (mode == "invalidated")
            await MissingMember("cheap", 5);

        async Task<GroupView> MissingMember(string unitDefId, int x)
        {
            var group = (await red.Apply(new { type = "group.create", unitDefId, owner = "p1" }, token)).Groups[^1];
            await red.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y = 1 }, token);
            await red.Apply(new { type = "figure.move", figureId = group.FigureIds[1], x, y = 2 }, token);
            await red.Apply(new { type = "figure.defeat", figureId = group.FigureIds[1] }, token);
            return group;
        }

        await blue.Apply(new { type = "activation.start", groupId = target.Id }, token);
        await blue.Apply(new { type = "activation.end" }, token);
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var attack = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] }
        }, token);
        var initial = attack.Action.Choice!.Options!;
        Assert.DoesNotContain(initial, o => o.SurgeLabel == "支援");
        var old = Assert.Single(initial, o => o.SurgeLabel == "加伤");
        var id = Assert.Single(initial, o => o.SurgeLabel == "增援").Id;
        var order = mode switch
        {
            "legacy" => Choose(attack, id),
            "stop" => SurgeList(attack, id),
            _ => SurgeList(attack, id, "0")
        };
        var group = await red.Apply(order, token);
        var location = await red.Apply(Choose(group, team.Id), token);
        var next = await red.Apply(Choose(location, "cell:0:1"), token);
        Assert.Contains(next.Figures, f => f.GroupId == team.Id && f.X == 0 && f.Y == 1);
        Assert.Equal(2, Assert.Single(next.Rolls).Modifiers.SurgeSpent);
        if (mode == "stop")
        {
            Assert.Null(next.Action.Choice);
            Assert.True(Assert.Single(next.Rolls).Applied);
            return;
        }
        var choice = next.Action.Choice!;
        Assert.Equal(mode == "invalidated" ? new[] { "0" } : null, choice.NextSurgeIds);
        Assert.Equal(old.Id, Assert.Single(choice.Options!, o => o.SurgeLabel == "加伤").Id);
        var added = Assert.Single(choice.Options!, o => o.SurgeLabel == "支援");
        Assert.Equal("3", added.Id);
        var select = await red.Apply(Choose(next, added.Id), token);
        var done = await red.Apply(Choose(select, team.FigureIds[1]), token);
        Assert.Contains("focused", done.Figures.Single(f => f.Id == team.FigureIds[1]).Conditions);
        Assert.Equal(3, Assert.Single(done.Rolls).Modifiers.SurgeSpent);
    }
}
