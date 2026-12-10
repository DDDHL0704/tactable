using System.Net;
using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class StoryFigureCheckTests
{
    [Theory]
    [InlineData(1, true, null)]
    [InlineData(2, false, null)]
    [InlineData(1, true, 1)]
    [InlineData(1, false, 0)]
    public async Task StatusCheckRunsOneBranchInTheSameBatch(int required, bool passed, int? fixedSuccesses)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        Configure(package, required, fixedSuccesses);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var before = await hero.Connect(room, "巡查员", token);
        await officer.Join(room, "守卫", "p1", token);
        var status = await officer.Apply(new { type = "round.end" }, token);

        var roll = Assert.Single(status.Rolls);
        Assert.Equal(status.Seq, roll.Seq);
        Assert.Equal("test", roll.Kind);
        Assert.Equal(fixedSuccesses ?? 1, roll.Test!.Total);
        Assert.Equal(fixedSuccesses, roll.Test.AutomaticSuccesses);
        Assert.Equal(passed, roll.Test.Passed);
        Assert.Equal(0, roll.Test.Retained);
        Assert.Equal(fixedSuccesses is null ? 1 : 0, roll.Dice.Length);
        Assert.Equal(passed ? 6 : 3, status.Trackers.Single(item => item.Id == "threat").Value);
        Assert.Contains(status.Story!.Events, entry => entry.Id == (passed ? "pass" : "fail") && entry.Seq == status.Seq);
        Assert.DoesNotContain(status.Story.Events, entry => entry.Id == (passed ? "fail" : "pass"));
        var other = await hero.View(view => view.Seq == status.Seq, token);
        Assert.Empty(other.Rolls);
        Assert.DoesNotContain(other.Log, entry => entry.Text.Contains("警觉"));

        var restored = await officer.Apply(new { type = "undo" }, token);
        Assert.Empty(restored.Rolls);
        Assert.Equal(before.Trackers, restored.Trackers);
        Assert.DoesNotContain(restored.Story!.Events, entry => entry.Id == "status");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("status")]
    public async Task RejectsMissingOrCyclicBranch(string followUp)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        Configure(package, 1);
        package["scenarios"]![0]!["script"]!["events"]![0]!["actions"]![0]!["test"]!["onSuccessEventId"] = followUp;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, imported.StatusCode);
    }

    private static void Configure(JsonObject package, int required, int? fixedSuccesses = null)
    {
        var die = package["dice"]!.AsArray().Single(item => (string?)item!["id"] == "strike")!;
        die["faces"] = new JsonArray(die["faces"]!.AsArray().Select(_ => (JsonNode)new JsonObject { ["surge"] = 1 }).ToArray());
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
        if (fixedSuccesses is { } successes)
            unit["fixedAttributeSuccesses"] = successes;
        else
            unit["attributes"] = JsonNode.Parse("""{"alertness":["strike"]}""");
        unit["figures"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"]![0]!["reserve"] = false;
        script["setup"]!["groups"]![0]!["regionId"] = "depot";
        script["events"] = JsonNode.Parse("""
            [
              {"id":"status","name":"检查仓门","when":{"type":"timing","timing":"round.status"},"repeat":"perRound",
               "actions":[{"type":"figure.test","selector":{"groupRef":"guard","index":1},
                           "test":{"attribute":"alertness","requiredSuccesses":1,"onSuccessEventId":"pass","onFailureEventId":"fail"}},
                          {"type":"tracker.adjust","id":"threat","delta":1}]},
              {"id":"pass","name":"发现脚印","when":{"type":"manual"},"repeat":"perRound","audience":"p1",
               "actions":[{"type":"tracker.set","id":"threat","value":4}]},
              {"id":"fail","name":"继续巡逻","when":{"type":"manual"},"repeat":"perRound","audience":"p1",
               "actions":[{"type":"tracker.set","id":"threat","value":1}]}
            ]
            """);
        script["events"]![0]!["actions"]![0]!["test"]!["requiredSuccesses"] = required;
    }
}
