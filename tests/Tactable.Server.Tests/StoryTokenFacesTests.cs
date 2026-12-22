using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class StoryTokenFacesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssignedFacesStayHiddenAndTargetedRevealCanBeUndone(bool shuffle)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var officerId = Guid.NewGuid().ToString();
        var heroId = Guid.NewGuid().ToString();
        string room;
        string[] faces;
        string firstId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            var definitions = package["tokens"]!.AsArray();
            definitions.Single(item => (string?)item!["id"] == "crate")!["backColor"] = "#345678";
            definitions.Single(item => (string?)item!["id"] == "beacon")!["backColor"] = "#789abc";
            var scenario = package["scenarios"]![0]!;
            scenario["tokens"]!.AsArray().Add(JsonNode.Parse("""{"defId":"crate","x":2,"y":2,"ref":"second","faceUp":false}"""));
            var script = scenario["script"]!;
            script["events"] = JsonNode.Parse("""
                [{"id":"show","name":"揭示标记","mode":"manual","when":{"type":"manual"},"hint":{"text":"公布第一枚"},
                  "actions":[{"type":"token.reveal","ref":"crate"}]}]
                """);
            var assign = JsonNode.Parse("""
                {"type":"token.assign","refs":["crate","second"],"defIds":["beacon","crate"]}
                """)!;
            if (shuffle)
            {
                assign["shuffle"] = true;
                script["setup"]!["actions"] = new JsonArray(assign);
            }
            else
            {
                var events = script["events"]!.AsArray();
                events.Add(JsonNode.Parse("""
                    {"id":"assign","name":"分配标记","when":{"type":"round","timing":"start","rounds":[1]},
                     "choice":{"seat":"p1","options":["signal-first","crate-first"]}}
                    """));
                events.Add(JsonNode.Parse("""
                    {"id":"signal-first","name":"信号灯在前","audience":"p1","mode":"manual","hint":{"text":"确定位置"},"when":{"type":"manual"}}
                    """));
                events[^1]!["actions"] = new JsonArray(assign);
                events.Add(JsonNode.Parse("""
                    {"id":"crate-first","name":"补给箱在前","audience":"p1","mode":"manual","hint":{"text":"确定位置"},"when":{"type":"manual"},
                     "actions":[{"type":"token.assign","refs":["crate","second"],"defIds":["crate","beacon"]}]}
                    """));
            }

            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            await using var hero = new TableSession(app, heroId);
            await using var officer = new TableSession(app, officerId);
            room = await StoryEngineTests.Start(http, hero.PlayerId, token);
            var initialHero = await hero.Connect(room, "运输队", token);
            Assert.All(initialHero.Tokens.Where(item => !item.FaceUp), item =>
            {
                Assert.Null(item.DefId);
                Assert.Null(item.Color);
                Assert.Equal("#345678", item.BackColor);
            });
            var assigned = await officer.Join(room, "守卫", "p1", token);
            if (!shuffle)
            {
                Assert.Null(initialHero.Action.Choice!.Options);
                var pending = assigned.Action.Choice!;
                Assert.Equal(2, pending.Options!.Length);
                assigned = await officer.Apply(new
                {
                    type = "choice.resolve", choiceId = pending.Id, optionId = "signal-first", seq = assigned.Seq, requestId = "assign-faces"
                }, token);
                var hidden = await hero.View(view => view.Seq == assigned.Seq, token);
                Assert.DoesNotContain(hidden.Story!.Events, item => item.Id == "signal-first");
            }

            var pair = assigned.Tokens.Where(item => !item.FaceUp).ToArray();
            Assert.Equal(2, pair.Length);
            Assert.All(pair, item => Assert.Equal("#345678", item.BackColor));
            faces = pair.Select(item => item.DefId!).ToArray();
            Assert.Equal(new[] { "beacon", "crate" }, faces.Order().ToArray());
            if (!shuffle)
                Assert.Equal("beacon", faces[0]);
            firstId = pair[0].Id;
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var rejoinedOfficer = new TableSession(restarted, officerId);
        await using var rejoinedHero = new TableSession(restarted, heroId);
        var restored = await rejoinedOfficer.Connect(room, "守卫", token);
        Assert.Equal(faces, restored.Tokens.Where(item => !item.FaceUp).Select(item => item.DefId!).ToArray());
        await rejoinedHero.Connect(room, "运输队", token);
        var revealed = await rejoinedOfficer.Apply(new { type = "story.trigger", eventId = "show" }, token);
        var seen = await rejoinedHero.View(view => view.Seq == revealed.Seq, token);
        Assert.Equal(faces[0], Assert.Single(seen.Tokens, item => item.Id == firstId).DefId);
        var hiddenToken = Assert.Single(seen.Tokens, item => !item.FaceUp);
        Assert.Null(hiddenToken.DefId);
        Assert.Equal("#345678", hiddenToken.BackColor);

        var undone = await rejoinedOfficer.Apply(new { type = "undo" }, token);
        Assert.Equal(faces, undone.Tokens.Where(item => !item.FaceUp).Select(item => item.DefId!).ToArray());
        var hiddenAgain = await rejoinedHero.View(view => view.Seq == undone.Seq, token);
        Assert.All(hiddenAgain.Tokens.Where(item => !item.FaceUp), item => Assert.Null(item.DefId));
    }
}
