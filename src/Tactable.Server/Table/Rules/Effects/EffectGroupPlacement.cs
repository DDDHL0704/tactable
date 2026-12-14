using Tactable.Geometry;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private void PlaceGroupNearDeployment()
    {
        var groupId = Reference(ArgText("groupRef"));
        if (Board.Groups.Find(group => group.Id == groupId && group.Owner == Seat
            && StoryVisibility.CanSeeGroup(Board, group.Id, Seat)) is not { } group)
            return;
        var figures = Board.Figures.Where(figure => figure.GroupId == group.Id && EffectRuntime.InPlay(figure)).ToArray();
        if (figures.Length == 0)
            return;

        // 组内棋子的原位置不占用候选格。等整组确认后，再一起更新桌面。
        var movingIds = figures.Select(figure => figure.Id).ToHashSet();
        var planned = Board with { Figures = Board.Figures.Where(figure => !movingIds.Contains(figure.Id)).ToList() };
        var placement = new StoryPlacementDef(Seat) { Origin = new("activeDeployment") };
        var minimumCells = figures.All(figure => figure is { W: 1, H: 1 }) ? figures.Length : 1;
        var points = StoryDeploymentCells.ActivePoints(rules.Room, Board, Seat)
            .OrderBy(cell => cell.Y).ThenBy(cell => cell.X)
            .Where(point => StoryPlacement.Candidates(rules.Room, planned, placement, null, [point], figures[0],
                measureFootprint: true).Length >= minimumCells)
            .ToArray();
        if (PickCell("deploymentPoint", points, "选择整组共用的部署点") is not { } origin)
            return;

        var nearest = placement with { Nearest = true };
        var placed = new List<FigureView>();
        foreach (var (figure, index) in figures.Select((figure, index) => (figure, index)))
        {
            var candidates = StoryPlacement.Candidates(rules.Room, planned, nearest, null, [origin], figure,
                measureFootprint: true);
            var selectedCells = placed.Select(item => new Cell(item.X!.Value, item.Y!.Value)).ToArray();
            if (PickCell($"place:{figure.Id}", candidates, $"选择 {GroupDisplay.Figure(Board, figure)} 的落点",
                new(figure.Id, GroupDisplay.Figure(Board, figure), index + 1, figures.Length, selectedCells))
                is not { } cell)
                return;
            var moved = figure with { X = cell.X, Y = cell.Y };
            planned.Figures.Add(moved);
            placed.Add(moved);
        }

        foreach (var figure in placed)
            ReplaceFigure(figure);
        state.Changed = true;
    }

    private bool HasDefeatedFigureDeploymentCandidate() =>
        state.Steps.FirstOrDefault()?.Operation.Type != "redeployDefeatedFigure"
        || DefeatedFigureForDeployment() is { } figure && DefeatedDeploymentPoints(figure).Any();

    private FigureView? DefeatedFigureForDeployment() =>
        rules.Story is { IsEnded: false } && Reference("defeat.kind") == "defeated"
            ? Board.Figures.Find(figure => figure.Id == state.Window.FigureId && figure.Defeated
                && figure.Owner == Seat && StoryVisibility.CanSeeGroup(Board, figure.GroupId, Seat))
            : null;

    private IEnumerable<(Cell Point, Cell[] Cells)> DefeatedDeploymentPoints(FigureView figure)
    {
        var placement = new StoryPlacementDef(Seat) { Origin = new("activeDeployment"), Nearest = true };
        return StoryDeploymentCells.ActivePoints(rules.Room, Board, Seat)
            .OrderBy(cell => cell.Y).ThenBy(cell => cell.X)
            .Select(point => (Point: point, Cells: StoryPlacement.Candidates(rules.Room, Board, placement,
                null, [point], figure, deploy: true)))
            .Where(item => item.Cells.Length > 0);
    }

    private void RedeployDefeatedFigure()
    {
        if (DefeatedFigureForDeployment() is not { } figure)
            return;
        var points = DefeatedDeploymentPoints(figure).ToArray();
        if (PickCell("redeployPoint", points.Select(item => item.Point).ToArray(), "选择部署点") is not { } point)
            return;
        var label = GroupDisplay.Figure(Board, figure);
        if (PickCell("redeployCell", points.Single(item => item.Point == point).Cells, $"选择 {label} 的落点",
                new(figure.Id, label, 1, 1, [])) is not { } cell)
            return;

        // 击败结束当前棋子的激活，即使落点可以自动选定。
        if (Board.Activation is { } active && active.FigureId == figure.Id)
            ActionEngine.EndActivation(rules, active);
        BoardActions.WriteStatusPlacement(Board, figure, cell);
        var unit = FigureDamage.Unit(rules.Room.Package, figure);
        if (unit.Unique)
            Board.DefeatedUniqueUnits.Remove(unit.Name);
        rules.Log("figure.redeploy", $"将 {label} 重新部署到{CellLabel.For(cell.X, cell.Y)}。", Audience);
        state.Changed = true;
    }

    private bool HasRequiredFreeDeploymentCandidate() =>
        state.Steps.FirstOrDefault()?.Operation.Type != "deployOpenGroupFree"
        || FreeDeploymentCandidates().Length > 0;

    private GroupView[] FreeDeploymentCandidates() =>
        rules.Story is { IsEnded: false } && state.Trigger.Timing is
            (RuleTiming.RoundStatus or RuleTiming.RoundEnd or RuleTiming.ActivationEnd or RuleTiming.ActivationBeforeStart)
            ? BoardActions.FreeDeploymentGroups(rules, Read<string[]>("unitDefIds")!)
            : [];

    private void DeployOpenGroupFree()
    {
        var candidates = FreeDeploymentCandidates();
        var options = candidates.Select(group => new ChoiceOptionView(group.Id, GroupDisplay.Group(Board, group))).ToArray();
        if (Pick("freeDeploymentGroup", options, ArgText("prompt")!, choosingSeat: "p1") is not { } groupId)
            return;

        var figures = Board.Figures.Where(figure => figure.GroupId == groupId).ToArray();
        var origins = BoardActions.FreeDeploymentOrigins(rules);
        Cell? origin = null;
        if (origins is not null)
        {
            var usable = origins.Where(point => BoardActions.FreeDeploymentCells(rules.Room, Board,
                figures[0], figures.Length - 1, point).Length > 0).ToArray();
            origin = PickCell("freeDeploymentPoint", usable, "选择部署点", choosingSeat: "p1");
            if (origin is null)
                return;
        }

        // 选完所有棋子的落点再放上桌。待选过程中对手仍看不到这个组。
        var planned = Board with { Figures = [.. Board.Figures] };
        var selected = new List<Cell>();
        foreach (var (figure, index) in figures.Select((figure, index) => (figure, index)))
        {
            var cells = BoardActions.FreeDeploymentCells(rules.Room, planned, figure, figures.Length - index - 1, origin);
            if (PickCell($"freeDeploy:{figure.Id}", cells, "选择部署格",
                new(figure.Id, GroupDisplay.Figure(Board, figure), index + 1, figures.Length, [.. selected]),
                choosingSeat: "p1") is not { } cell)
                return;
            planned.Figures[planned.Figures.FindIndex(item => item.Id == figure.Id)] =
                figure with { X = cell.X, Y = cell.Y, Defeated = false };
            selected.Add(cell);
        }

        var log = BoardActions.PlaceFreeDeploymentGroup(rules, groupId, figures, selected);
        rules.Log("status.deploy", log);
        state.Changed = true;
    }

    private Cell? PickCell(string key, Cell[] candidates, string prompt, PlacementChoiceView? placement = null,
        string? choosingSeat = null)
    {
        var options = candidates.Select(cell => new ChoiceOptionView(
            $"cell:{cell.X}:{cell.Y}", CellLabel.For(cell.X, cell.Y)) { Cell = cell }).ToArray();
        return Pick(key, options, prompt, placement, choosingSeat: choosingSeat) is { } id && TryCell(id, out var cell)
            ? cell : null;
    }
}
