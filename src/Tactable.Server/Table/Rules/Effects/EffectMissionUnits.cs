using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

// 任务里半路加入一方的单位。没放出来之前是一枚标记，加入后就是普通棋子。
internal sealed partial class EffectExecution
{
    private void TokenToUnit()
    {
        if (Target(legal: item => item.Kind == "token" && !Board.Interaction.Carriers.ContainsKey(item.Id)) is not { } target)
            return;
        var unit = rules.Room.Package.Units.Single(item => item.Id == ArgText("unitDefId"));
        var label = ContentName.Display(unit.Name, unit.NameZh);
        var token = Board.Tokens.Single(item => item.Id == target.Id);
        // 标记所在格放得下就放那里，被占了改放最近的空位。
        var prototype = new FigureView("", "", Seat, unit.Id, label, null, null, unit.Size.W, unit.Size.H, 0, 0, [], [], false);
        var cells = StoryPlacement.NearestDeploymentCells(rules.Room, Board, prototype, [new(token.X, token.Y)], [], 0, replacingToken: token);
        if (PickFit("unitCell", prototype.W, cells, $"把{label}放到哪格？", hideOptionCount: true) is not { } fit)
            return;

        new BoardActions(rules.Room, Board, Seat, default, rules).RemoveBoardToken(token);
        var group = BoardActions.AddGroup(Board, unit, Seat, label) with { SeatCompanion = Read<bool>("companion") };
        Board.Groups[^1] = group;
        var cell = fit.Cell;
        var figure = fit.Orient(Board.Figures[^1]);
        BoardActions.WriteStatusPlacement(Board, figure, cell);
        GroupAttachments.Deployed(rules, group);
        rules.Log("unit.join", $"{EffectLabel}，{label} 加入 {rules.Room.Seats[Seat].Label}{LogLocation.To(rules.Room, Board, cell.X, cell.Y, "，位于")}",
            changes: [new("token.remove", TokenId: token.Id), new("deploy", figure.Id)]);
        state.Changed = true;
    }

    private void DiscardFigure()
    {
        if (rules.Room.Mode != "campaign"
            || Target(legal: item => item.Figure is { Owner: "p1" } figure && EffectRuntime.InPlay(figure)
                && Board.Groups.Find(group => group.Id == figure.GroupId) is { SeatCompanion: false }
                && !FigureDamage.Unit(rules.Room.Package, figure).Unique) is not { Figure: { } target })
            return;
        rules.Log("figure.discard", $"{EffectLabel}，弃置 {GroupDisplay.InSentence(rules.Room, Board, target)}", Audience);
        FigureDamage.Discard(rules, target);
        state.Changed = true;
    }

    // 只移出不算部署组的单位。
    private void RemoveMissionUnit()
    {
        if (Target(legal: item => item.Figure is { } figure && EffectRuntime.InPlay(figure)
                && Board.Groups.Find(group => group.Id == figure.GroupId)?.SeatCompanion == true) is not { Figure: { } figure })
            return;
        rules.Log("unit.leave", $"{EffectLabel}，{GroupDisplay.InSentence(rules.Room, Board, figure)}移出地图");
        RemoveCompanion(Board.Groups.Single(group => group.Id == figure.GroupId));
        state.Changed = true;
    }
}
