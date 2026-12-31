using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

// 规则参考手册第 23 页。遭遇战受疲劳改为受伤害，控制方可以先弃牌堆顶的指令牌抵消。流血也走这一步。
public sealed class SkirmishStrainTests
{
    [Theory]
    [InlineData("action.move", 0, false, null, true)]
    [InlineData("action.move", 1, false, "1", false)]
    [InlineData("action.move", 1, false, "@skip", true)]
    [InlineData("action.move", 1, true, null, true)]
    [InlineData("action.move", 2, true, "2", false)]
    [InlineData("attack.declare", 1, false, "1", false)]
    [InlineData("attack.declare", 1, false, "@skip", true)]
    public async Task BleedingOffersDeckDiscardBeforeDefeatAndThenResumesTheActivation(
        string action, int deck, bool doubled, string? option, bool defeated)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u with
            {
                Size = new(1, 1), Figures = 1, Strain = null, Health = u.Id == "p1-unit-1" ? 1 : 20,
                Attack = new("melee", ["strike"]), Defense = ["guard"], Surges = []
            }).ToArray(),
            Conditions = [new("bleed", "流血", "#cc0000")],
            Cards = [.. demo.Cards, new CardDef("pressure", "压制", "upgrade", 1, null, null, null)
                { SkirmishUpgrade = new(null, "regular") { DoubleEnemyStrainDiscard = true } }],
            Effects =
            [
                new("refund", 1, new("card", "p1-card-01"), "triggered", [RuleTiming.CardDiscard],
                    [JsonSerializer.Deserialize<EffectOp>("""{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""", Database.Json)!])
            ]
        });
        var group = await game.Group("p1", 1);
        var ally = await game.Group("p1", 3);
        var enemy = await game.Group("p2", 1);
        var id = group.FigureIds[0];
        await game.Red.Apply(new { type = "figure.move", figureId = id, x = 1, y = 1 }, game.Token);
        await game.Red.Apply(new { type = "figure.move", figureId = ally.FigureIds[0], x = 1, y = 3 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = enemy.FigureIds[0], x = 2, y = 1 }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        for (var i = 1; i <= deck; i++)
            await game.Red.Apply(new { type = "card.add", defId = $"p1-card-0{i}", zoneId = "p1-deck" }, game.Token);
        // 已在弃牌区的同名牌不响应新一次弃置。
        await game.Red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-discard" }, game.Token);
        if (doubled)
            await game.Blue.Apply(new { type = "card.add", defId = "pressure", zoneId = "p2-play" }, game.Token);
        await game.Red.Apply(new { type = "figure.adjust", figureId = id, conditionsAdd = new[] { "bleed" } }, game.Token);
        var started = await game.Red.Apply(new { type = "activation.start", groupId = group.Id }, game.Token);
        Assert.Equal(2, started.Action.ActionsLeft);
        Task<TableView> Act() => game.Red.Apply(action == "action.move"
            ? new { type = action, figureId = id }
            : new { type = action, attackerFigureId = id, target = new { kind = "figure", id = enemy.FigureIds[0] } }, game.Token);

        var view = await Act();
        if (option is not null)
        {
            AssertPending(view);
            // 待选期间撤销，整个行动退回。重做后仍会再问。
            AssertUndone(await game.Red.Apply(new { type = "undo" }, game.Token));
            view = await Act();
            AssertPending(view);
            var blue = await game.Blue.View(v => v.Seq == view.Seq, game.Token);
            Assert.Null(blue.Action.Choice!.Options);
            Assert.Equal("choiceSeat", (await game.Blue.Do(new { type = "choice.resolve", choiceId = view.Action.Choice!.Id,
                optionId = option, seq = view.Seq, requestId = "对方代选" }, game.Token)).Code);

            await game.Restart();
            var restored = await game.Pending(game.Red, view);
            Assert.Equal(view.Action.Choice!.Id, restored.Action.Choice!.Id);
            view = await game.Choose(game.Red, restored, option);
            Assert.Equal(restored.Seq, view.Seq);
        }

        Assert.Null(view.Action.Choice);
        Assert.Equal(defeated, Figure(view).Defeated);
        var fromBleeding = view.Log.Where(l => !l.Undone && l.Seq == view.Seq).SelectMany(l => l.Changes ?? [])
            .Where(c => c.FigureId == id && c.Kind == "damage" && c.ConditionId == "bleed");
        if (defeated)
            Assert.Equal(1, Assert.Single(fromBleeding).Amount);
        else
            Assert.Empty(fromBleeding);
        var discarded = option is null or "@skip" ? 0 : deck;
        Assert.Equal(1 + discarded, Cards(view, "p1-discard").Length);
        Assert.Equal(discarded > 0 ? 1 : 0, view.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
        Assert.All(Cards(view, "p1-discard"), card => Assert.True(card.FaceUp));
        Assert.Equal(deck - discarded, view.Zones.Single(z => z.Id == "p1-deck").Count);
        if (!defeated)
        {
            // 接着用同一次激活剩下的行动。牌堆已空，这次流血直接结算伤害。
            Assert.Equal(0, Figure(view).Damage);
            Assert.Equal(id, view.Activation!.FigureId);
            Assert.Equal(1, view.Action.ActionsLeft);
            var next = await game.Red.Apply(new { type = "action.move", figureId = id }, game.Token);
            Assert.Null(next.Action.Choice);
            Assert.True(Figure(next).Defeated);
            await game.Red.Apply(new { type = "undo" }, game.Token);
        }
        AssertUndone(await game.Red.Apply(new { type = "undo" }, game.Token));

        void AssertPending(TableView pending)
        {
            var choice = pending.Action.Choice!;
            Assert.Equal([deck.ToString(), "@skip"], choice.Options!.Select(o => o.Id));
            Assert.Equal(id, choice.FigureId);
            Assert.Equal(new("condition", "bleed", "流血"), choice.Source);
            Assert.Equal(0, Figure(pending).Damage);
            Assert.Equal(1, pending.Action.ActionsLeft);
            Assert.All(pending.Rolls, roll => Assert.True(roll.Applied));
        }

        void AssertUndone(TableView undone)
        {
            Assert.Null(undone.Action.Choice);
            Assert.Equal(2, undone.Action.ActionsLeft);
            Assert.False(Figure(undone).Defeated);
            Assert.Equal(0, Figure(undone).Damage);
            Assert.Equal(deck, undone.Zones.Single(z => z.Id == "p1-deck").Count);
            Assert.Single(Cards(undone, "p1-discard"));
        }

        FigureView Figure(TableView v) => v.Figures.Single(f => f.Id == id);
        static CardView[] Cards(TableView v, string zone) => v.Zones.Single(z => z.Id == zone).Cards;
    }
}
