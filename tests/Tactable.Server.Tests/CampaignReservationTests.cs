using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using PreparationGame = Tactable.Server.Tests.CampaignAgendaTests.PreparationGame;

namespace Tactable.Server.Tests;

public sealed class CampaignReservationTests
{
    [Theory]
    [InlineData("skip")]
    [InlineData("mission:patrol")]
    [InlineData("intervening")]
    public async Task DecideBeforeShoppingAndKeepTheChoiceUntilItsOwnStep(string option)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        var intervening = option == "intervening";
        await game.Setup(configure: package =>
        {
            var book = package["storybooks"]![0]!;
            foreach (var name in new[] { "patrol", "other" })
                book["missions"]!.AsArray().Add(new JsonObject
                {
                    ["id"] = name, ["kind"] = name == "patrol" ? "side" : "story", ["scenarioId"] = "supplies"
                });
            var steps = book["flow"]!["steps"]!.AsArray();
            steps[0]!["next"] = "side";
            if (intervening)
                steps[0]!["byResult"] = JsonNode.Parse("""{"done":{"next":"side","forced":["urgent"]}}""");
            steps[1] = JsonNode.Parse("""
                {"id":"last","kind":"choice","chooseBy":"p1","missionIds":["next","other"]}
                """);
            var side = JsonNode.Parse("""
                {"id":"side","kind":"choice","chooseBy":"p2","missionIds":["patrol"],"next":"last"}
                """)!;
            if (intervening)
                side["reserveStepId"] = "last";
            else
            {
                side["skipTo"] = "last";
                side["reserveStepId"] = "side";
                steps[1]!["reserveStepId"] = "last";
            }
            steps.Add(side);
        });
        await game.JoinHero();
        async Task CheckPublicMission(string? expected)
        {
            foreach (var seat in new[] { game.OfficerHttp, game.HeroHttp })
            {
                var view = (await game.Read(seat))["story"]!.AsObject();
                Assert.Equal(expected is not null, view.ContainsKey("reservedMissionId"));
                Assert.Equal(expected, (string?)view["reservedMissionId"]);
            }
        }

        async Task Play(string mission, HttpClient client)
        {
            var room = await game.Open(mission, client);
            await CheckPublicMission(mission == "first" ? null : intervening ? "other" : mission);
            await using var officer = new TableSession(app, game.OfficerId);
            await officer.Connect(room, "守卫", game.Token);
            if (mission == "first")
            {
                await officer.Apply(new { type = "story.end", resultId = "done" }, game.Token);
                var undone = await officer.Apply(new { type = "undo" }, game.Token);
                Assert.Null(undone.Story!.Result);
                var active = await game.Read(client);
                Assert.Null(active["story"]!["choice"]);
                Assert.Empty(active["tasks"]!.AsArray());
            }
            game.Version = (await game.Settle(officer)).CampaignVersion!.Value;
        }

        async Task Reserve(HttpClient client, string selected)
        {
            await CheckPublicMission(null);
            var before = await game.Read(client);
            var choice = Assert.IsType<JsonObject>(before["story"]!["choice"]);
            Assert.Equal("campaign.preparation", (string?)choice["kind"]);
            Assert.StartsWith("reserve:", (string?)choice["id"]);
            Assert.True((bool?)before["preparation"]!["choiceRequired"]);
            Assert.Null(before["preparation"]!["status"]);
            Assert.Null(before["story"]!["nextKind"]);
            Assert.Null(before["story"]!["skippableStepId"]);
            Assert.Empty(before["story"]!["next"]!.AsArray());
            var other = client == game.HeroHttp ? game.OfficerHttp : game.HeroHttp;
            var waiting = (await game.Read(other))["story"]!;
            Assert.Equal(client == game.HeroHttp ? "p2" : "p1", (string?)waiting["waitingFor"]);
            Assert.Empty(waiting["next"]!.AsArray());
            Assert.False(waiting.AsObject().ContainsKey("nextKind"));
            Assert.Single(waiting["choice"]!.AsObject());
            Assert.Null(waiting["choice"]!["options"]);
            Assert.Null(waiting["choice"]!["id"]);
            Assert.Equal(2, (int)waiting["choice"]!["optionCount"]!);
            using var blocked = await game.Post(client, "finish");
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
            var error = await blocked.Content.ReadFromJsonAsync<JsonObject>(game.Token);
            Assert.Equal("请先完成关末选关", (string?)error!["error"]);
            using var early = await game.TryOpen(client, intervening ? "urgent" : "patrol");
            Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
            var body = new { version = game.Version, choiceId = (string)choice["id"]!, optionId = selected };
            var path = $"{game.Path}/story/choice";
            using var wrongSeat = await other.PostAsJsonAsync(path, body, game.Token);
            Assert.Equal(HttpStatusCode.Forbidden, wrongSeat.StatusCode);
            using var response = await client.PostAsJsonAsync(path, body, game.Token);
            response.EnsureSuccessStatusCode();
            var saved = (await response.Content.ReadFromJsonAsync<JsonObject>(game.Token))!;
            Assert.Null(saved["roomId"]);
            Assert.Equal(++game.Version, (int)saved["version"]!);
            Assert.True(JsonNode.DeepEquals(before["sides"], saved["sides"]));
            Assert.True(JsonNode.DeepEquals(before["tasks"], saved["tasks"]));
            var expected = selected == "skip" ? null : selected["mission:".Length..];
            Assert.Equal(expected, (string?)saved["story"]!["reservedMissionId"]);
            await CheckPublicMission(expected);
            if (selected == "skip")
            {
                Assert.Single(saved["story"]!["skipped"]!.AsArray());
                Assert.Null(saved["preparation"]!["status"]);
            }
            using var duplicate = await client.PostAsJsonAsync(path, body, game.Token);
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            Assert.Equal(game.Version, (int)(await game.Read(client))["version"]!);
        }

