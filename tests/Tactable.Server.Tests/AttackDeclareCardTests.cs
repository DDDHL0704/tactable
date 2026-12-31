using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class AttackDeclareCardTests
{
    [Theory]
    [InlineData("p1", false, "use", false)]
    [InlineData("p1", false, "@skip", false)]
    [InlineData("p1", true, null, false)]
    [InlineData("p2", false, null, false)]
    [InlineData("p1", false, "use", true)]
    [InlineData("p1", false, "@skip", true)]
    public async Task InPlayCardMayBeExhaustedBeforeTheAttackRoll(
        string attackerSeat, bool exhausted, string? decision, bool canForceMiss)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        const string cardDefId = "p1-card-01";
        var response = canForceMiss
            ? """[{"type":"exhaust","card":"self"},{"type":"forceAttackMiss"}]"""
            : """[{"type":"exhaust","card":"self"},{"type":"modifyRoll","roll":"current","field":"block","delta":3}]""";
        var operations = JsonSerializer.Deserialize<EffectOp[]>(response, Database.Json)!;
        var effect = new EffectDef("field-drill", 1, new("card", cardDefId), "activated", [RuleTiming.AttackDeclare], operations)
        {
            NameZh = "临阵格挡",
            Conditions = new("compare") { Ref = "attack.attacker.seat", Operator = "eq", Value = JsonSerializer.SerializeToElement("p1") }
        };
        using var saved = await http.PutAsJsonAsync("/api/packages/declaration-test",
            demo with
            {
                Id = "declaration-test",
                Effects = [effect],
                Dice = demo.Dice.Select(die => die with
                {
                    Faces = Enumerable.Repeat(die.Pool == "attack"
                        ? new DieFace(1, 0, 6, 0, 0, 0, null)
                        : new DieFace(0, 0, 0, 0, 0, 0, null), 6).ToArray()
                }).ToArray()
            }, token);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: "declaration-test");
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);

        var redGroup = await Place(red, "p1", 1);
        var blueGroup = await Place(blue, "p2", 2);
        var instance = Card(await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = cardDefId }, token));
        if (exhausted)
            await red.Apply(new { type = "card.setExhausted", cardId = instance.Id, exhausted = true }, token);
        await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
        if (attackerSeat == "p2")
        {
            await red.Apply(new { type = "activation.end" }, token);
            await blue.Apply(new { type = "activation.start", groupId = blueGroup.Id }, token);
        }

        var (player, attacker, defender) = attackerSeat == "p1"
            ? (red, redGroup, blueGroup) : (blue, blueGroup, redGroup);
        var view = await player.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        if (decision is not null)
        {
            Assert.Empty(view.Rolls);
            Assert.False(Card(view).Exhausted);
            var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
            Assert.Equal("effect", choice.Kind);
            Assert.EndsWith("的「临阵格挡」？", choice.Prompt);
            Assert.StartsWith("要不要使用", choice.Prompt);
            Assert.Equal(new[] { "use", "@skip" }, choice.Options!.Select(option => option.Id));
            var opponent = await blue.View(item => item.Seq == view.Seq, token);
            Assert.Equal("p1", opponent.Action.WaitingFor);
            Assert.Null(opponent.Action.Choice?.Options);
            view = await Resolve(choice.Id!, decision, view.Seq);
        }

        if (view.Action.Choice is { Kind: "surge" } surges)
            view = await Resolve(surges.Id!, "finish", view.Seq);
        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        var forcedMiss = decision == "use" && canForceMiss;
        Assert.Equal(decision == "use" && !canForceMiss ? 3 : 0, roll.Modifiers.Block);
        Assert.Equal(forcedMiss ? "effect" : null, roll.MissReason);
        Assert.Equal(!forcedMiss, roll.Tally!.Hit);
        if (canForceMiss)
            Assert.Equal(forcedMiss, view.Figures.Single(figure => figure.Id == defender.FigureIds[0]).Damage == 0);
        Assert.Equal(exhausted || decision == "use", Card(view).Exhausted);

        if (decision == "use")
        {
            var undone = await red.Apply(new { type = "undo" }, token);
            Assert.Empty(undone.Rolls);
            Assert.False(Card(undone).Exhausted);
        }

        async Task<GroupView> Place(TableSession session, string seat, int x)
        {
            var created = await session.Apply(new { type = "group.create", unitDefId = seat + "-unit-1", owner = seat }, token);
            var group = created.Groups[^1];
            await session.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y = 1 }, token);
            return group;
        }

        Task<TableView> Resolve(string choiceId, string optionId, long seq) =>
            player.Apply(new { type = "choice.resolve", choiceId, optionId, seq, requestId = Guid.NewGuid().ToString("N") }, token);
    }

    private static CardView Card(TableView view) => Assert.Single(view.Zones.Single(zone => zone.Id == "p1-play").Cards);
}
