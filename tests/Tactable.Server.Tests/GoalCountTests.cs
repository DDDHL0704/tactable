using System.Text.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class GoalCountTests
{
    private static async Task<string> Start(HttpClient http, TableSession hero, JsonObject package, CancellationToken token)
    {
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        return await StoryEngineTests.Start(http, hero.PlayerId, token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemainingTracksTheLiveValueWithoutPredictingTheResult(bool authored)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["trackers"] = JsonNode.Parse("""
            [{"id":"pending","name":"待修设备","value":6},{"id":"fixed","name":"已维修","value":0}]
            """);
        script["objectives"] = JsonNode.Parse("""
            [{"id":"repair","seat":"p2","text":"修好全部设备"}]
            """);
        script["results"] = JsonNode.Parse("""
            [{"id":"success","winner":"p2","story":{"text":"按时修好"},
              "when":{"type":"all","conditions":[{"type":"tracker","id":"pending","op":"eq","value":0},
                {"type":"round","timing":"end","rounds":[3]}]}}]
            """);
        if (authored)
            script["objectives"]![0]!["publicCounts"] =
                new JsonArray(script["results"]![0]!["when"]!["conditions"]![0]!.DeepClone());
        else
        {
            script["objectives"]![0]!["audience"] = "all";
            script["objectives"]![0]!["progressKinds"] = new JsonArray("tracker");
        }
        script["events"]![0]!["actions"] = JsonNode.Parse("""
            [{"type":"tracker.adjust","id":"pending","delta":-6}]
            """);
        var room = await Start(http, hero, package, token);
        Check(await hero.Connect(room, "修理队", token), 6);
        Check(await guard.Join(room, "守卫", "p1", token), 6);
        var updated = await guard.Apply(new { type = "story.trigger", eventId = "check" }, token);
        Check(updated, 0);
        Check(await hero.View(view => view.Seq == updated.Seq, token), 0);

        static void Check(TableView view, int current)
        {
            var goal = Assert.Single(view.Story!.Objectives);
            var count = Assert.Single(goal.Counts!);
            Assert.Equal(("pending", "待修设备", current, 0, "eq", "down", (long)current),
                (count.TrackerId, count.Label, count.Current, count.Target, count.Op, count.Direction, count.Missing));
            Assert.Null(view.Story.Progress);
            Assert.Null(view.Story.Result);
            Assert.DoesNotContain("PublicCounts", JsonSerializer.Serialize(view.Story));
        }
    }

    [Theory]
    [InlineData("secretGoal")]
    [InlineData("privateAuthor")]
    [InlineData("secretData")]
    [InlineData("privateTracker")]
    [InlineData("hiddenTracker")]
    [InlineData("later")]
    [InlineData("nested")]
    [InlineData("privateEvent")]
    [InlineData("unlinked")]
    public async Task UnpublishedThresholdsLeaveNoCountField(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["trackers"] = JsonNode.Parse("""[{"id":"stock","name":"存货","value":5}]""");
        script["objectives"] = JsonNode.Parse("""
            [{"id":"guard","seat":"p1","audience":"all","text":"守仓库","progressKinds":["tracker"]}]
            """);
        script["results"] = JsonNode.Parse("""
            [{"id":"done","winner":"p1","story":{"text":"完成"},
              "when":{"type":"tracker","id":"stock","op":"lte","value":2}}]
            """);
        var goal = script["objectives"]![0]!;
        if (mode is "privateAuthor" or "secretData")
            goal["publicCounts"] = new JsonArray(script["results"]![0]!["when"]!.DeepClone());
        if (mode is "secretGoal" or "privateAuthor")
            goal["audience"] = "p1";
        if (mode is "privateTracker" or "secretData")
            script["setup"]!["trackers"]![0]!["owner"] = "p2";
        if (mode == "hiddenTracker")
            script["setup"]!["trackers"]![0]!["hidden"] = true;
        if (mode == "unlinked")
            goal.AsObject().Remove("progressKinds");
        if (mode is "later" or "nested" or "privateEvent")
        {
            script["results"]![0]!["when"] = JsonNode.Parse("""
                {"type":"all","conditions":[{"type":"event","eventId":"check"},
                  {"type":"tracker","id":"stock","op":"lte","value":2}]}
                """);
            if (mode == "nested")
            {
                var children = script["results"]![0]!["when"]!["conditions"]!;
                children[0] = new JsonObject { ["type"] = "any", ["conditions"] = new JsonArray(children[0]!.DeepClone()) };
            }
            if (mode == "privateEvent")
                script["events"]![0]!["audience"] = "p1";
        }
        var room = await Start(http, hero, package, token);
        Check(await hero.Connect(room, "运输队", token));
        Check(await guard.Join(room, "守卫", "p1", token));
        if (mode is "later" or "nested" or "privateEvent")
        {
            var after = await guard.Apply(new { type = "story.trigger", eventId = "check" }, token);
            foreach (var view in new[] { after, await hero.View(v => v.Seq == after.Seq, token) })
                if (mode == "privateEvent")
                    Check(view);
                else
                {
                    var count = Assert.Single(Assert.Single(view.Story!.Objectives).Counts!);
                    Assert.Equal(("down", 2, 3L), (count.Direction, count.Target, count.Missing));
                }
        }

        static void Check(TableView view) =>
            Assert.DoesNotContain("\"counts\"", JsonSerializer.Serialize(view.Story!.Objectives, JsonSerializerOptions.Web));
    }

    [Theory]
    [InlineData("public")]
    [InlineData("private")]
    [InlineData("covered")]
    [InlineData("nearby")]
    public async Task ObjectiveAndInteractionShareTheSameAreaAndLimit(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var package = await StoryDataTests.StoryPackage(http);
        var scene = package["scenarios"]![0]!;
        scene["zones"]!.AsArray().Single(z => (string?)z!["seat"] == "p2")!["cells"] = JsonNode.Parse("[[2,1],[2,2]]");
        scene["tokens"] = JsonNode.Parse("""[{"ref":"crate","defId":"beacon","x":3,"y":1}]""");
        if (mode == "covered")
            scene["tokens"]![0]!["faceUp"] = false;
        package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-1")!["figures"] = 1;
        var script = scene["script"]!;
        var group = script["setup"]!["groups"]![0]!;
        group["reserve"] = false;
        group["regionId"] = "depot";
        script["regions"]!.AsArray().Add(JsonNode.Parse("""{"id":"pad","name":"操作位","cells":[[2,1],[2,2]]}"""));
        if (mode == "private")
            script["regions"]![0]!["privateName"] = true;
        script["objectives"] = JsonNode.Parse("""
            [{"id":"send","seat":"p2","audience":"all","text":"清空仓库后送出货物"}]
            """);
        script["interactions"] = JsonNode.Parse("""
            [{"id":"send","target":{"kind":"token","ref":"crate"},"actorRegionId":"pad",
              "when":{"type":"figure","state":"inside","selector":{"seat":"p1"},"regionId":"depot","op":"lte","value":0}}]
            """);
        if (mode == "nearby")
        {
            script["objectives"]![0]!["progressKinds"] = new JsonArray("nearby");
            script["objectives"]![0]!["text"] = "货物两格内没有守卫时送出";
            var rule = script["interactions"]![0]!;
            rule.AsObject().Remove("when");
            rule["noNearby"] = JsonNode.Parse("""{"distance":2,"figure":{"seat":"p1"}}""");
        }
        var room = await Start(http, hero, package, token);
        var before = await hero.Connect(room, "运输队", token);
        var actor = before.Figures.First(f => f.Owner == "p2");
        var active = await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var watching = await guard.Join(room, "守卫", "p1", token);
        foreach (var view in new[] { before, active, watching })
        {
            var goal = Assert.Single(view.Story!.Objectives);
            if (mode == "nearby")
            {
                var nearby = Assert.Single(goal.Counts!);
                Assert.Equal(("nearby", 1, 0, 1L), (nearby.Kind, nearby.Current, nearby.Target, nearby.Missing));
                Assert.Contains(nearby.Cells!, c => c.SequenceEqual(new[] { 1, 1 }));
                Assert.Single(nearby.FigureIds!);
                if (view != before)
                {
                    var reason = Assert.Single(Assert.Single(view.Action.ObjectiveInteractions!).Shortfalls, c => c.Kind == "nearby");
                    Assert.Equal(nearby.Current, reason.Current);
                    Assert.Equal(2, reason.Limit);
                }
                continue;
            }
            if (mode != "public")
            {
                Assert.Null(goal.Counts);
                Assert.DoesNotContain((view.Action.ObjectiveInteractions ?? []).SelectMany(h => h.Shortfalls),
                    s => s.Kind == "count");
                continue;
            }
            var count = Assert.Single(goal.Counts!);
            Assert.Equal(("depot", "p1", "down", 1, 0, 1L),
                (count.RegionId, count.Seat, count.Direction, count.Current, count.Target, count.Missing));
            Assert.Equal(Assert.Single(view.Figures, f => f.Owner == "p1" && f.X == 1).Id, Assert.Single(count.FigureIds!));
            Assert.Equal(new[] { 1, 1 }, Assert.Single(count.Cells!));
            Assert.Equal(2, count.ActorCells!.Length);
            if (view == before)
                continue;
            var hint = Assert.Single(view.Action.ObjectiveInteractions!);
            var gap = Assert.Single(hint.Shortfalls, s => s.Kind == "count");
            Assert.False(hint.Enabled || hint.Wins);
            Assert.Equal(count.Current, gap.Current);
            Assert.Equal(count.Target, gap.Limit);
            Assert.Equal(count.Missing, (long)gap.Missing!.Value);
            Assert.Equal(count.RegionId, gap.RegionId);
        }
    }
}