        await Play("first", game.OfficerHttp);
        if (!intervening)
            await Reserve(game.HeroHttp, option);
        if (option != "mission:patrol")
            await Reserve(game.OfficerHttp, "mission:other");
        if (intervening)
            await Play("urgent", game.OfficerHttp);
        await game.Change(game.HeroHttp, "finish");
        await game.Change(game.OfficerHttp, "finish");
        if (option != "skip")
        {
            var side = (await game.Read(game.HeroHttp))["story"]!;
            Assert.Null(side["skippableStepId"]);
            if (intervening)
                Assert.Equal("campaign.sideMission", (string?)side["choice"]!["kind"]);
            await Play("patrol", game.HeroHttp);
            if (!intervening)
                await Reserve(game.OfficerHttp, "mission:other");
        }

        var story = (await game.Read(game.HeroHttp))["story"]!;
        Assert.Null(story["choice"]);
        Assert.Equal("mission", (string?)story["nextKind"]);
        Assert.Equal("other", (string?)Assert.Single(story["next"]!.AsArray()));
        using var changed = await game.TryOpen(game.OfficerHttp, "next");
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        var last = await game.Open("other");
        await CheckPublicMission("other");
        using var abandoned = await game.OfficerHttp.PostAsync($"/api/rooms/{last}/archive", null, game.Token);
        abandoned.EnsureSuccessStatusCode();
        var restored = await game.Read(game.OfficerHttp);
        game.Version = (int)restored["version"]!;
        Assert.Null(restored["story"]!["choice"]);
        Assert.Equal("other", (string?)Assert.Single(restored["story"]!["next"]!.AsArray()));
        await CheckPublicMission("other");
        await Play("other", game.OfficerHttp);
        await CheckPublicMission(null);
    }

    [Fact]
    public async Task UnmarkedBranchStillChoosesWhenOpeningAfterPreparation()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var book = package["storybooks"]![0]!;
            book["missions"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"other","kind":"story","scenarioId":"supplies"}
                """));
            book["flow"]!["steps"]![1] = JsonNode.Parse("""
                {"id":"last","kind":"choice","chooseBy":"p2","missionIds":["next","other"]}
                """);
        });
        await game.JoinHero();
        var first = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await officer.Connect(first, "守卫", game.Token);
        game.Version = (await game.Settle(officer)).CampaignVersion!.Value;
        Assert.NotNull((await game.Read(game.HeroHttp))["preparation"]!["status"]);
        await game.Change(game.HeroHttp, "finish");
        await game.Change(game.OfficerHttp, "finish");
        var story = (await game.Read(game.HeroHttp))["story"]!;
        Assert.Equal("campaign.nextMission", (string?)story["choice"]!["kind"]);
        Assert.False(story.AsObject().ContainsKey("reservedMissionId"));
        Assert.Equal(2, story["next"]!.AsArray().Count);
        await game.Open("next", game.HeroHttp);
    }
}
