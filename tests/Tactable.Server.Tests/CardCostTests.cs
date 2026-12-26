using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Tests;

public sealed class CardCostTests
{
    private static EffectDef Read(string json) => JsonSerializer.Deserialize<EffectDef>(json, Database.Json)!;

    private static async Task<RoomState> Game(TactableApp app, params EffectDef[] effects)
    {
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var pack = demo with
        {
            Units = demo.Units.Select(u => u.Id == "p2-unit-3" ? u with { Health = 14, Strain = 4,
                Attributes = new() { ["strength"] = ["strike"] } } : u).ToArray(),
            Effects = effects
        };
        PackageValidation.Validate(pack);
        var room = new RoomState("room", "code", "测试房间", "campaign", pack, "supplies", DateTimeOffset.UtcNow, [],
            new(pack.Maps[0], 1, "p2"));
        var board = room.Board;
        var f = new FigureView("actor", "group", "p2", "p2-unit-3", "队长", 1, 1, 1, 1, 11, 0, [], [], false);
        board.Figures.Add(f);
        board.Groups.Add(new(f.GroupId, "p2", f.UnitDefId, "队长组", false, [f.Id]) { HeroId = "owner" });
        board.Zones.Add(new("p2-hero-owner", "p2", "play", "英雄牌区", "all",
            [new CardView("gear", "p2-card-01", true, false) { HeroId = "owner" }]));
        ActionEngine.StartFigure(board, new(f.GroupId, "p2", null, 2, []), f);
        return room;
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task DepletedCardOnlyFinishesItsOwnMarkedEffect(bool attack, bool sameCard)
    {
        await using var app = new TactableApp();
        var timing = attack ? RuleTiming.AttackAfter : RuleTiming.DeployAfter;
        var condition = attack
            ? """{"type":"all","all":[{"type":"compare","ref":"attack.flag.aid","operator":"eq","value":true}]}"""
            : """{"type":"compare","ref":"source.card","operator":"in","value":{"ref":"deploy.costCards"}}""";
        var followUp = Read($$$"""
          {"id":"aid","schemaVersion":1,"source":{"kind":"card","ref":"p2-card-01"},
           "mode":"triggered","timing":["{{{timing}}}"],"conditions":{{{condition}}},
           "operations":[{"type":"recover","resource":"damage","amount":1,"target":{"kind":"self"}}]}
          """);
        var unrelated = followUp with { Id = "other", Conditions = null };
        var room = await Game(app, followUp, unrelated);
        var board = room.Board;
        board.Interaction.ExhaustedCardIds.Add("gear");
        var source = sameCard ? "gear" : "other-gear";
        var rules = new RuleBatchContext(room, board, "p2", null, new RuleHooks(), new("aid"));
        EffectWindow window = attack
            ? new(AttackId: "strike", AttackFlags: [new("card", "p2-card-01", source, null, "aid")])
            : new(Values: new() { ["deploy.costCards"] = JsonSerializer.SerializeToElement(new[] { source }) });
        EffectRuntime.Enqueue(rules, timing, "aid", window);
        rules.Drain();
        Assert.Equal(sameCard ? 10 : 11, board.Figures.Single().Damage);
        Assert.Contains("gear", board.Interaction.ExhaustedCardIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestAfterDepletion(bool use)
    {
        await using var app = new TactableApp();
        var heal = Read("""
          {"id":"heal","schemaVersion":1,"source":{"kind":"card","ref":"p2-card-01"},
           "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":0,"exhaustForTask":true},
           "conditions":{"type":"compare","ref":"activation.figure","operator":"eq","value":{"ref":"source.figure"}},
           "operations":[{"type":"recover","resource":"damage","amount":5,"target":{"kind":"self"}}]}
          """);
        var bonus = Read("""
          {"id":"bonus","schemaVersion":1,"source":{"kind":"card","ref":"p2-card-01"},
           "mode":"triggered","timing":["rest.after"],
           "conditions":{"type":"all","all":[{"type":"compare","ref":"rest.figure","operator":"eq","value":{"ref":"source.figure"}},
             {"type":"cardState","ref":"source.card","state":"ready"}]},
           "operations":[{"type":"recover","resource":"damage","amount":1,"target":{"kind":"self"}}]}
          """);
        var room = await Game(app, heal, bonus);
        var board = room.Board;
        if (use)
        {
            var play = new RuleBatchContext(room, board, "p2", null, new RuleHooks(), new("deplete"));
            EffectRuntime.Activate(play, "heal");
            play.Drain();
        }
        var depleted = board.Interaction.ExhaustedCardIds.Contains("gear");
        Assert.Equal(use, depleted);
        var initial = board.Figures.Single().Damage;
        var before = FigureDamage.Rest(room, board, board.Figures.Single(), true).Damage;
        var rest = new RuleBatchContext(room, board, "p2", null, new RuleHooks(), new("rest"));
        EffectRuntime.AfterOperation(rest, "figure.rest", default, board.Activation);
        rest.Drain();
        var actual = board.Figures.Single().Damage;
        Assert.Equal(use ? 6 : 11, initial);
        Assert.Equal(use ? 2 : 7, before);
        Assert.Equal(use ? 2 : 6, actual);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OptionalPaymentHasOneQuestionAndStatesTheCost(bool pay)
    {
        await using var app = new TactableApp();
        var extra = Read("""
          {"id":"extra","schemaVersion":1,"source":{"kind":"card","ref":"p2-card-01"},
           "mode":"activated","timing":["test.beforeRoll"],"cost":{"amount":0,"strain":1,"optional":true},
           "conditions":{"type":"all","all":[{"type":"compare","ref":"test.figure","operator":"eq","value":{"ref":"source.figure"}},
             {"type":"compare","ref":"test.attribute","operator":"eq","value":"strength"}]},
           "operations":[{"type":"addDie","pool":"test","die":"strike","count":1}]}
          """);
        var training = Read("""
          {"id":"training","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
           "mode":"triggered","timing":["activation.start"],
           "operations":[{"type":"test","attribute":"strength","target":{"kind":"self"},"difficulty":1,
             "onSuccess":[{"type":"recover","resource":"damage","amount":1,"target":{"kind":"self"}}]}]}
          """);
        var room = await Game(app, training, extra);
        var batch = new RuleBatch("test");
        var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "actor", new(FigureId: "actor"));
        rules.Drain();
        var question = Assert.IsType<PendingChoice>(batch.Choice);
        var payment = Assert.Single(question.Options, option => option.Id != "@skip");
        Assert.Contains("1 点疲劳", payment.Label);
        Assert.Equal(0, room.Board.Figures[0].Strain);
        rules.Resolve(pay ? payment.Id : "@skip");
        rules.Drain();
        Assert.Null(batch.Choice);
        Assert.Equal(pay ? 2 : 1, Assert.Single(room.Board.Rolls).Dice.Length);
        Assert.Equal(pay ? 1 : 0, room.Board.Figures[0].Strain);
    }
}
