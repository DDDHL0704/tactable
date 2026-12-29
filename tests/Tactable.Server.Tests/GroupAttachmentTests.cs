using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Tests;

public sealed class GroupAttachmentTests
{
    [Fact]
    public async Task PublicSpeedBonusesFollowTagsAndCountAnEquippedGroupOnce()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var training = new CardDef("training", "训练", "战术", null, null, null, "p1")
            { FigureSpeedBonus = new(1, "p1", "scout") };
        var equipment = training with { Id = "equipment", FigureSpeedBonus = new(1, RequiresAttachment: true) };
        var unit = demo.Units.First(u => u.Id == "p1-unit-1") with { Tags = ["scout"] };
        var package = demo with
        {
            Cards = [.. demo.Cards, training, equipment],
            Units = [.. demo.Units.Select(u => u.Id == unit.Id ? unit : u)]
        };
        PackageValidation.Validate(package);
        var room = new RoomState("test-room", "code", "测试房间", "skirmish",
            package, demo.Scenarios[0].Id, DateTimeOffset.UtcNow, [], new(demo.Maps[0], 1, "p1"));
        var board = room.Board;
        var figure = new FigureView("first", "patrol", "p1", unit.Id, "步兵", 0, 0, 1, 1, 0, 0, [], [], false);
        board.Groups.Add(new(figure.GroupId, "p1", unit.Id, "巡逻组", false, [figure.Id]));
        board.Figures.Add(figure);
        var play = board.Zones.Single(z => z.Id == "p1-play");
        var basis = ActionEngine.Speed(room, board, figure);
        play.Cards.Add(new("drill", training.Id, true, true));
        play.Cards.Add(new("gear", equipment.Id, true, false));
        play.Cards.Add(new("copy", training.Id, true, false));
        Assert.Equal(basis + 1, ActionEngine.Speed(room, board, figure));
        play.Cards[2] = play.Cards[2] with { FaceUp = false };
        Assert.Equal(basis + 1, ActionEngine.Speed(room, board, figure));
        Assert.Equal(basis, ActionEngine.Speed(room, board, figure with { Owner = "p2" }));
        var effect = new EffectDef("probe", 1, new("unit", unit.Id), "triggered", [RuleTiming.ActivationStart], []);
        var source = new ActiveEffect("probe", RuleHookScope.P1, 0, effect, "训练", "p1", figure.Id);
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), new("attach"));
        var execution = new EffectExecution(rules, new(source, new(RuleTiming.ActivationStart, "activation", null), new("p1", figure.Id)));
        var check = new ConditionExpr("hasTargets") { Target = new("self") { HasGroupAttachment = true } };
        Assert.False(execution.Matches(check));
        var plate = new CardView("plate", demo.Cards[0].Id, true, false) { AttachedToGroupId = figure.GroupId };
        play.Cards.Add(plate with { Id = "inactive", Disabled = true });
        Assert.False(execution.Matches(check));
        play.Cards.Add(plate);
        play.Cards.Add(plate with { Id = "spare" });
        Assert.True(execution.Matches(check));
        Assert.Equal(basis + 2, ActionEngine.Speed(room, board, figure));
        Assert.Equal(basis + 1, ActionEngine.Speed(room, board, figure with { GroupId = "other" }));
        board.Interaction.ExhaustedCardIds.Add("drill");
        Assert.Equal(basis + 1, ActionEngine.Speed(room, board, figure));
        GroupAttachments.Return(board, figure.GroupId);
        Assert.False(execution.Matches(check));
        Assert.Equal(basis, ActionEngine.Speed(room, board, figure));
    }

    [Fact]
    public void SupplyAttachmentFollowsOwnerWithoutRequiringNeutralPlayZone()
    {
        var board = new BoardState(new MapDef("test", "测试", 2, 2, ["..", ".."], [], null), 1, "p1")
        {
            Zones = RoomState.CreateZones()
        };
        var group = new GroupView("group", "p1", "unit", "步兵", false, ["figure"]);
        var figure = new FigureView("figure", group.Id, "p1", "unit", "步兵", 0, 0, 1, 1, 0, 0, [], [], false);
        var attached = new CardView("supply", "护板", true, false)
        {
            SupplyAttachment = true,
            AttachedToGroupId = group.Id
        };
        board.Groups.Add(group);
        board.Figures.Add(figure);
        board.Zones.Single(zone => zone.Id == "p1-play").Cards.Add(attached);

        GroupAttachments.SetOwner(board, group, "p2");

        Assert.Equal("p2", board.Groups.Single().Owner);
        Assert.Equal("p2", board.Figures.Single().Owner);
        Assert.Contains(attached, board.Zones.Single(zone => zone.Id == "p2-play").Cards);

        GroupAttachments.SetOwner(board, board.Groups.Single(), "neutral");

        Assert.Equal("neutral", board.Groups.Single().Owner);
        Assert.Equal("neutral", board.Figures.Single().Owner);
        Assert.DoesNotContain(board.Zones.SelectMany(zone => zone.Cards), card => card.Id == attached.Id);
        Assert.DoesNotContain(attached.Id, board.Interaction.ExhaustedCardIds);
    }

    [Fact]
    public void SupplyAttachmentReturnsOnlyWhenTheWholeGroupLeavesPlay()
    {
        var board = new BoardState(new MapDef("test", "测试", 2, 2, ["..", ".."], [], null), 1, "p1")
        {
            Zones = RoomState.CreateZones()
        };
        var group = new GroupView("group", "p1", "unit", "步兵", false, ["first", "second"]);
        board.Groups.Add(group);
        board.Figures.Add(new FigureView("first", group.Id, "p1", "unit", "步兵 1", 0, 0, 1, 1, 0, 0, [], [], false));
        board.Figures.Add(new FigureView("second", group.Id, "p1", "unit", "步兵 2", null, null, 1, 1, 0, 0, [], [], false));
        var attached = new CardView("supply", "护板", true, false)
        {
            SupplyAttachment = true,
            AttachedToGroupId = group.Id
        };
        board.Zones.Single(zone => zone.Id == "p1-play").Cards.Add(attached);

        Assert.False(GroupAttachments.OffMap(board, group.Id));
        Assert.Contains(attached, board.Zones.Single(zone => zone.Id == "p1-play").Cards);

        board.Figures[0] = board.Figures[0] with { X = null, Y = null };
        Assert.True(GroupAttachments.OffMap(board, group.Id));
        GroupAttachments.ReturnSupply(board, group.Id);
        Assert.DoesNotContain(attached, board.Zones.SelectMany(zone => zone.Cards));
    }

    [Theory]
    [InlineData("hidden")]
    [InlineData("stun")]
    public async Task AttachmentProtectsOnlyTheCurrentGroupWhileInPlay(string id)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var attachment = new CardDef("keeper", "训练护具", "小组装备", null, null, null, "p1")
            { RetainAttachedConditionId = id };
        var package = demo with
        {
            Cards = [.. demo.Cards, attachment],
            Effects = [new("equip", 1, new("card", attachment.Id) { GroupAttachment = "available" },
                "triggered", [RuleTiming.DeployAfter], [JsonSerializer.Deserialize<EffectOp>(
                    """{"type":"attachToGroup"}""", Database.Json)!])],
            Conditions = [.. demo.Conditions.Where(c => c.Id != id), new(id, "训练状态", "#bb2222")]
        };
        PackageValidation.Validate(package);
        Assert.Throws<InvalidDataException>(() => PackageValidation.Validate(package with
        {
            Cards = [.. demo.Cards, attachment with { RetainAttachedConditionId = "absent" }]
        }));
        var room = new RoomState("test-room", "code", "测试房间", "skirmish",
            package, demo.Scenarios[0].Id, DateTimeOffset.UtcNow, [], new(demo.Maps[0], 1, "p1"));
        var board = room.Board;
        var unit = new FigureView("first", "patrol", "p1", "p1-unit-1", "步兵", 0, 0, 1, 1, 0, 0, [], [], false);
        var other = unit with { Id = "other", GroupId = "other-group", X = 1 };
        var group = new GroupView(unit.GroupId, "p1", unit.UnitDefId, "巡逻组", false, [unit.Id]);
        board.Figures.AddRange([unit, other]);
        board.Groups.Add(group);
        var play = board.Zones.Single(zone => zone.Id == "p1-play");
        var card = new CardView("keeper-instance", attachment.Id, true, true);
        play.Cards.Add(card);
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), new("attach"));
        GroupAttachments.Attach(rules, group, (play, 0, card), null, new(Seat: "p1"));
        rules.Drain();
        unit = FigureDamage.AddCondition(rules, unit.Id, id);
        FigureDamage.AddCondition(rules, other.Id, id);
        var effect = new EffectDef("exchange", 1, new("unit", unit.UnitDefId), "triggered", [RuleTiming.ActivationStart], []);
        var source = new ActiveEffect("exchange", RuleHookScope.P1, 0, effect, "训练", "p1", unit.Id);
        var window = new EffectWindow("p1", unit.Id, Values: EffectRuntime.Fields(("activation.figure", unit.Id)));
        var execution = new EffectExecution(rules, new(source, new(RuleTiming.ActivationStart, "activation", null), window));
        var check = new ConditionExpr("canDiscardCondition") { Ref = "activation.figure", State = id };
        Assert.False(execution.Matches(check));
        Assert.Same(unit, FigureDamage.RemoveCondition(rules, unit.Id, id));
        Assert.Empty(FigureDamage.RemoveCondition(rules, other.Id, id).Conditions);
        if (id == "hidden")
        {
            var snapshot = FigureConditionHooks.CaptureRoll(rules, unit.Id, ConditionRollRole.Attack);
            Assert.Equal(1, snapshot.Modifier.Surge);
            FigureConditionHooks.ResolveRoll(rules, unit.Id, snapshot);
            Assert.Contains(id, board.Figures[0].Conditions);
            board.Interaction.ExhaustedCardIds.Add(card.Id);
            Assert.True(execution.Matches(check));
            FigureConditionHooks.ResolveRoll(rules, unit.Id, snapshot);
            Assert.Empty(board.Figures[0].Conditions);
            GroupAttachments.Return(board, group.Id);
            var deployed = new RuleTrigger(RuleTiming.DeployAfter, "next",
                JsonSerializer.SerializeToElement(new EffectWindow("p1", unit.Id), Database.Json));
            Assert.Empty(EffectRuntime.Discover(rules, deployed));
            board.Interaction.ExhaustedCardIds.Clear();
            Assert.Single(EffectRuntime.Discover(rules, deployed));
        }
        else
        {
            Assert.Empty(FigureConditionHooks.Discardable(board, package, unit));
            Assert.Throws<OperationError>(() => FigureConditionHooks.Discard(board, package, unit, id));
            GroupAttachments.Return(board, group.Id);
            Assert.True(execution.Matches(check));
            Assert.Empty(FigureConditionHooks.Discard(board, package, unit, id).Conditions);
        }
    }

    [Fact]
    public async Task AttachmentSuppressesOnlyItsGroupAcrossRoundsAndReinforcements()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        const string unitId = "p1-unit-1";
        const string abilityId = "patrol-training";
        var attachment = new CardDef("harness", "负重带", "小组装备", null, null, null, "p1");
        var ability = new EffectDef(abilityId, 1, new("unit", unitId), "triggered", [RuleTiming.ActivationStart],
            [JsonSerializer.Deserialize<EffectOp>("""{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""", Database.Json)!]);
        var suppress = new EffectDef("harness-effect", 1, new("card", attachment.Id) { GroupAttachment = "attached" },
            "triggered", [RuleTiming.GroupAttached],
            [JsonSerializer.Deserialize<EffectOp>("""
                {"type":"suppressAbilities","effectIds":["patrol-training"],"duration":{"type":"attachment"}}
                """, Database.Json)!]);
        var package = demo with { Cards = [.. demo.Cards, attachment], Effects = [ability, suppress] };
        PackageValidation.Validate(package);

        var room = new RoomState("test-room", "code", "测试房间", "skirmish",
            package, demo.Scenarios[0].Id, DateTimeOffset.UtcNow, [], new(demo.Maps[0], 1, "p1"));
        var board = room.Board;
        var first = new FigureView("first", "patrol", "p1", unitId, "步兵 1", 0, 0, 1, 1, 0, 0, [], [], false);
        var other = first with { Id = "other", GroupId = "other-patrol", X = 1 };
        var group = new GroupView(first.GroupId, "p1", unitId, "巡逻组", false, [first.Id, "reinforcement"]);
        board.Figures.AddRange([first, other]);
        board.Groups.Add(group);
        var play = board.Zones.Single(zone => zone.Id == "p1-play");
        var card = new CardView("harness-instance", attachment.Id, true, false);
        play.Cards.Add(card);
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), new("attach"));

        GroupAttachments.Attach(rules, group, (play, 0, card), null, new(Seat: "p1"));
        rules.Drain();

        Assert.False(HasAbility(first));
        Assert.True(HasAbility(other));

        board.Round++;
        EffectRuntime.Expire(room, board);
        var reinforcement = first with { Id = "reinforcement", X = 2 };
        board.Figures.Add(reinforcement);
        Assert.False(HasAbility(first));
        Assert.False(HasAbility(reinforcement));

        GroupAttachments.Return(board, group.Id);
        Assert.True(HasAbility(first));
        Assert.True(HasAbility(reinforcement));
        EffectRuntime.Expire(room, board);
        Assert.Empty(board.Effects.SuppressedAbilities);

        bool HasAbility(FigureView figure)
        {
            var data = JsonSerializer.SerializeToElement(new EffectWindow("p1", figure.Id), Database.Json);
            var trigger = new RuleTrigger(RuleTiming.ActivationStart, "probe", data, "p1");
            return EffectRuntime.Discover(rules, trigger).Any(effect =>
                effect.FigureId == figure.Id && effect.Definition.Id == abilityId);
        }
    }

    [Fact]
    public async Task SupplyAttachmentsSwitchByGroupAndUndoRestoresTheOldEffect()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo", token))!;
        AddSupplyAttachments(package, "p1-unit-1", "p2-unit-1");
        using var saved = await http.PutAsJsonAsync("/api/packages/demo", package, token);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);

        async Task<(GroupView Group, TableView View)> Deploy(TableSession player, string seat, int y)
        {
            var created = await player.Apply(new { type = "group.create", owner = seat, unitDefId = $"{seat}-unit-1" }, token);
            var group = created.Groups.Last();
            var view = created;
            for (var i = 0; i < group.FigureIds.Length; i++)
            {
                Assert.Null(view.Action.Choice);
                view = await player.Apply(new { type = "figure.move", figureId = group.FigureIds[i], x = i + 1, y }, token);
            }
            return (group, view);
        }

        var (first, opened) = await Deploy(red, "p1", 1);
        Assert.Equal(new[] { "plating", "visor", "@skip" }, ChoiceIds(opened));
        var blueWaiting = await blue.View(view => view.Seq == opened.Seq, token);
        Assert.Null(blueWaiting.Action.Choice?.Options);
        var plated = await Resolve(red, opened, "plating", token);
        var original = SupplyCard(plated, first);
        Assert.All(plated.Figures.Where(figure => figure.GroupId == first.Id), figure => Assert.NotNull(figure.Health));
        var (second, sameSeat) = await Deploy(red, "p1", 2);
        Assert.Equal(new[] { "visor", "@skip" }, ChoiceIds(sameSeat));
        await Resolve(red, sameSeat, "@skip", token);

        var (other, otherSeat) = await Deploy(blue, "p2", 0);
        Assert.Equal(new[] { "plating", "visor", "@skip" }, ChoiceIds(otherSeat));
        await Resolve(blue, otherSeat, "plating", token);
        var next = await red.Apply(new { type = "round.end" }, token);
        // 第二轮由蓝方先手，红方要等蓝方决定后才看到自己的选项。
        Assert.Equal("p2", next.Initiative);
        Assert.Null(next.Action.Choice?.Options);
        var waitingBlue = await blue.View(view => view.Seq == next.Seq, token);
        Assert.Equal(new[] { "visor", "@skip" }, ChoiceIds(waitingBlue));
        var afterBlue = await Resolve(blue, waitingBlue, "@skip", token);
        Assert.Null(afterBlue.Action.Choice?.Options);
        var waitingRed = await red.View(view => view.Round == next.Round && view.Action.Choice?.Options is { Length: > 0 }, token);
        Assert.Equal(new[] { "visor", "@skip" }, ChoiceIds(waitingRed));
        var switched = await Resolve(red, waitingRed, "visor", token);
        Assert.Null(switched.Action.Choice);
        Assert.Equal("visor", SupplyCard(switched, first).DefId);
        Assert.Equal("plating", SupplyCard(switched, other).DefId);
        Assert.DoesNotContain(switched.Zones.SelectMany(zone => zone.Cards), card => card.AttachedToGroupId == second.Id);
        Assert.All(switched.Figures.Where(figure => figure.GroupId == first.Id), figure => Assert.Null(figure.Health));

        var undone = await blue.Apply(new { type = "undo" }, token);
        Assert.Equal(original, SupplyCard(undone, first));
        Assert.All(undone.Figures.Where(figure => figure.GroupId == first.Id), figure => Assert.NotNull(figure.Health));
        foreach (var figureId in first.FigureIds.Skip(1))
        {
            var reserve = await red.Apply(new
            {
                type = "figure.move", figureId, x = (int?)null, y = (int?)null, reason = "核对备战区归还"
            }, token);
            Assert.Null(reserve.Figures.Single(figure => figure.Id == figureId).X);
            Assert.Equal(original, SupplyCard(reserve, first));
        }
        var defeated = await red.Apply(new { type = "figure.defeat", figureId = first.FigureIds[0] }, token);
        Assert.All(defeated.Figures.Where(figure => figure.GroupId == first.Id), figure => Assert.Null(figure.X));
        Assert.DoesNotContain(defeated.Zones.SelectMany(zone => zone.Cards), card => card.Id == original.Id);
        var (_, redeployed) = await Deploy(red, "p1", 4);
        Assert.Contains("plating", ChoiceIds(redeployed));
    }

    [Fact]
    public async Task CampaignOpeningUsesSharedSupplyAndResumesAfterRestart()
    {
        await using var app = new TactableApp();
        using var game = new CampaignAgendaTests.PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            AddSupplyAttachments(package, "p1-unit-1");
            package["units"]![0]!["figures"] = 1;
            var script = package["scenarios"]![0]!["script"]!;
            script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1]]");
            script["setup"]!["groups"] = JsonNode.Parse("""
                [
                  {"ref":"first","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"},
                  {"ref":"second","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}
                ]
                """);
        });
        var room = await game.Open("first");
        await using var commander = new TableSession(app, game.OfficerId);
        var opening = await commander.Connect(room, "指挥员", token);
        Assert.Equal(new[] { "plating", "visor", "@skip" }, ChoiceIds(opening));
        var second = await Resolve(commander, opening, "plating", token);
        Assert.Equal(new[] { "visor", "@skip" }, ChoiceIds(second));

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, commander.PlayerId);
        var resumed = await restored.Connect(room, "指挥员", token);
        Assert.Equal(second.Action.Choice!.Id, resumed.Action.Choice!.Id);
        var ready = await Resolve(restored, resumed, "visor", token);
        Assert.Null(ready.Action.Choice);
        var groups = ready.Groups.Where(group => group.UnitDefId == "p1-unit-1").ToArray();
        Assert.Equal("plating", SupplyCard(ready, groups[0]).DefId);
        Assert.Equal("visor", SupplyCard(ready, groups[1]).DefId);
    }

    private static void AddSupplyAttachments(JsonObject package, params string[] units)
    {
        var cards = package["cards"]!.AsArray();
        foreach (var card in JsonNode.Parse("""
            [
              {"id":"plating","name":"护板","deck":"小组装备"},
              {"id":"visor","name":"护目镜","deck":"小组装备"}
            ]
            """)!.AsArray())
            cards.Add(card!.DeepClone());
        var effects = JsonNode.Parse("""
            [{"id":"plating-health","schemaVersion":1,
              "source":{"kind":"card","ref":"plating","groupAttachment":"attached"},"mode":"triggered",
              "timing":["group.attached"],"operations":[
                {"type":"modifyStat","stat":"health","delta":1,"target":{"kind":"self"},"duration":{"type":"attachment"}}
              ]}]
            """)!.AsArray();
        foreach (var unit in units)
        {
            effects.Add(JsonNode.Parse($$"""
                {"id":"supply-{{unit}}","schemaVersion":1,"source":{"kind":"unit","ref":"{{unit}}"},
                 "mode":"triggered","timing":["deploy.after","round.start"],
                 "operations":[{"type":"chooseGroupAttachment","cardDefIds":["plating","visor"]}]}
                """));
        }
        package["effects"] = effects;
    }

    private static string[] ChoiceIds(TableView view) => view.Action.Choice!.Options!.Select(option => option.Id).ToArray();

    private static CardView SupplyCard(TableView view, GroupView group) =>
        Assert.Single(view.Zones.SelectMany(zone => zone.Cards), card => card.SupplyAttachment && card.AttachedToGroupId == group.Id);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeploymentDiscountFollowsAttachmentChoiceAndWaitsForPlacement(bool attach)
    {
        await using var app = new TactableApp();
        using var game = new CampaignAgendaTests.PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            package["units"]![0]!["figures"] = 1;
            package["scenarios"]![0]!["script"]!["statusPlacementAnywhere"] = true;
            package["effects"] = JsonNode.Parse("""
                [
                  {"id":"attach-plan","schemaVersion":1,
                   "source":{"kind":"card","ref":"class-start","groupAttachment":"available"},"mode":"triggered",
                   "timing":["deploy.cost"],"limits":{"perTask":1},"operations":[
                     {"type":"attachToGroup","storeAs":"attached"},
                     {"type":"if","condition":{"type":"compare","ref":"attached","operator":"eq","value":true},
                      "then":[{"type":"modifyCost","costKind":"deploy","delta":-3,"limit":3,
                               "target":{"kind":"context","selector":"deploy.figure"}}]}
                   ]},
                  {"id":"equip-patrol","schemaVersion":1,
                   "source":{"kind":"card","ref":"class-start","groupAttachment":"attached"},"mode":"triggered",
                   "timing":["group.attached"],"operations":[
                     {"type":"modifyStat","stat":"health","delta":1,"target":{"kind":"self"},"duration":{"type":"attachment"}}
                   ]}
                ]
                """);
        });
        var room = await game.Open("first");
        await using var commander = new TableSession(app, game.OfficerId);
        await commander.Connect(room, "指挥员", token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var group = staging.Groups.Last(item => item.Owner == "p1");
        await commander.Apply(new { type = "round.end" }, token);
        var threat = attach ? 2 : 5;
        var funded = await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = threat }, token);
        Assert.Contains(group.Id, funded.StatusDeployment!.DeployableGroupIds);
        var waiting = await commander.Apply(new { type = "status.deploy", groupId = group.Id }, token);
        Assert.Equal(group.Id, AttachmentOption(waiting));
        var placement = await Resolve(commander, waiting, attach ? group.Id : "@skip", token);
        Assert.NotNull(placement.Action.Choice?.Placement);
        Assert.Null(Attachment(placement).AttachedToGroupId);
        Assert.Null(placement.Figures.Single(figure => figure.Id == group.FigureIds[0]).X);
        Assert.Equal(threat, placement.Trackers.Single(tracker => tracker.Id == "threat").Value);

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, commander.PlayerId);
        var resumed = await restored.Connect(room, "指挥员", token);
        Assert.Equal(placement.Action.Choice!.Id, resumed.Action.Choice!.Id);
        var deployed = await Resolve(restored, resumed, resumed.Action.Choice.Options![0].Id, token);
        Assert.Null(deployed.Action.Choice);
        Assert.Equal(0, deployed.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.Equal(attach ? group.Id : null, Attachment(deployed).AttachedToGroupId);
        var deployedFigure = deployed.Figures.Single(figure => figure.Id == group.FigureIds[0]);
        Assert.NotNull(deployedFigure.X);
        Assert.Equal(attach ? 4 : (int?)null, deployedFigure.Health);

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Null(Attachment(undone).AttachedToGroupId);
        Assert.Null(undone.Figures.Single(figure => figure.Id == group.FigureIds[0]).X);
        Assert.Equal(threat, undone.Trackers.Single(tracker => tracker.Id == "threat").Value);
    }

    [Fact]
    public async Task AttachedGroupCanGrantMobileMovement()
    {
        await using var app = new TactableApp();
        using var game = new CampaignAgendaTests.PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            package["units"]![0]!["figures"] = 1;
            package["units"]![1]!["figures"] = 1;
            package["maps"]![0]!["terrain"]![1] = ".~..........";
            package["scenarios"]![0]!["script"]!["statusPlacementAnywhere"] = true;
            package["effects"] = JsonNode.Parse("""
                [
                  {"id":"attach-mobile","schemaVersion":1,
                   "source":{"kind":"card","ref":"class-start","groupAttachment":"available"},
                   "mode":"triggered","timing":["deploy.after"],
                   "operations":[{"type":"attachToGroup"}]},
                  {"id":"mobile-attachment","schemaVersion":1,
                   "source":{"kind":"card","ref":"class-start","groupAttachment":"attached"},
                   "mode":"triggered","timing":["group.attached"],
                   "operations":[{"type":"grantMobile","groupRef":"deploy.groupId",
                                  "duration":{"type":"attachment"}}]}
                ]
                """);
        });
        var room = await game.Open("first");
        await using var commander = new TableSession(app, game.OfficerId);
        await commander.Connect(room, "指挥员", token);
        await using var hero = new TableSession(app, game.HeroId);
        await hero.Join(room, "运输队", "p2", token);

        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var group = staging.Groups.Last(item => item.Owner == "p1");
        await commander.Apply(new { type = "round.end" }, token);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 5 }, token);
        var deploying = await commander.Apply(new { type = "status.deploy", groupId = group.Id }, token);
        var placed = await Resolve(commander, deploying, "0,1", token);
        var attached = await Resolve(commander, placed, group.Id, token);
        var deployed = await commander.Apply(new { type = "round.statusDone" }, token);
        var figureId = group.FigureIds[0];

        await hero.Apply(new { type = "activation.passTurn", seat = "p1", reason = "移动规则核对" }, token);
        await commander.Apply(new { type = "activation.start", groupId = group.Id }, token);
        await commander.Apply(new { type = "action.move" }, token);

        var reach = await commander.Invoke<ReachView>("QueryReach", [figureId, 3], token);
        Assert.Contains(reach.Cells, cell => cell is { X: 3, Y: 1, Cost: 3, CanEnd: true });
    }

    [Fact]
    public async Task SourceOwnerCanAttachCardToTheOtherSeatDeploymentGroup()
    {
        await using var app = new TactableApp();
        using var game = new CampaignAgendaTests.PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            package["units"]![0]!["figures"] = 1;
            package["scenarios"]![0]!["script"]!["statusPlacementAnywhere"] = true;
            package["cards"]!.AsArray().Add(JsonNode.Parse(
                "{\"id\":\"cross-seat-award\",\"name\":\"跨席奖励\",\"deck\":\"英雄职业\",\"cost\":0,\"side\":\"p2\"}"));
            var guideDeck = package["storybooks"]![0]!["preparation"]!["decks"]!.AsArray()
                .Single(deck => (string?)deck!["id"] == "guide-class");
            guideDeck!["cardIds"]!.AsArray().Add("cross-seat-award");
            guideDeck["startingCardIds"]!.AsArray().Add("cross-seat-award");
            package["effects"] = JsonNode.Parse("""
                [{"id":"cross-seat-attachment","schemaVersion":1,
                  "source":{"kind":"card","ref":"cross-seat-award","groupAttachment":"available","groupAttachmentSeat":"source"},
                  "mode":"triggered","timing":["deploy.cost"],"limits":{"perTask":1},
                  "operations":[{"type":"attachToGroup","storeAs":"attached"}]},
                 {"id":"cross-seat-attached","schemaVersion":1,
                  "source":{"kind":"card","ref":"cross-seat-award","groupAttachment":"attached"},
                  "mode":"triggered","timing":["group.attached"],
                  "operations":[{"type":"modifyStat","stat":"health","delta":1,"target":{"kind":"self"},"duration":{"type":"attachment"}}]},
                 {"id":"cross-seat-action","schemaVersion":1,
                  "source":{"kind":"card","ref":"cross-seat-award","groupAttachment":"attached"},
                  "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":2},
                  "operations":[{"type":"changeMarker","target":{"kind":"self"},"markerId":"training","delta":1}]}]
                """);
        });
        var room = await game.Open("first");
        await using var commander = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await commander.Connect(room, "指挥员", token);
        await hero.Join(room, "运输队", "p2", token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var group = staging.Groups.Last(item => item.Owner == "p1");
        await commander.Apply(new { type = "round.end" }, token);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 5 }, token);
        var waiting = await commander.Apply(new { type = "status.deploy", groupId = group.Id }, token);
        var heroWaiting = await hero.View(view => view.Action.Choice is not null, token);
        Assert.Equal(group.Id, AttachmentOption(heroWaiting));
        await Resolve(hero, heroWaiting, group.Id, token);
        var placement = await commander.View(view => view.Action.Choice is not null, token);
        var deployed = await Resolve(commander, placement, placement.Action.Choice!.Options![0].Id, token);
        Assert.Equal(group.Id, Assert.Single(deployed.Zones.SelectMany(zone => zone.Cards), card =>
            card.DefId == "cross-seat-award").AttachedToGroupId);
        Assert.Equal(4, deployed.Figures.Single(figure => figure.Id == group.FigureIds[0]).Health);

        await commander.Apply(new { type = "round.statusDone" }, token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p1", reason = "验证附属行动" }, token);
        var active = await commander.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var action = Assert.Single(active.Action.Available, option => option.Id?.Contains("cross-seat-action") == true);
        var trained = await commander.Apply(new { type = "effect.activate", effectId = action.Id }, token);
        Assert.Equal(0, trained.Action.ActionsLeft);
        Assert.Contains(Assert.Single(trained.Figures, figure => figure.Id == group.FigureIds[0]).Markers ?? [],
            marker => marker.Id == "training" && marker.Count == 1);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task OpeningAttachmentSurvivesRestartAndCanReturnAfterLastDefeat(bool skipFirst, bool useFactionAndTags)
    {
        await using var app = new TactableApp();
        using var game = new CampaignAgendaTests.PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            package["units"]![0]!["figures"] = 2;
            package["units"]![0]!["notes"] = "巡逻";
            package["units"]![1]!["figures"] = 1;
            var script = package["scenarios"]![0]!["script"]!;
            script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1],[3,1],[4,1],[5,1]]");
            script["setup"]!["groups"] = JsonNode.Parse("""
                [
                  {"ref":"heavy","unitDefId":"p1-unit-2","seat":"p1","regionId":"depot"},
                  {"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"},
                  {"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}
                ]
                """);
            package["effects"] = JsonNode.Parse("""
                [
                  {"id":"attach-plan","schemaVersion":1,"logZh":"结算「巡查计划」",
                   "source":{"kind":"card","ref":"class-start","groupAttachment":"available"},
                   "mode":"triggered","timing":["deploy.after"],"operations":[{"type":"attachToGroup","tags":["巡逻"]}]},
                  {"id":"equip-patrol","schemaVersion":1,
                   "source":{"kind":"card","ref":"class-start","groupAttachment":"attached"},
                   "mode":"triggered","timing":["group.attached"],
                   "operations":[
                     {"type":"changeMarker","markerId":"prepared","target":{"kind":"self"},"delta":1},
                     {"type":"modifyStat","stat":"health","delta":1,"target":{"kind":"self"},"duration":{"type":"attachment"}}
                   ]},
                  {"id":"opening","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                   "mode":"triggered","timing":["mission.start"],"logZh":"巡逻开始",
                   "operations":[{"type":"resource","target":"owner","resourceId":"threat","delta":1}]}
                ]
                """);
            if (useFactionAndTags)
            {
                package["units"]![0]!["faction"] = "coastal";
                package["units"]![0]!["tags"] = JsonNode.Parse("""["guard"]""");
                package["units"]![1]!["faction"] = "inland";
                package["units"]![1]!["tags"] = JsonNode.Parse("""["guard", "scout"]""");
                package["units"]![1]!["notes"] = "巡逻";
                var wrongTraits = package["units"]![1]!.DeepClone();
                wrongTraits["id"] = "p1-wrong-traits";
                wrongTraits["faction"] = "coastal";
                wrongTraits["tags"] = JsonNode.Parse("""["crew"]""");
                package["units"]!.AsArray().Add(wrongTraits);
                script["regions"]![0]!["cells"]!.AsArray().Add(JsonNode.Parse("[6,1]"));
                script["setup"]!["groups"]!.AsArray().Insert(1, JsonNode.Parse("""
                    {"ref":"crew","unitDefId":"p1-wrong-traits","seat":"p1","regionId":"depot"}
                    """));
                var attach = package["effects"]![0]!["operations"]![0]!;
                attach["faction"] = "coastal";
                attach["tagsAny"] = JsonNode.Parse("""["guard", "scout"]""");
            }
        });
        var room = await game.Open("first");
        await using var commander = new TableSession(app, game.OfficerId);
        var opening = await commander.Connect(room, "指挥员", token);
        var groups = opening.Groups.Where(group => group.UnitDefId == "p1-unit-1").ToArray();
        Assert.Equal(2, groups.Length);
        Assert.Equal(groups[0].Id, AttachmentOption(opening));
        Assert.DoesNotContain(opening.Log, entry => entry.Text.Contains("巡逻开始"));

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, commander.PlayerId);
        var waiting = await restored.Connect(room, "指挥员", token);
        Assert.Equal(opening.Action.Choice!.Id, waiting.Action.Choice!.Id);
        var target = groups[0];
        if (skipFirst)
        {
            waiting = await Resolve(restored, waiting, "@skip", token);
            Assert.Null(Attachment(waiting).AttachedToGroupId);
            target = groups[1];
            Assert.Equal(target.Id, AttachmentOption(waiting));
        }
        var ready = await Resolve(restored, waiting, target.Id, token);
        Assert.Null(ready.Action.Choice);
        Assert.Single(ready.Log, entry => entry.Text.Contains("巡逻开始"));
        Assert.Single(ready.Log, entry => entry.Text.Contains("「巡查计划」附到"));
        Assert.DoesNotContain(ready.Log, entry => entry.Text.Contains("生效，结算「巡查计划」"));
        Assert.Equal(target.Id, Attachment(ready).AttachedToGroupId);
        Assert.All(ready.Figures.Where(figure => figure.GroupId == target.Id), figure =>
        {
            Assert.Equal("prepared", Assert.Single(figure.Markers!).Id);
            Assert.Equal(4, figure.Health);
        });
        Assert.All(ready.Figures.Where(figure => figure.GroupId != target.Id), figure => Assert.Null(figure.Markers));

        await restored.Apply(new { type = "round.end" }, token);
        await restored.Apply(new { type = "tracker.set", trackerId = "threat", value = 20 }, token);
        var partial = await restored.Apply(new { type = "figure.defeat", figureId = target.FigureIds[0] }, token);
        Assert.Equal(target.Id, Attachment(partial).AttachedToGroupId);
        var last = target.FigureIds[1];
        await restored.Apply(new { type = "figure.adjust", figureId = last, damage = 4 }, token);
        var empty = await restored.Apply(new { type = "figure.defeatConfirm", figureId = last }, token);
        Assert.Null(Attachment(empty).AttachedToGroupId);
        Assert.All(empty.Figures.Where(figure => figure.GroupId == target.Id), figure => Assert.Null(figure.Health));
        // 重新部署沿用启用点。开场的剧情摆放位置不一定是合法增援位置。
        var deployed = await restored.Apply(new { type = "status.deploy", groupId = target.Id }, token);
        Assert.Equal(target.Id, AttachmentOption(deployed));
        var attached = await Resolve(restored, deployed, target.Id, token);
        Assert.Equal(target.Id, Attachment(attached).AttachedToGroupId);
        Assert.All(attached.Figures.Where(figure => figure.GroupId == target.Id), figure => Assert.Equal(4, figure.Health));
    }

    private static CardView Attachment(TableView view) =>
        Assert.Single(view.Zones.Single(zone => zone.Id == "p1-play").Cards, card => card.DefId == "class-start");

    private static string AttachmentOption(TableView view) =>
        Assert.Single(view.Action.Choice!.Options!, option => option.Id != "@skip").Id;

    private static Task<TableView> Resolve(TableSession session, TableView view, string option, CancellationToken token) =>
        session.Apply(new { type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId = option,
            seq = view.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
}
