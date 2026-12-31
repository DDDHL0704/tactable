using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed partial class EffectRuntimeTests
{
    // 两个值故意不写骰池名，防止把文字当规则。第一个分支选防御骰。
    private const string PoolPicker = """
        {"type":"if","condition":{"type":"all","all":[
          {"type":"compare","ref":"attack.rerollable.attack","operator":"gt","value":0},
          {"type":"compare","ref":"attack.rerollable.defense","operator":"gt","value":0}]},
         "then":[
          {"type":"choose","choiceId":"pool","source":["甲","乙"],"required":false,"prompt":"选哪一池？"},
          {"type":"if","condition":{"type":"compare","ref":"choice.pool","operator":"eq","value":"甲"},
           "then":[{"type":"rerollDie","pool":"defense","count":1,"choose":"required"}]},
          {"type":"if","condition":{"type":"compare","ref":"choice.pool","operator":"eq","value":"乙"},
           "then":[{"type":"rerollDie","pool":"attack","count":1,"choose":"required"}]}],
         "else":[{"type":"rerollDie","pool":"attack","count":1,"choose":"optional"}]}
        """;

    private static async Task<(string Room, object Attack, TableView View)> BeginPoolReroll(TactableApp app,
        TableSession player, TableSession other, CancellationToken token, string picker = PoolPicker, bool defense = true,
        bool canReplace = false)
    {
        using var http = app.CreateClient();
        var room = await Create(http, token, [Effect("paired-roll", "unit", Unit, RuleTiming.AttackRoll, picker)],
            package => package with
            {
                Units = package.Units.Select(u => u with
                {
                    Health = 30, Size = new(1, 1), Attack = new("melee", ["strike", "strike"]),
                    Defense = defense ? ["guard"] : [], Surges = [], CanReplaceRerollDie = canReplace
                }).ToArray(),
                Dice = [.. package.Dice, package.Dice.Single(d => d.Id == "strike") with { Id = "extra" }]
            });
        await player.Join(room, "红方", "p1", token);
        await other.Join(room, "蓝方", "p2", token);
        var attacking = await Place(player, "p1", 1, 1, token);
        var target = await Place(other, "p2", 2, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacking.Id }, token);
        var attack = new
        {
            type = "attack.declare", attackerFigureId = attacking.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] }
        };
        return (room, attack, await player.Apply(attack, token));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(null)]
    public async Task PoolRerollUsesOneQuestionForEitherPoolOrSkip(int? index)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (room, attack, view) = await BeginPoolReroll(app, player, other, token);
        var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
        var roll = Assert.Single(view.Rolls);
        Assert.Equal("reroll", choice.Purpose);
        Assert.Equal("免费重掷哪一颗？", choice.Prompt);
        Assert.Equal(roll.Id, choice.RollId);
        Assert.Equal(new[] { "strike", "strike", "guard" }, roll.Dice.Select(d => d.DieId));
        Assert.Equal(new int?[] { 0, 1, 2, null }, choice.Options!.Select(o => o.DieIndex));
        Assert.Equal("跳过", choice.Options![^1].Label);
        var waiting = await other.View(v => v.Seq == view.Seq && v.Rolls.Count > 0, token);
        Assert.Null(waiting.Action.Choice!.Options);
        Assert.Null(waiting.Action.Choice.Purpose);
        Assert.Equal(0, waiting.Action.Choice.OptionCount);
        await using var restored = new TableSession(app, player.PlayerId);
        var pending = await restored.Connect(room, "红方", token);
        Assert.Equal(choice.Id, pending.Action.Choice!.Id);
        var answer = Choose(pending, choice.Options!.Single(o => o.DieIndex == index).Id);
        var done = await restored.Apply(answer, token);
        Assert.True((await restored.Do(answer, token)).Ok);
        var result = Assert.Single(done.Rolls);
        Assert.True(result.Applied);
        Assert.Null(done.Action.Choice);
        Assert.Equal(view.Seq, done.Seq);
        if (index is { } selected)
        {
            Assert.Equal(selected, Assert.Single(result.Steps!.Rerolls).DieIndex);
            Assert.True(result.Dice[selected].Rerolled);
            Assert.Single(result.Dice, die => die.Rerolled);
        }
        else
        {
            Assert.Empty(result.Steps!.Rerolls);
            Assert.Equal(roll.Dice, result.Dice);
        }
        var seen = await other.View(v => v.Rolls.Any(r => r.Applied), token);
        Assert.Equal(result.Dice, Assert.Single(seen.Rolls).Dice);
        Assert.Empty((await restored.Apply(new { type = "undo" }, token)).Rolls);
        var again = await restored.Apply(attack, token);
        Assert.Equal(roll.Dice, Assert.Single(again.Rolls).Dice);
        var replayed = await restored.Apply(Choose(again, again.Action.Choice!.Options!.Single(o => o.DieIndex == index).Id), token);
        Assert.Equal(result.Dice, Assert.Single(replayed.Rolls).Dice);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PoolRerollLegacyPoolOrDieChoiceResumesAtOriginalStep(bool poolChosen)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        TableView pending;
        string room;
        await using (var app = new TactableApp(storage.DataPath))
        {
            await using var player = new TableSession(app, playerId);
            await using var other = new TableSession(app);
            // 选池后还有额外动作，必须保留旧处理器和两问，分别停在两种旧待选上读档。
            var picker = PoolPicker.Replace("\"then\":[{\"type\":\"rerollDie\",\"pool\":\"defense\"",
                "\"then\":[{\"type\":\"recordAttackFlag\",\"key\":\"checked\"},{\"type\":\"rerollDie\",\"pool\":\"defense\"");
            (room, _, pending) = await BeginPoolReroll(app, player, other, token, picker);
            Assert.Contains("选哪一池", pending.Action.Choice!.Prompt);
            if (poolChosen)
                pending = await player.Apply(Choose(pending, "乙"), token);
        }
        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, playerId);
        var resumed = await restored.Connect(room, "红方", token);
        Assert.Equal(pending.Action.Choice!.Id, resumed.Action.Choice!.Id);
        Assert.Equal(Assert.Single(pending.Rolls).Dice, Assert.Single(resumed.Rolls).Dice);
        if (!poolChosen)
            resumed = await restored.Apply(Choose(resumed, "乙"), token);
        var options = resumed.Action.Choice!.Options!;
        Assert.Equal(new int?[] { 0, 1 }, options.Select(o => o.DieIndex));
        var done = await restored.Apply(Choose(resumed, options[1].Id), token);
        Assert.Equal(1, Assert.Single(Assert.Single(done.Rolls).Steps!.Rerolls).DieIndex);
    }

    [Fact]
    public async Task PoolRerollReplacementOnSecondMatchingDieSurvivesRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        TableView pending;
        string room;
        await using (var app = new TactableApp(storage.DataPath))
        {
            await using var player = new TableSession(app, playerId);
            await using var other = new TableSession(app);
            (room, _, pending) = await BeginPoolReroll(app, player, other, token, canReplace: true);
        }
        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, playerId);
        var resumed = await restored.Connect(room, "红方", token);
        Assert.Equal(pending.Action.Choice!.Id, resumed.Action.Choice!.Id);
        var change = Assert.Single(resumed.Action.Choice.Options!, o => o.DieIndex == 1 && o.DieId == "extra");
        var done = await restored.Apply(Choose(resumed, change.Id), token);
        var roll = Assert.Single(done.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(1, Assert.Single(roll.Steps!.Rerolls).DieIndex);
        Assert.Equal("extra", roll.Dice[1].DieId);
        Assert.Equal("strike", roll.Dice[0].DieId);
    }

    [Fact]
    public async Task PoolRerollKeepsSeparateChoicesWhenTheOpponentMustSelect()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var picker = PoolPicker.Replace("\"choose\":\"required\"", "\"choose\":\"required\",\"chooseSeat\":\"attack.target.owner\"");
        var (_, _, view) = await BeginPoolReroll(app, player, other, token, picker);
        Assert.Contains("选哪一池", view.Action.Choice!.Prompt);
        var waiting = await player.Apply(Choose(view, "乙"), token);
        Assert.Null(waiting.Action.Choice!.Options);
        var offered = await other.View(v => v.Action.Choice?.Purpose == "reroll", token);
        var options = offered.Action.Choice!.Options!;
        Assert.Equal(new int?[] { 0, 1 }, options.Select(o => o.DieIndex));
        var done = await other.Apply(Choose(offered, options[1].Id), token);
        Assert.Equal(1, Assert.Single(Assert.Single(done.Rolls).Steps!.Rerolls).DieIndex);
    }

    [Fact]
    public async Task PoolRerollLeavesTheSinglePoolFallbackAlone()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await BeginPoolReroll(app, player, other, token, defense: false);
        var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
        Assert.Equal(new int?[] { 0, 1, null }, choice.Options!.Select(o => o.DieIndex));
        Assert.True(Assert.Single((await player.Apply(Choose(view, "finish"), token)).Rolls).Applied);
    }
}
