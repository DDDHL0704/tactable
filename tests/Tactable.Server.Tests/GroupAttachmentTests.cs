using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class GroupAttachmentTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpeningAttachmentSurvivesRestartAndCanReturnAfterLastDefeat(bool skipFirst)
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
                  {"id":"attach-plan","schemaVersion":1,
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
        var cells = ready.Figures.Where(figure => figure.GroupId == target.Id).Select(figure => new { x = figure.X, y = figure.Y });
        var deployed = await restored.Apply(new { type = "status.deploy", groupId = target.Id, cells }, token);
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
