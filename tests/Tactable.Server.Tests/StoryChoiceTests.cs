using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryChoiceTests
{
    [Theory]
    [InlineData("share")]
    [InlineData("keep")]
    [InlineData("$skip")]
    public async Task HeroChoiceReportsOnlyTheSelectedPublicResult(string answer)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [
              {"id":"inspect","name":"查看私下线索","audience":"only:p2","when":{"type":"round","timing":"end"},
                "choice":{"seat":"p2","options":["share","keep"],"optional":true}},
              {"id":"share","name":"公开线索","story":{"text":"公开路线"},"mode":"manual","when":{"type":"manual"},
                "hint":{"text":"主持人备注"}},
              {"id":"keep","name":"保留线索","audience":"p1","story":{"text":"秘密后续"},"mode":"manual",
                "when":{"type":"manual"},"hint":{"text":"秘密备注"}}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "乙", token);
        await officer.Join(room, "甲", "p1", token);
        await hero.Apply(new { type = "round.end" }, token);
        var waiting = await officer.Apply(new { type = "round.statusDone" }, token);
        var ask = await hero.View(v => v.Action.Choice?.Kind == "story.event", token);
        var mine = await hero.Apply(Resolve(ask, answer), token);
        var other = await officer.View(v => v.ViewOrder > waiting.ViewOrder && v.Action.Choice is null, token);
        Assert.DoesNotContain(other.Story!.Events, e => e.Id == "inspect");
        Assert.DoesNotContain(other.Log, l => l.Text.Contains("私下线索") || l.Text.Contains("已跳过本次选择") || l.Text.Contains("你的选择已记录"));
        Assert.DoesNotContain(mine.Story!.Events, e => e.Id == "keep");
        Assert.DoesNotContain(mine.Log, l => l.Text.Contains("秘密后续") || l.Text.Contains("秘密备注"));
        if (answer == "share")
        {
            foreach (var view in new[] { mine, other })
            {
                Assert.Equal("公开路线", Assert.Single(view.Story!.Events, e => e.Id == "share").Text!.Text);
                Assert.Single(view.Log, l => l.Text.Contains("选择了「公开线索」"));
            }
        }
        else
        {
            Assert.DoesNotContain(other.Story.Events, e => e.Id == "share");
            Assert.DoesNotContain(mine.Story.Events, e => e.Id == "share");
            Assert.Contains(mine.Log, l => l.Text.Contains(answer == "$skip" ? "已跳过本次选择" : "你的选择已记录"));
            Assert.Equal(answer == "keep", other.Story.Events.Any(e => e.Id == "keep"));
        }
    }

    [Theory]
    [InlineData("all")]
    [InlineData("p1")]
    public async Task StoryOptionPointsOnlyToVisibleMarkerOrCarrier(string audience)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["figures"] = 1;
        package["tokens"]![1]!["kind"] = "objective";
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["defId"] = "beacon";
        scenario["tokens"]![0]!["audience"] = audience;
        var script = scenario["script"]!;
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"]}]""");
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[5,2]]}]
            """);
        script["regions"]!.AsArray().Add(JsonNode.Parse("""{"id":"hidden","name":"暗区","cells":[[8,4]],"hidden":true}"""));
        script["events"] = JsonNode.Parse("""
            [{"id":"plan","name":"选择方案","when":{"type":"round","timing":"end"},
              "choice":{"seat":"p2","options":["look","give","repair","place","secure","lock","apart","hidden-place","private-place","both"]}},
             {"id":"look","name":"查看","mode":"manual","when":{"type":"manual"},"hint":{"text":"查看"},
              "actions":[{"type":"token.flip","ref":"crate"}]},
             {"id":"give","name":"交给守卫","mode":"manual","when":{"type":"manual"},"hint":{"text":"交给守卫"},
              "actions":[{"type":"token.carry","ref":"crate","groupRef":"guard","index":1}]},
             {"id":"repair","name":"修补","mode":"manual","when":{"type":"manual"},"hint":{"text":"修补"},
              "actions":[{"type":"figure.adjust","groupRef":"guard","damage":-1}]},
             {"id":"place","name":"设置","mode":"manual","when":{"type":"manual"},"hint":{"text":"设置"},
              "actions":[{"type":"token.place","ref":"signal","defId":"beacon","x":5,"y":4}]},
             {"id":"lock","name":"关门","mode":"manual","when":{"type":"manual"},"hint":{"text":"关门"},
              "actions":[{"type":"object.set","target":{"kind":"door","doorId":"north"},"locked":true}]},
             {"id":"secure","name":"门边设岗","mode":"manual","when":{"type":"manual"},"hint":{"text":"门边设岗"},
              "actions":[{"type":"token.place","ref":"post","defId":"beacon","x":5,"y":4},
                         {"type":"object.set","target":{"kind":"door","doorId":"north"},"locked":true}]},
             {"id":"apart","name":"分区设岗","mode":"manual","when":{"type":"manual"},"hint":{"text":"分区设岗"},
              "actions":[{"type":"token.place","ref":"remote","defId":"beacon","x":3,"y":4},
                         {"type":"object.set","target":{"kind":"door","doorId":"north"},"locked":true}]},
             {"id":"hidden-place","name":"备用位置","mode":"manual","when":{"type":"manual"},"hint":{"text":"备用位置"},
              "actions":[{"type":"token.place","ref":"extra","defId":"beacon","x":8,"y":4}]},
             {"id":"private-place","name":"内部设置","mode":"manual","when":{"type":"manual"},"hint":{"text":"内部设置"},
              "actions":[{"type":"token.place","ref":"internal","defId":"beacon","x":4,"y":4,"audience":"p1"}]},
             {"id":"both","name":"两项都做","mode":"manual","when":{"type":"manual"},"hint":{"text":"两项都做"},
              "actions":[{"type":"token.flip","ref":"crate"},{"type":"figure.adjust","groupRef":"guard","damage":-1}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await officer.Join(room, "守卫", "p1", token);
        var marker = Assert.Single(initial.Tokens, t => !t.FaceUp);
        await hero.Apply(new { type = "round.end" }, token);
        var first = await officer.Apply(new { type = "round.statusDone", askConfirmation = true }, token);
        var waiting = await officer.Apply(Resolve(first, "finish"), token);
        Assert.Null(waiting.Action.Choice!.Options);
        var view = await hero.View(v => v.Action.Choice?.Kind == "story.event", token);
        var options = view.Action.Choice!.Options!;
        var look = options.Single(o => o.Id == "look");
        Assert.Equal(audience == "all" ? marker.Id : null, look.TokenId);
        Assert.Equal(audience == "all" ? marker.X : (int?)null, look.Cell?.X);
        Assert.Equal(audience == "all" ? marker.Y : (int?)null, look.Cell?.Y);
        var carrier = options.Single(o => o.Id == "give");
        Assert.Equal(5, carrier.Cell?.X);
        Assert.Equal(2, carrier.Cell?.Y);
        Assert.Null(carrier.TokenId);
        Assert.Equal(carrier.Cell, options.Single(o => o.Id == "repair").Cell);
        var place = options.Single(o => o.Id == "place");
        Assert.Equal(5, place.Cell?.X);
        Assert.Equal(4, place.Cell?.Y);
        Assert.Null(place.TokenId);
        var secure = options.Single(o => o.Id == "secure");
        Assert.Equal(place.Cell, secure.Cell);
        Assert.Null(secure.TokenId);
        Assert.Null(secure.Target);
        var door = options.Single(o => o.Id == "lock");
        Assert.Equal("door", door.Target?.Kind);
        Assert.Equal("north", door.Target?.Id);
        Assert.Null(options.Single(o => o.Id == "apart").Cell);
        Assert.Null(options.Single(o => o.Id == "hidden-place").Cell);
        Assert.Null(options.Single(o => o.Id == "private-place").Cell);
        Assert.Null(options.Single(o => o.Id == "both").Cell);
    }

    [Theory]
    [InlineData("all")]
    [InlineData("p1")]
    public async Task AreaChoicePointsToItsMarkerOnlyWhenVisibleToChooser(string audience)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["tokens"]![1]!["kind"] = "objective";
        var marker = package["scenarios"]![0]!["tokens"]![0]!;
        marker["defId"] = "beacon";
        marker["audience"] = audience;
        package["effects"] = JsonNode.Parse("""
            [{"id":"field","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","timing":["round.end"],"operations":[
                {"type":"choose","choiceId":"center","chooseSeat":"p2","required":true,"prompt":"选择范围中心",
                 "source":[{"id":"mission.token.crate","label":"补给点"}]},
                {"type":"forEachTarget","limit":8,"target":{"kind":"range","anchor":"choice.center","range":3,
                 "objectKind":"figure","seat":"p2"},"operations":[{"type":"recover","resource":"damage","amount":1,
                 "target":{"kind":"context","selector":"iteration.target"}}]}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await officer.Join(room, "守卫", "p1", token);
        var center = Assert.Single(initial.Tokens, t => !t.FaceUp);
        await hero.Apply(new { type = "round.end" }, token);
        var waiting = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Null(waiting.Action.Choice!.Options);
        var view = await hero.View(v => v.Action.Choice?.Options is not null, token);
        var option = Assert.Single(view.Action.Choice!.Options!);
        Assert.Equal(audience == "all" ? center.Id : null, option.TokenId);
        Assert.Equal(audience == "all" ? center.X : (int?)null, option.Cell?.X);
        Assert.Equal(audience == "all" ? center.Y : (int?)null, option.Cell?.Y);
    }

    [Fact]
    public async Task RejoiningSeatReceivesNextChoiceWhilePreviousSeatRetriesOnSameSequence()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [
              {"id":"delivery","name":"分发补给","when":{"type":"round","timing":"end"},
                "choice":{"seat":"p2","options":["receive"],"optional":true}},
              {"id":"receive","name":"领取补给","story":{"text":"领取补给"},"mode":"manual","when":{"type":"manual"},"hint":{"text":"领取"}}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        var heroId = Guid.NewGuid().ToString();
        var officerId = Guid.NewGuid().ToString();
        var room = await StoryEngineTests.Start(http, heroId, token);
        await using var hero = new TableSession(app, heroId);
        TableView second;
        object request;
        TableResult receipt;
        await using (var officer = new TableSession(app, officerId))
        {
            await using (var original = new TableSession(app, heroId))
            {
                await original.Connect(room, "运输队", token);
                await officer.Join(room, "守卫", "p1", token);
                await original.Apply(new { type = "round.end" }, token);
            }
            await officer.View(v => !v.Seats["p2"].Connected, token);
            var first = await officer.Apply(new { type = "round.statusDone", askConfirmation = true }, token);
            request = Resolve(first, "finish");

            // 以对方看到重新上线为准，不依赖两个连接的回执先后。
            var joining = hero.Connect(room, "运输队", token);
            await officer.View(v => v.Seats["p2"].Connected, token);
            receipt = await officer.Do(request, token);
            Assert.Equal(new TableResult(true, Seq: first.Seq), receipt);
            var joined = await joining;
            Assert.Equal(first.Seq, joined.Seq);
            Assert.Equal("p1", joined.Action.WaitingFor);
            Assert.Equal(new ChoiceView(2), joined.Action.Choice! with { Source = null });
            second = await hero.View(v => v.Action.Choice?.Kind == "story.event", token);
            Assert.Equal(joined.Seq, second.Seq);
            Assert.True(second.ViewOrder > joined.ViewOrder);
            Assert.NotEqual(first.Action.Choice!.Id, second.Action.Choice!.Id);
            Assert.Equal(new[] { "receive", "$skip" }, second.Action.Choice.Options!.Select(o => o.Id));
        }

        await using var retry = new TableSession(app, officerId);
        var waiting = await retry.Connect(room, "守卫", token);
        Assert.Equal("p2", waiting.Action.WaitingFor);
        Assert.Equal(new ChoiceView(2) { WaitText = "决定剧情" }, waiting.Action.Choice! with { Source = null });
        Assert.Equal(receipt, await retry.Do(request, token));
        Assert.Equal(receipt, await hero.Do(Resolve(second, "receive"), token));
        var finished = await hero.View(v => v.Action.Choice is null, token);
        Assert.Equal(second.Seq, finished.Seq);
        Assert.Equal(2, finished.Round);
        Assert.Single(finished.Story!.Events, e => e.Id == "receive");
        Assert.Single(finished.Log, entry => entry.Text.Contains("运输队选择了「领取补给」。"));
    }

    [Fact]
    public async Task RepeatingStoryChoiceSpendsItsSeatResourceUntilUnaffordable()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["setup"]!["trackers"] = JsonNode.Parse(
            """[{"id":"supplies","name":"补给","owner":"p1","value":2},{"id":"panic","name":"压力","value":0}]""");
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [
              {"id":"spend-supplies","name":"使用补给","when":{"type":"round","timing":"end"},
                "choice":{"seat":"p1","options":["spend-one"],"optional":true,"repeatResourceId":"supplies"}},
              {"id":"spend-one","name":"补给一次","mode":"manual","when":{"type":"manual"},"hint":{"text":"选择支付补给"},"resourceCost":1,
                "actions":[{"type":"tracker.adjust","id":"panic","delta":1}]}
            ]
            """);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["trackers"]!.AsArray().Add(JsonNode.Parse("""{"id":"bonus","name":"奖励","value":0}"""));
        package["effects"] = JsonNode.Parse("""
            [{"id":"bonus","schemaVersion":1,"source":{"kind":"scenario"},"mode":"script","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"spend-one"},
              "operations":[{"type":"resource","target":"p1","resourceId":"bonus","delta":1}]}]
            """);
        package["effects"]![0]!["source"]!["ref"] = package["scenarios"]![0]!["id"]!.GetValue<string>();
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        await hero.Apply(new { type = "round.end" }, token);
        var first = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal("spend-one", Assert.Single(first.Action.Choice!.Options!, option => option.Id != "$skip").Id);
        var second = await officer.Apply(Resolve(first, "spend-one"), token);
        Assert.Equal("spend-one", Assert.Single(second.Action.Choice!.Options!, option => option.Id != "$skip").Id);
        Assert.Equal(1, second.Trackers.Single(tracker => tracker.Id == "supplies").Value);
        Assert.Equal(1, second.Trackers.Single(tracker => tracker.Id == "panic").Value);

        var finished = await officer.Apply(Resolve(second, "spend-one", "repeat-spend-second"), token);
        Assert.Null(finished.Action.Choice);
        Assert.Equal(0, finished.Trackers.Single(tracker => tracker.Id == "supplies").Value);
        Assert.Equal(2, finished.Story!.Events.Count(entry => entry.Id == "spend-one"));
        Assert.Equal(2, finished.Trackers.Single(tracker => tracker.Id == "bonus").Value);
        Assert.Equal(2, finished.Trackers.Single(tracker => tracker.Id == "panic").Value);
        Assert.Equal(2, finished.Log.Count(line => line.Text.Contains("剧情支付")));
        var other = await hero.View(view => view.Seq == finished.Seq && view.Action.Choice is null, token);
        Assert.DoesNotContain(other.Log, line => line.Text.Contains("剧情支付"));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("unknown")]
    [InlineData("fixed")]
    [InlineData("no-choice")]
    public async Task RejectsInvalidDamageDiceForChosenFigure(string invalid)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var action = JsonNode.Parse("""
            {"type":"figure.adjust","chooseSeat":"p1","selector":{"seat":"p2"}}
            """)!.AsObject();
        var die = package["dice"]![0]!["id"]!.GetValue<string>();
        action["damageDice"] = invalid == "empty" ? new JsonArray() : new JsonArray(invalid == "unknown" ? "missing" : die);
        if (invalid == "fixed")
            action["damage"] = 1;
        if (invalid == "no-choice")
            action.Remove("chooseSeat");
        var item = JsonNode.Parse("""
            {"id":"volley","name":"远程齐射","mode":"manual","when":{"type":"manual"},"hint":{"text":"选择一枚棋子"}}
            """)!;
        item["actions"] = new JsonArray(action);
        package["scenarios"]![0]!["script"]!["events"] = new JsonArray(item);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, imported.StatusCode);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task StoryCanAskASeatToChooseAFigureForDamage(bool rollDamage, bool singleTarget)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [{"id":"volley","name":"远程齐射","mode":"manual","when":{"type":"manual"},
              "hint":{"text":"选择一枚棋子"},"actions":[{"type":"figure.adjust","chooseSeat":"p1",
                "selector":{"seat":"p2","match":"all"},"damage":2}]}]
            """);
        object? heroes = null;
        if (singleTarget)
        {
            var other = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-3")!.DeepClone();
            other["id"] = "other-hero";
            package["units"]!.AsArray().Add(other);
            package["scenarios"]![0]!["script"]!["events"]![0]!["actions"]![0]!["selector"]!["unitDefId"] = "p2-unit-3";
            heroes = new[]
            {
                new { id = "scout", unitDefId = "p2-unit-3", name = "巡线员" },
                new { id = "runner", unitDefId = "other-hero", name = "联络员" }
            };
        }
        if (rollDamage)
        {
            var item = package["scenarios"]![0]!["script"]!["events"]![0]!;
            item["audience"] = "p1";
            var action = item["actions"]![0]!.AsObject();
            action.Remove("damage");
            action["damageDice"] = new JsonArray("impact", "impact");
            package["dice"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"impact","name":"伤害骰","color":"#123456","pool":"attack",
                 "faces":[{"damage":1},{"damage":1},{"damage":1},{"damage":1},{"damage":1},{"damage":1}]}
                """));
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token, heroes: heroes);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var figures = initial.Figures.Where(figure => figure.Owner == "p2").Take(2).ToArray();
        Assert.Equal(2, figures.Length);
        await hero.Apply(new { type = "figure.move", figureId = figures[0].Id, x = 3, y = 2, reason = "布置棋子" }, token);
        await hero.Apply(new { type = "figure.move", figureId = figures[1].Id, x = 5, y = 2, reason = "布置棋子" }, token);

        var pending = await officer.Apply(new { type = "story.trigger", eventId = "volley" }, token);
        var selected = singleTarget ? figures.Single(f => f.UnitDefId == "p2-unit-3") : figures[0];
        var selectedName = initial.Groups.Single(g => g.Id == selected.GroupId).Label;
        var resolved = pending;
        if (!singleTarget)
        {
            var choice = Assert.IsType<ChoiceView>(pending.Action.Choice);
            Assert.Equal("story.adjustFigure", choice.Kind);
            Assert.Empty(pending.Rolls);
            resolved = await officer.Apply(new { type = "choice.resolve", choiceId = choice.Id,
                optionId = selected.Id, seq = pending.Seq, requestId = "select-figure" }, token);
        }
        if (rollDamage)
        {
            var roll = Assert.Single(resolved.Rolls);
            Assert.Equal(selected.Id, roll.TargetFigureId);
            Assert.Equal(2, roll.Dice.Length);
            var otherView = await hero.View(view => view.Seq == resolved.Seq, token);
            Assert.Empty(otherView.Rolls);
            Assert.DoesNotContain(otherView.Log, entry => entry.Text.Contains($"{selectedName}受到 2 点伤害"));
        }
        Assert.Contains(resolved.Log, entry => entry.Text.Contains($"{selectedName}受到 2 点伤害"));
        Assert.Equal(2, resolved.Figures.Single(figure => figure.Id == selected.Id).Damage);
        Assert.All(resolved.Figures.Where(f => f.Id != selected.Id), f => Assert.Equal(0, f.Damage));
        Assert.Null(resolved.Action.Choice);
        var restored = await officer.Apply(new { type = "undo" }, token);
        Assert.Empty(restored.Rolls);
        Assert.Equal(0, restored.Figures.Single(figure => figure.Id == selected.Id).Damage);
    }

    [Fact]
    public async Task RoundEndChoiceSurvivesRestartAndLocksDoorBeforeNextActivation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var heroId = Guid.NewGuid().ToString();
        var officerId = Guid.NewGuid().ToString();
        string room;
        TableView paused;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            await Import(http, "round.end");
            room = await StoryEngineTests.Start(http, heroId, token);
            await using var hero = new TableSession(app, heroId);
            await using var officer = new TableSession(app, officerId);
            await hero.Connect(room, "运输队", token);
            var initial = await officer.Join(room, "守卫", "p1", token);
            Assert.Equal("inspect", Assert.Single(initial.Story!.Pending!).Id);

            var opened = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
            Assert.True(opened.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
            await hero.Apply(new { type = "round.end" }, token);
            paused = await officer.Apply(new { type = "round.statusDone" }, token);
            Assert.Equal(1, paused.Round);
            Assert.True(paused.StatusEnding);
            Assert.Equal("status", paused.Phase);
            var choice = Assert.IsType<ChoiceView>(paused.Action.Choice);
            Assert.Equal("story.event", choice.Kind);
            Assert.Equal("仓库防守", choice.Prompt);
            Assert.Equal(new[] { "reinforce", "lock" }, choice.Options!.Select(option => option.Id));
            Assert.Equal(new Tactable.Geometry.Cell(6, 4), choice.Options!.Single(o => o.Id == "lock").Cell);
            Assert.NotNull(choice.Options!.Single(o => o.Id == "reinforce").TokenId);
            Assert.Equal("inspect", Assert.Single(paused.Story!.Pending!).Id);

            var waiting = await hero.View(view => view.Seq == paused.Seq, token);
            Assert.Equal("p1", waiting.Action.WaitingFor);
            Assert.True(waiting.StatusEnding);
            await using var observer = new TableSession(app);
            var observing = await observer.Connect(room, "旁观", token);
            Assert.True(observing.StatusEnding);
            Assert.Equal(0, observing.Action.Choice!.OptionCount);
            // 这个事件只有指挥官方知道，不能因为任务本身公开就提示剧情选择。
            Assert.Null(waiting.Action.Choice?.WaitText);
            Assert.Equal(new ChoiceView(0) { Source = choice.Source }, waiting.Action.Choice);
            Assert.Empty(waiting.Action.Available);
            Assert.Equal("choicePending", (await hero.Do(new { type = "round.end" }, token)).Code);
            Assert.Equal("choicePending", (await hero.Do(new { type = "activation.start",
                groupId = waiting.Groups.First(group => group.Owner == "p2").Id }, token)).Code);
            Assert.Equal("choicePending", (await officer.Do(new { type = "round.statusDone" }, token)).Code);
            Assert.Equal("choicePending", (await officer.Do(new { type = "story.trigger", eventId = "lock" }, token)).Code);
            Assert.Equal("choiceSeat", (await hero.Do(Resolve(paused), token)).Code);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var rejoined = new TableSession(restarted, officerId);
        var restored = await rejoined.Connect(room, "守卫", token);
        Assert.Equal(paused.Seq, restored.Seq);
        Assert.True(restored.StatusEnding);
        Assert.Equal(paused.Action.Choice!.Id, restored.Action.Choice!.Id);
        Assert.Equal(paused.Action.Choice.Options, restored.Action.Choice.Options);
        var finished = await rejoined.Apply(Resolve(restored), token);
        Assert.Equal(restored.Seq, finished.Seq);
        Assert.Equal(2, finished.Round);
        Assert.False(finished.StatusEnding);
        Assert.Null(finished.Action.Choice);
        Assert.True(Assert.Single(finished.Story!.Doors).Locked);
        Assert.False(finished.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        Assert.Contains(finished.Story.Events, item => item.Id == "after-lock" && item.Seq == finished.Seq);
        Assert.DoesNotContain(finished.Story.Events, item => item.Id == "reinforce");
        Assert.Equal("inspect", Assert.Single(finished.Story.Pending!).Id);

        var undone = await rejoined.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undone.Round);
        Assert.False(undone.StatusEnding);
        Assert.Equal("status", undone.Phase);
        Assert.Null(undone.Action.Choice);
        Assert.Null(Assert.Single(undone.Story!.Doors).Locked);
        Assert.True(undone.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        Assert.DoesNotContain(undone.Story.Events, item => item.Id is "defense" or "lock" or "after-lock");
        var repeated = await rejoined.Apply(new { type = "round.statusDone" }, token);
        Assert.NotEqual(restored.Action.Choice.Id, repeated.Action.Choice!.Id);
        await rejoined.Apply(Resolve(repeated), token);

        await using var nextHero = new TableSession(restarted, heroId);
        var next = await nextHero.Connect(room, "运输队", token);
        Assert.Contains(next.Action.Available, option => option.Type == "activation.start" && option.Enabled);
        var active = await nextHero.Apply(new { type = "activation.start",
            groupId = next.Groups.First(group => group.Owner == "p2").Id }, token);
        Assert.Equal(2, active.Round);
        Assert.True(Assert.Single(active.Story!.Doors).Locked);
        Assert.Contains(active.Story.Events, item => item.Id == "lock" && item.Seq < active.Seq);
    }

    [Fact]
    public async Task ActivationStartChoiceBlocksFurtherActionsAndLeavesManualEventsAvailable()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await Import(http, "activation.start");
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var opened = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
        var waiting = await hero.Apply(new { type = "activation.start",
            groupId = opened.Groups.First(group => group.Owner == "p2").Id }, token);
        Assert.Equal("p1", waiting.Action.WaitingFor);
        Assert.Equal("choicePending", (await hero.Do(new { type = "activation.end" }, token)).Code);

        var paused = await officer.View(view => view.Seq == waiting.Seq, token);
        var finished = await officer.Apply(Resolve(paused), token);
        Assert.Null(finished.Action.Choice);
        Assert.Equal(paused.Seq, finished.Seq);
        Assert.Contains(finished.Story!.Events, item => item.Id == "after-lock");
        Assert.Contains(finished.Log, entry => entry.Text.Contains("守卫选择了「锁门」。"));
        Assert.DoesNotContain(finished.Log, entry => entry.Text.Contains("手动触发，触发剧情「锁门」"));
        var visible = await hero.View(view => view.Seq == finished.Seq && view.Story?.Events.Any(item => item.Id == "lock") == true, token);
        Assert.Contains(visible.Log, entry => entry.Text.Contains("守卫选择了「锁门」。"));
        Assert.DoesNotContain(finished.Log, entry => entry.Text.Contains("after-lock"));
        Assert.DoesNotContain(visible.Log, entry => entry.Text.Contains("after-lock"));
        var inspected = await officer.Apply(new { type = "story.trigger", eventId = "inspect" }, token);
        Assert.Contains(inspected.Story!.Events, item => item.Id == "inspect");
        Assert.Contains(inspected.Log, entry => entry.Text.Contains("手动触发，触发剧情「检查补给箱」"));
    }

    [Fact]
    public async Task ChoiceLimitsSurviveRestartAndUndoRestoresAUse()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var heroId = Guid.NewGuid().ToString();
        var officerId = Guid.NewGuid().ToString();
        string room;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            var script = package["scenarios"]![0]!["script"]!;
            script["events"] = JsonNode.Parse("""
                [
                  {"id":"defense","name":"仓库防守","repeat":"eachMatch","when":{"type":"round","timing":"end"},
                    "choice":{"seat":"p1","options":["inspect","reinforce"]}},
                  {"id":"inspect","name":"检查补给箱","mode":"manual","maxUses":1,"when":{"type":"manual"},"hint":{"text":"检查"}},
                  {"id":"reinforce","name":"加强补给箱","mode":"manual","maxUses":2,"when":{"type":"manual"},"hint":{"text":"加强"}}
                ]
                """);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());
            room = await StoryEngineTests.Start(http, heroId, token);
            await using var hero = new TableSession(app, heroId);
            await using var officer = new TableSession(app, officerId);
            await hero.Connect(room, "运输队", token);
            await officer.Join(room, "守卫", "p1", token);
            var first = await RoundEnd(hero, officer, token);
            Assert.Equal(new[] { "inspect", "reinforce" }, first.Action.Choice!.Options!.Select(option => option.Id));
            await officer.Apply(Resolve(first, "inspect"), token);
            var second = await RoundEnd(hero, officer, token);
            Assert.Equal("reinforce", Assert.Single(second.Action.Choice!.Options!).Id);
            await officer.Apply(Resolve(second, "reinforce"), token);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var rejoinedHero = new TableSession(restarted, heroId);
        await using var rejoined = new TableSession(restarted, officerId);
        await rejoinedHero.Connect(room, "运输队", token);
        await rejoined.Connect(room, "守卫", token);
        var third = await RoundEnd(rejoinedHero, rejoined, token);
        Assert.Equal("reinforce", Assert.Single(third.Action.Choice!.Options!).Id);
        await rejoined.Apply(Resolve(third, "reinforce"), token);

        await rejoined.Apply(new { type = "undo" }, token);
        var retried = await rejoined.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal("reinforce", Assert.Single(retried.Action.Choice!.Options!).Id);
        await rejoined.Apply(Resolve(retried, "reinforce"), token);
        var fourth = await RoundEnd(rejoinedHero, rejoined, token);
        Assert.Equal(5, fourth.Round);
        Assert.Null(fourth.Action.Choice);
        Assert.Single(fourth.Story!.Events, item => item.Id == "inspect");
        Assert.Equal(2, fourth.Story.Events.Count(item => item.Id == "reinforce"));
    }

    [Fact]
    public async Task OptionalChoiceFiltersConditionsAndChargesExtraOnlyAfterSelection()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var heroId = Guid.NewGuid().ToString();
        var officerId = Guid.NewGuid().ToString();
        string room;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            var script = package["scenarios"]![0]!["script"]!;
            script["setup"]!["actions"] = JsonNode.Parse("""
                [{"type":"tracker.set","id":"threat","value":7},{"type":"tracker.set","id":"threat-level","value":0}]
                """);
            script["regions"] = JsonNode.Parse("""[{"id":"depot","name":"仓库","cells":[[5,4],[6,4]]}]""");
            script["events"] = JsonNode.Parse("""
                [
                  {"id":"defense","name":"仓库防守","repeat":"eachMatch","when":{"type":"round","timing":"end"},
                    "choice":{"seat":"p1","options":["inspect","reinforce","guard","signal"],"optional":true,"extraThreatCost":2}},
                  {"id":"inspect","name":"检查补给箱","mode":"manual","maxUses":1,"threatCost":3,
                    "when":{"type":"manual"},"hint":{"text":"检查"},
                    "actions":[{"type":"deploy","groupRef":"guard","placement":{"seat":"p1","regionId":"depot"}}]},
                  {"id":"reinforce","name":"加强补给箱","mode":"manual","maxUses":1,"threatCost":2,
                    "when":{"type":"event","eventId":"inspect","timing":"now"},"hint":{"text":"加强"}},
                  {"id":"guard","name":"加强守卫","mode":"manual","threatCost":8,
                    "when":{"type":"manual"},"hint":{"text":"加强守卫"}},
                  {"id":"signal","name":"发出信号","mode":"manual",
                    "when":{"type":"event","eventId":"guard"},"hint":{"text":"发信号"}}
                ]
                """);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());
            room = await StoryEngineTests.Start(http, heroId, token);
            await using var hero = new TableSession(app, heroId);
            await using var officer = new TableSession(app, officerId);
            await hero.Connect(room, "运输队", token);
            await officer.Join(room, "守卫", "p1", token);

            var first = await RoundEnd(hero, officer, token);
            Assert.Equal(new[] { "inspect", "$skip" }, first.Action.Choice!.Options!.Select(option => option.Id));
            var skipped = await officer.Apply(Resolve(first, "$skip"), token);
            Assert.Equal(7, skipped.Trackers.Single(item => item.Id == "threat").Value);
            Assert.DoesNotContain(skipped.Story!.Events, item => item.Id == "inspect");
            await officer.Apply(new { type = "undo" }, token);

            var retried = await officer.Apply(new { type = "round.statusDone" }, token);
            var placement = await officer.Apply(Resolve(retried, "inspect"), token);
            Assert.Equal("story.placeCell", placement.Action.Choice!.Kind);
            var followUp = await officer.Apply(Resolve(placement, placement.Action.Choice.Options![0].Id), token);
            Assert.Equal(first.Round, followUp.Round);
            Assert.Equal(4, followUp.Trackers.Single(item => item.Id == "threat").Value);
            var heroView = await hero.View(view => view.Seq == followUp.Seq
                && view.Trackers.Single(item => item.Id == "threat").Value == 4, token);
            var payment = Assert.Single(heroView.Log.Where(line => !line.Undone && line.Text.Contains("7 → 4"))
                .SelectMany(line => line.Changes ?? []), change => change.Resource == "threat");
            Assert.Equal(-3d, payment.Delta);
            Assert.True(payment.Order > 0);
            Assert.Equal(new[] { "reinforce", "$skip" }, followUp.Action.Choice!.Options!.Select(option => option.Id));
            Assert.Contains("4 威胁", followUp.Action.Choice.Options![0].Label);
            Assert.Equal("仓库防守", first.Action.Choice.Prompt);
            Assert.Equal("仓库防守，再选一项", followUp.Action.Choice.Prompt);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var rejoined = new TableSession(restarted, officerId);
        var restored = await rejoined.Connect(room, "守卫", token);
        var finished = await rejoined.Apply(Resolve(restored, "reinforce"), token);
        Assert.Equal(restored.Seq, finished.Seq);
        Assert.Equal(restored.Round + 1, finished.Round);
        Assert.Null(finished.Action.Choice);
        Assert.Equal(0, finished.Trackers.Single(item => item.Id == "threat").Value);
        var surcharge = Assert.Single(finished.Log.Where(line => !line.Undone && line.Text.Contains("4 → 0"))
            .SelectMany(line => line.Changes ?? []), change => change.Resource == "threat");
        Assert.Equal(-4d, surcharge.Delta);
        Assert.True(surcharge.Order > 0);
        Assert.Single(finished.Story!.Events, item => item.Id == "inspect");
        Assert.Single(finished.Story.Events, item => item.Id == "reinforce");

        var undone = await rejoined.Apply(new { type = "undo" }, token);
        Assert.Equal("story.placeCell", undone.Action.Choice!.Kind);
        Assert.Equal(4, undone.Trackers.Single(item => item.Id == "threat").Value);
        undone = await rejoined.Apply(new { type = "undo" }, token);
        Assert.Equal(7, undone.Trackers.Single(item => item.Id == "threat").Value);
        Assert.DoesNotContain(undone.Story!.Events, item => item.Id is "inspect" or "reinforce");
        var offeredAgain = await rejoined.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal("inspect", offeredAgain.Action.Choice!.Options![0].Id);
    }

    private static async Task<TableView> RoundEnd(TableSession hero, TableSession officer, CancellationToken token)
    {
        await hero.Apply(new { type = "round.end" }, token);
        return await officer.Apply(new { type = "round.statusDone" }, token);
    }

    private static object Resolve(TableView view, string optionId = "lock", string? requestId = null) => new
    {
        type = "choice.resolve", choiceId = view.Action.Choice!.Id, seq = view.Seq,
        optionId, requestId = requestId ?? $"{optionId}-{view.Seq}"
    };

    private static async Task Import(HttpClient http, string timing)
    {
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"]}]""");
        script["events"] = JsonNode.Parse($$$"""
            [
              {"id":"defense","name":"仓库防守","when":{"type":"all","conditions":[
                {"type":"timing","timing":"{{{timing}}}"},{"type":"door","doorId":"north","state":"open"}]},
                "choice":{"seat":"p1","options":["reinforce","lock"]}},
              {"id":"reinforce","name":"加强补给箱","mode":"manual","when":{"type":"manual"},"hint":{"text":"增加生命"},
                "actions":[{"type":"object.set","target":{"kind":"token","ref":"crate"},"attackable":{"health":7}}]},
              {"id":"lock","name":"锁门","mode":"manual","when":{"type":"manual"},"hint":{"text":"关闭并锁门"},
                "actions":[{"type":"door.set","doorId":"north","state":"closed"},
                  {"type":"object.set","target":{"kind":"door","doorId":"north"},"locked":true}]},
              {"id":"after-lock","when":{"type":"all","conditions":[
                {"type":"timing","timing":"{{{timing}}}"},{"type":"event","eventId":"lock","timing":"now"}]}},
              {"id":"inspect","name":"检查补给箱","mode":"manual","when":{"type":"manual"},"hint":{"text":"随时检查"}}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());
    }
}
