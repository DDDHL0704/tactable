using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tactable.Server.Content;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

// 遭遇战没有剧本，暗面标记同样只让该看的人看到正面。
public sealed class SkirmishTokenFaceTests
{
    private const string SecretId = "sealed-cargo";
    private const string SecretName = "封存货箱";

    private static PackageDef WithSecret(PackageDef demo) => demo with
    {
        Tokens = [.. demo.Tokens, new(SecretId, SecretName, "#123456", null)
        {
            BackColor = "#445566",
            Attackable = new(17)
        }]
    };

    private static void AssertHidden(TableView view, string tokenId, int x, int y)
    {
        var token = Assert.Single(view.Tokens, t => t.Id == tokenId);
        Assert.Equal((x, y, false, "暗面标记"), (token.X, token.Y, token.FaceUp, token.Label));
        Assert.Null(token.DefId);
        Assert.Null(token.Color);
        Assert.Null(token.Health);
        Assert.Null(token.Damage);
        Assert.Equal("#445566", token.BackColor);
        // 快照里任何地方都不能带出正面，包括日志、待选和内部字段。
        var json = JsonSerializer.Serialize(view);
        Assert.DoesNotContain(SecretId, json);
        Assert.DoesNotContain(JsonSerializer.Serialize(SecretName).Trim('"'), json);
        Assert.DoesNotContain("faceAudience", json, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertKnown(TableView view, string tokenId, bool faceUp)
    {
        var token = Assert.Single(view.Tokens, t => t.Id == tokenId);
        Assert.Equal((SecretId, SecretName, faceUp, 17), (token.DefId, token.Label, token.FaceUp, token.Health));
        Assert.DoesNotContain("faceAudience", JsonSerializer.Serialize(view), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("p1")]
    [InlineData("p2")]
    public async Task OnlyPlacerKnowsDarkTokenThroughMoveUndoRestartAndRemoval(string seat)
    {
        await using var game = new SkirmishOpeningTests.Game();
        await game.Join(WithSecret(await game.Demo()));
        TableSession Placer() => seat == "p1" ? game.Red : game.Blue;
        TableSession Other() => seat == "p1" ? game.Blue : game.Red;
        await using var spectator = new TableSession(game.App);

        var mine = await Placer().Apply(new { type = "token.place", defId = SecretId, x = 2, y = 1, faceUp = false }, game.Token);
        var id = mine.Tokens[^1].Id;
        AssertKnown(mine, id, faceUp: false);
        AssertHidden(await Other().View(v => v.Seq == mine.Seq, game.Token), id, 2, 1);
        AssertHidden(await spectator.Connect(mine.RoomId, "旁观", game.Token), id, 2, 1);

        mine = await Placer().Apply(new { type = "token.move", tokenId = id, x = 3, y = 1 }, game.Token);
        AssertKnown(mine, id, faceUp: false);
        AssertHidden(await Other().View(v => v.Seq == mine.Seq, game.Token), id, 3, 1);
        mine = await Placer().Apply(new { type = "undo" }, game.Token);
        AssertKnown(mine, id, faceUp: false);
        AssertHidden(await Other().View(v => v.Seq == mine.Seq, game.Token), id, 2, 1);

        await spectator.DisposeAsync();
        var blue = await game.Restart();
        var other = await Other().Apply(new { type = "dice.roll", dice = new[] { "guard" }, label = "看一眼" }, game.Token);
        AssertHidden(other, id, 2, 1);
        if (seat == "p2")
            AssertKnown(blue, id, faceUp: false);

        // 移走时也不报名字。
        other = await Other().Apply(new { type = "token.remove", tokenId = id }, game.Token);
        Assert.DoesNotContain(other.Tokens, t => t.Id == id);
        Assert.DoesNotContain(other.Log, entry => entry.Text.Contains(SecretName));
        Assert.EndsWith("移除标记物 暗面标记", other.Log[^1].Text);
    }

    [Fact]
    public async Task FlippingRevealsToEveryoneAndTurningBackHidesFromTheOtherSide()
    {
        await using var game = new SkirmishOpeningTests.Game();
        await game.Join(WithSecret(await game.Demo()));
        var red = await game.Red.Apply(new { type = "token.place", defId = SecretId, x = 2, y = 1, faceUp = false }, game.Token);
        var id = red.Tokens[^1].Id;

        var blue = await game.Blue.Apply(new { type = "token.flip", tokenId = id }, game.Token);
        AssertKnown(blue, id, faceUp: true);
        AssertKnown(await game.Red.View(v => v.Seq == blue.Seq, game.Token), id, faceUp: true);

        blue = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Null(blue.Tokens.Single(t => t.Id == id).DefId);
        AssertKnown(await game.Red.View(v => v.Seq == blue.Seq, game.Token), id, faceUp: false);

        await game.Blue.Apply(new { type = "token.flip", tokenId = id }, game.Token);
        blue = await game.Blue.Apply(new { type = "token.flip", tokenId = id }, game.Token);
        AssertKnown(blue, id, faceUp: false);
        red = await game.Red.View(v => v.Seq == blue.Seq, game.Token);
        Assert.Equal((null, "暗面标记"), (red.Tokens.Single(t => t.Id == id).DefId, red.Tokens.Single(t => t.Id == id).Label));
    }

    [Fact]
    public async Task OldSaveKeepsDarkTokenAndHidesItFromBothUntilFlipped()
    {
        await using var game = new SkirmishOpeningTests.Game();
        await game.Join(WithSecret(await game.Demo()));
        var red = await game.Red.Apply(new { type = "token.place", defId = SecretId, x = 2, y = 1, faceUp = false }, game.Token);
        var token = red.Tokens[^1];
        await using (var connection = new SqliteConnection($"Data Source={Path.Combine(game.App.DataPath, "tactable.db")}"))
        {
            await connection.OpenAsync(game.Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE rooms SET snapshot = json_remove(snapshot, '$.board.tokens[#-1].faceAudience') "
                + "WHERE json_extract(snapshot, '$.board.tokens[#-1].faceAudience') = 'only:p1'";
            Assert.Equal(1, await command.ExecuteNonQueryAsync(game.Token));
        }
        var blue = await game.Restart();
        Assert.Null(blue.Tokens.Single(t => t.Id == token.Id).DefId);
        red = await game.Red.Apply(new { type = "token.move", tokenId = token.Id, x = 3, y = 1 }, game.Token);
        Assert.Null(red.Tokens.Single(t => t.Id == token.Id).DefId);
        red = await game.Red.Apply(new { type = "token.flip", tokenId = token.Id }, game.Token);
        AssertKnown(red, token.Id, faceUp: true);
        AssertKnown(await game.Blue.View(v => v.Seq == red.Seq, game.Token), token.Id, faceUp: true);
    }

    [Fact]
    public async Task UnknownDarkTokenIsNotOfferedAsAttackOrPickupTarget()
    {
        await using var game = new SkirmishOpeningTests.Game();
        var demo = WithSecret(await game.Demo());
        await game.Join(demo with
        {
            Tokens = demo.Tokens.Select(t => t.Id == SecretId ? t with { Kind = "objective" } : t).ToArray()
        });
        var group = await game.Group("p1", 1);
        await game.Red.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x = 1, y = 1 }, game.Token);
        var blue = await game.Blue.Apply(new { type = "token.place", defId = SecretId, x = 2, y = 1, faceUp = false }, game.Token);
        var id = blue.Tokens[^1].Id;
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var red = await game.Red.Apply(new { type = "activation.start", groupId = group.Id }, game.Token);
        AssertHidden(red, id, 2, 1);
        Assert.DoesNotContain(red.Action.Available, option => option.Type == "interact" && option.Enabled);
        // 是不是任务标记也属于正面信息，所以拒绝时只能给通用说法。
        var refused = await game.Red.Do(new { type = "interact", figureId = group.FigureIds[0], target = new { kind = "token", id },
            seq = red.Seq, requestId = Guid.NewGuid().ToString("N") }, game.Token);
        Assert.Equal("目标不在互动范围内或当前不能互动", refused.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScenarioFaceDownTokenStartsDarkForEveryone(bool drawn)
    {
        await using var game = new SkirmishOpeningTests.Game();
        var demo = WithSecret(await game.Demo());
        var start = demo.Scenarios.Single(s => s.Id == "supplies");
        var dark = start with { Tokens = [.. start.Tokens, new(SecretId, 4, 2) { FaceUp = false }] };
        await game.JoinStandard(demo with
        {
            // 双方同费，掷先手骰后立刻抽任务。
            Units = demo.Units.Select(u => u with { Cost = 3 }).ToArray(),
            Scenarios = drawn
                ? [start with { SkirmishMissionDecks = new() { ["p1"] = ["dark"], ["p2"] = ["dark"] } }, dark with { Id = "dark", Name = "暗箱" }]
                : [dark]
        });
        using var http = game.App.CreateClient();
        // 普通内容包接口谁都能读，固定摆放的暗面也不给定义。
        var shown = (await http.GetFromJsonAsync<PackageDef>("/api/packages/opening", game.Token))!;
        var placed = shown.Scenarios[^1].Tokens[^1];
        Assert.Equal((null, 4, 2, false), (placed.DefId, placed.X, placed.Y, placed.FaceUp));

        await game.Group("p1", 1);
        await game.Group("p2", 1);
        await game.Decks();
        var red = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        var blue = await game.Blue.View(v => v.Seq == red.Seq, game.Token);
        if (drawn)
        {
            Assert.DoesNotContain(red.Tokens, t => !t.FaceUp);
            blue = await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
            red = await game.Red.View(v => v.Seq == blue.Seq, game.Token);
        }
        var id = Assert.Single(red.Tokens, t => !t.FaceUp).Id;
        AssertHidden(red, id, 4, 2);
        AssertHidden(blue, id, 4, 2);
        AssertHidden(await game.Restart(), id, 4, 2);
    }

    [Fact]
    public async Task EditingPublicPackageKeepsDarkTokenDefinitions()
    {
        await using var game = new SkirmishOpeningTests.Game();
        var demo = WithSecret(await game.Demo());
        var start = demo.Scenarios.Single(s => s.Id == "supplies");
        await game.Join(demo with
        {
            Scenarios = [start with { Tokens = [new(SecretId, 4, 2) { FaceUp = false }, .. start.Tokens, new(SecretId, 5, 2) { FaceUp = false }] }]
        });
        using var http = game.App.CreateClient();
        var shown = (await http.GetFromJsonAsync<PackageDef>("/api/packages/opening", game.Token))!;
        var scenario = shown.Scenarios.Single();
        // 编辑器看不到定义。删掉一枚暗面标记、改名后保存，剩下那枚仍要认得出来。
        using var saved = await http.PutAsJsonAsync("/api/packages/opening", shown with
        {
            Scenarios = [scenario with { Name = "改名", Tokens = scenario.Tokens[1..] }]
        }, game.Token);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(game.Token));
        var room = await TableSession.Create(http, game.Token, packageId: "opening");
        await using var player = new TableSession(game.App);
        var view = await player.Join(room, "红队", "p1", game.Token);
        var token = Assert.Single(view.Tokens, t => !t.FaceUp);
        Assert.Equal((5, 2), (token.X, token.Y));
        view = await player.Apply(new { type = "token.flip", tokenId = token.Id }, game.Token);
        Assert.Equal(SecretId, view.Tokens.Single(t => t.Id == token.Id).DefId);

        // 挪到别的格子就找不回原来的定义，直接拒绝，不猜。
        using var moved = await http.PutAsJsonAsync("/api/packages/opening", shown with
        {
            Scenarios = [scenario with { Tokens = [scenario.Tokens[0] with { X = 1, Y = 1 }] }]
        }, game.Token);
        Assert.Contains("暗面标记", await moved.Content.ReadAsStringAsync(game.Token));
        Assert.False(moved.IsSuccessStatusCode);
    }
}
