using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    internal bool HasSeatCompanionDeploymentCandidate() =>
        state.Steps.FirstOrDefault()?.Operation.Type != "deploySeatCompanion"
        || SeatCompanionDeployment().Points.Length > 0;

    private (UnitDef? Unit, GroupView? Previous, (Cell Point, MovementFootprint[] Cells)[] Points) SeatCompanionDeployment()
    {
        if (rules.Room.Mode != "campaign" || Board.Story is not { ResultId: null }
            || state.Trigger.Timing != RuleTiming.MissionStart && !EffectRuntime.InOptionalDeployment(rules))
            return (null, null, []);

        var unit = rules.Room.Package.Units.FirstOrDefault(item => item.Id == ArgText("unitDefId"));
        if (unit is null || unit.Side is not null && unit.Side != Seat
            || unit.Mode is not null && unit.Mode != rules.Room.Mode
            || rules.Room.Package.Scenarios.Single(scenario => scenario.Id == rules.Room.ScenarioId)
                .Script?.RosterExclusions?.GetValueOrDefault(Seat)?.Contains(unit.Id) == true)
            return (null, null, []);
        var previous = Board.Groups.Find(group => group.IsCompanion && group.UnitDefId == unit.Id);
        if (previous is not null && (previous.Owner != Seat || !previous.SeatCompanion || previous.SharedActivationWith is not null))
            return (null, null, []);

        // 重新部署确认前保留原棋子。计算新落点时把它视为已离场。
        var label = ContentName.Display(unit.Name, unit.NameZh);
        var prototype = new FigureView(previous?.FigureIds[0] ?? "", "", Seat, unit.Id, label, null, null,
            unit.Size.W, unit.Size.H, 0, 0, [], [], false);
        var window = Board.Story.DeploymentWindow;
        var strict = window?.StrictRegion == true;
        var origins = window?.RegionId is not null || strict
            ? BoardActions.FreeDeploymentOrigins(rules) ?? []
            : StoryDeploymentCells.ActivePoints(rules.Room, Board, Seat).ToArray();
        var area = strict ? origins.ToHashSet() : null;
        var placement = new StoryPlacementDef(Seat) { Origin = new("activeDeployment"), Nearest = true, StrictRegion = strict };
        var excluded = Seat == "p1" && state.Trigger.Timing != RuleTiming.MissionStart
            ? StoryDeploymentCells.NearHeroes(rules.Room, Board, prototype) : null;
        var points = origins
            .OrderBy(cell => cell.Y).ThenBy(cell => cell.X)
            .Select(point => (Point: point, Cells: StoryPlacement.Fits(rules.Room, Board, placement,
                area, [point], prototype, deploy: true, excluded: excluded)))
            .Where(item => item.Cells.Length > 0).ToArray();
        return (unit, previous, points);
    }

    private void PlaceSharedCompanion()
    {
        if (rules.Room.Mode != "campaign" || Board.Story is not { ResultId: null } story)
            return;
        var unit = rules.Room.Package.Units.Single(item => item.Id == ArgText("unitDefId"));
        if (unit.Side is not null && unit.Side != Seat || unit.Mode is not null && unit.Mode != rules.Room.Mode
            || rules.Room.Package.Scenarios.Single(item => item.Id == rules.Room.ScenarioId)
                .Script?.RosterExclusions?.GetValueOrDefault(Seat)?.Contains(unit.Id) == true)
            return;

        var previous = Board.Groups.Find(group => group.IsCompanion && group.UnitDefId == unit.Id);
        if (previous is not null && (previous.Owner != Seat || previous.SharedActivationWith is null
            || Board.Figures.Any(figure => figure.GroupId == previous.Id && EffectRuntime.InPlay(figure))))
            return;

        // 直接放在点上，允许同格。部署区的后续格是编队站位，不能当作另一处部署点。
        var points = StoryDeploymentCells.ResolveRegions(StoryDeploymentCells.CurrentStage(rules.Room, Board), Board)
            .Where(region => region.Deployment?.Seat == Seat && story.ActiveRegions.Contains(region.Id))
            .SelectMany(region => region.Cells.Take(1)).Select(cell => new Cell(cell[0], cell[1])).ToHashSet();
        points.UnionWith(StoryDeploymentCells.FromTokens(Board, rules.Room.Package, Seat));
        var cells = StoryPlacement.Candidates(rules.Room, Board, new(Seat) { AllowOccupied = true }, points, [], null);
        var label = ContentName.Display(unit.Name, unit.NameZh);
        if (PickCell("sharedCompanionPoint", cells, $"{label}用哪个部署点？", deploymentCell: true) is not { } cell)
            return;

        RemoveCompanion(previous);
        var group = BoardActions.AddGroup(Board, unit, Seat, label, activationTokens: 0) with
        {
            SeatCompanion = true, Activated = true, SharedActivationWith = Read<string[]>("sharedActivationWith")
        };
        Board.Groups[^1] = group;
        BoardActions.WriteStatusPlacement(Board, Board.Figures[^1], cell);
        GroupAttachments.Deployed(rules, group);
        rules.Log("companion.place", $"放置 {label}{LogLocation.To(rules.Room, Board, cell.X, cell.Y)}。", Audience,
            changes: [new("deploy", Board.Figures[^1].Id)]);
        state.Changed = true;
    }

    private void DeploySeatCompanion()
    {
        var (unit, previous, points) = SeatCompanionDeployment();
        if (unit is null || PickCell("companionDeploymentPoint", points.Select(item => item.Point).ToArray(),
            "同伴用哪个部署点？") is not { } point)
            return;
        var label = ContentName.Display(unit.Name, unit.NameZh);
        if (PickFit("companionDeploymentCell", unit.Size.W, points.Single(item => item.Point == point).Cells, $"把{label}放到哪格？")
            is not { } fit)
            return;

        var cell = fit.Cell;
        RemoveCompanion(previous);
        var group = BoardActions.AddGroup(Board, unit, Seat, label) with { SeatCompanion = true };
        Board.Groups[^1] = group;
        var figure = fit.Orient(Board.Figures[^1]);
        BoardActions.WriteStatusPlacement(Board, figure, cell);
        BoardActions.DeploymentPush(rules, figure);
        GroupAttachments.Deployed(rules, group);
        rules.Log("companion.deploy", $"部署 {label}{LogLocation.To(rules.Room, Board, cell.X, cell.Y)}。", Audience,
            changes: [new("deploy", figure.Id)]);
        state.Changed = true;
    }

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
            .Where(point => StoryPlacement.Fits(rules.Room, planned, placement, null, [point], figures[0],
                measureFootprint: true).Length >= minimumCells)
            .ToArray();
        if (PickCell("deploymentPoint", points, "整组用哪个部署点？") is not { } origin)
            return;

        var nearest = placement with { Nearest = true };
        var placed = new List<FigureView>();
        foreach (var (figure, index) in figures.Select((figure, index) => (figure, index)))
        {
            var candidates = StoryPlacement.Fits(rules.Room, planned, nearest, null, [origin], figure,
                measureFootprint: true);
            var selectedCells = placed.Select(item => new Cell(item.X!.Value, item.Y!.Value)).ToArray();
            if (PickFit($"place:{figure.Id}", figure.W, candidates, $"把{GroupDisplay.InSentence(rules.Room, Board, figure, Seat)}放到哪格？",
                new(figure.Id, GroupDisplay.InSentence(rules.Room, Board, figure, Seat), index + 1, figures.Length, selectedCells))
                is not { } fit)
                return;
            var moved = fit.Orient(figure) with { X = fit.Cell.X, Y = fit.Cell.Y };
            planned.Figures.Add(moved);
            placed.Add(moved);
        }

        foreach (var figure in placed)
            ReplaceFigure(figure);
        state.Changed = true;
    }

    internal bool HasAdjacentReinforcementCandidate() =>
        state.Steps.FirstOrDefault()?.Operation.Type != "reinforceAdjacent"
        || (!Read<bool>("shuffleSource") || Board.Zones.Any(z => z.Id == $"{Seat}-deck" && !z.Disabled))
            && AdjacentReinforcements().Any();

    private IEnumerable<(FigureView Figure, MovementFootprint[] Cells)> AdjacentReinforcements()
    {
        if (rules.Room.Mode != "skirmish")
            yield break;
        var limit = Read<int?>("maxReinforceCost");
        var tag = ArgText("tag");
        foreach (var figure in Board.Figures.Where(f => f.Owner == Seat && f.Defeated))
        {
            var unit = FigureDamage.Unit(rules.Room.Package, figure);
            if (unit.Tags?.Contains(tag) != true
                || limit is not null && (unit.ReinforceCost is not { } cost || cost > limit))
                continue;
            // 同名的另一组不能提供落点。用完整底座判断相邻，不向外扩到最近空格。
            var members = Board.Figures.Where(f => f.GroupId == figure.GroupId && EffectRuntime.InPlay(f))
                .Select(f => MeasureTarget.ForFigure(f.Id)).ToArray();
            if (members.Length == 0)
                continue;
            var geometry = Geometry(figure);
            var cells = StoryPlacement.Fits(rules.Room, Board, new(Seat), null, [], figure)
                .Where(fit => fit.Cells()
                    .Any(point => members.Any(member => geometry.IsAdjacent(member, MeasureTarget.At(point)))))
                .ToArray();
            if (cells.Length > 0)
                yield return (figure, cells);
        }
    }

    private void ReinforceAdjacent()
    {
        var candidates = AdjacentReinforcements().ToArray();
        var options = candidates.Select(item => new ChoiceOptionView(item.Figure.Id,
            GroupDisplay.InSentence(rules.Room, Board, item.Figure, Seat))).ToArray();
        if (Pick("reinforceFigure", options, "增援哪枚已被击败的棋子？") is not { } id)
            return;
        var (figure, cells) = candidates.Single(item => item.Figure.Id == id);
        var label = GroupDisplay.InSentence(rules.Room, Board, figure, Seat);
        if (PickFit("reinforceCell", figure.W, cells, $"{label}放在同组棋子旁哪格？", new(id, label, 1, 1, [])) is not { } fit)
            return;
        var cell = fit.Cell;
        BoardActions.RestoreDefeatedFigure(rules, fit.Orient(figure), cell);
        if (Read<bool>("shuffleSource"))
        {
            // 只移动本次打出的实例。结算收尾时场上已无此牌，不再进入弃牌堆。
            var play = Board.Zones.Single(z => z.Id == $"{Seat}-play");
            var deck = Board.Zones.Single(z => z.Id == $"{Seat}-deck");
            MoveSelectedCard(play, deck, Source.CardId!, shuffle: true);
        }
        rules.Log("figure.reinforce", $"增援 {label}{LogLocation.To(rules.Room, Board, cell.X, cell.Y)}。", Audience,
            changes: [new("reinforce", figure.Id)]);
        state.Changed = true;
    }

    private bool HasDefeatedFigureDeploymentCandidate() =>
        state.Steps.FirstOrDefault()?.Operation.Type != "redeployDefeatedFigure"
        || CanReturnDefeatedFigure();

    private bool CanReturnDefeatedFigure() =>
        DefeatedFigureForDeployment() is { } figure && DefeatedDeploymentPoints(figure).Any();

    private FigureView? DefeatedFigureForDeployment() =>
        rules.Story is { IsEnded: false } && Reference("defeat.kind") == "defeated"
            ? Board.Figures.Find(figure => figure.Id == state.Window.FigureId && figure.Defeated
                && figure.Owner == Seat && StoryVisibility.CanSeeGroup(Board, figure.GroupId, Seat)
                && StatusDeployment.AllowsReturn(Board, figure.GroupId, !GroupAttachments.OffMap(Board, figure.GroupId)))
            : null;

    private IEnumerable<(Cell Point, MovementFootprint[] Cells)> DefeatedDeploymentPoints(FigureView figure)
    {
        var placement = new StoryPlacementDef(Seat) { Origin = new("activeDeployment"), Nearest = true };
        return StoryDeploymentCells.ActivePoints(rules.Room, Board, Seat)
            .OrderBy(cell => cell.Y).ThenBy(cell => cell.X)
            .Select(point => (Point: point, Cells: StoryPlacement.Fits(rules.Room, Board, placement,
                null, [point], figure, deploy: true)))
            .Where(item => item.Cells.Length > 0);
    }

    private void RedeployDefeatedFigure()
    {
        if (DefeatedFigureForDeployment() is not { } figure)
            return;
        var points = DefeatedDeploymentPoints(figure).ToArray();
        if (PickCell("redeployPoint", points.Select(item => item.Point).ToArray(), "用哪个部署点？") is not { } point)
            return;
        var label = GroupDisplay.InSentence(rules.Room, Board, figure, Seat);
        if (PickFit("redeployCell", figure.W, points.Single(item => item.Point == point).Cells, $"把{label}放到哪格？",
                new(figure.Id, label, 1, 1, [])) is not { } fit)
            return;

        var newlyDeployed = GroupAttachments.OffMap(Board, figure.GroupId);
        var cell = fit.Cell;
        BoardActions.RestoreDefeatedFigure(rules, fit.Orient(figure), cell);
        if (newlyDeployed)
            rules.Story!.CompleteGroupDeployment(figure.GroupId);
        rules.Log("figure.redeploy", $"重新部署 {label}{LogLocation.To(rules.Room, Board, cell.X, cell.Y)}。", Audience,
            changes: [new(newlyDeployed ? "deploy" : "reinforce", figure.Id)]);
        state.Changed = true;
    }

    internal bool HasTemporaryDeploymentCandidate() =>
        state.Steps.FirstOrDefault()?.Operation.Type != "deployTemporaryUnit" || TemporaryDeploymentPlan() is not null;

    private sealed record TemporaryPlan(UnitDef Unit, FigureView Figure, Cell[]? Origins, ChoiceOptionView[] Links);

    private TemporaryPlan? TemporaryDeploymentPlan()
    {
        if (Seat != "p1" || rules.Story is not { IsEnded: false } story
            || story.AvailableAdditionalOpenDeploymentUnits([ArgText("unitDefId")!], 1).FirstOrDefault() is not { } unit)
            return null;
        var link = Read<TargetSpec>("linkTo");
        ChoiceOptionView[] links = link is null ? [] : Candidates(link, limit: false)
            .Where(target => target.Figure is { } figure && EffectRuntime.InPlay(figure))
            .Select(TargetOption).ToArray();
        if (link is not null && links.Length == 0)
            return null;

        // 先按底座试放。没有合法格时不公开议程，选完所有选项前也不创建部署组。
        var figure = new FigureView("", "", "p1", unit.Id, ContentName.Display(unit.Name, unit.NameZh),
            null, null, unit.Size.W, unit.Size.H, 0, 0, [], [], false);
        var origins = BoardActions.FreeDeploymentOrigins(rules)?.Where(point =>
            BoardActions.FreeDeploymentCells(rules.Room, Board, figure, 0, point).Length > 0).ToArray();
        if (origins is { Length: 0 } || origins is null
            && BoardActions.FreeDeploymentCells(rules.Room, Board, figure, 0, null).Length == 0)
            return null;
        return new(unit, figure, origins, links);
    }

    private void DeployTemporaryUnit()
    {
        if (TemporaryDeploymentPlan() is not { } plan)
            return;
        Cell? origin = null;
        if (plan.Origins is { } origins)
        {
            origin = PickCell("temporaryPoint", origins, "用哪个部署点？", hideOptionCount: true);
            if (origin is null)
                return;
        }
        var cells = BoardActions.FreeDeploymentCells(rules.Room, Board, plan.Figure, 0, origin);
        if (PickFit("temporaryCell", plan.Figure.W, cells, $"把{plan.Figure.Label}部署在哪格？", hideOptionCount: true) is not { } fit)
            return;
        string? linkedId = null;
        if (plan.Links.Length > 0)
        {
            linkedId = Pick("temporaryLink", plan.Links, ArgText("prompt")!, hideOptionCount: true);
            if (linkedId is null)
                return;
        }

        var group = BoardActions.AddGroup(Board, plan.Unit, Seat, plan.Figure.Label);
        var figure = Board.Figures.Single(item => item.GroupId == group.Id);
        Board.Story!.AdditionalOpenDeploymentGroups.Add(group.Id);
        Board.Story.TemporaryDeployments[figure.Id] = new(linkedId, ArgText("attackRestriction"), Source.CardId);
        var log = BoardActions.PlaceFreeDeploymentGroup(rules, group.Id, [fit.Orient(figure)], [fit.Cell]);
        if (linkedId is not null)
            log += $"，关联{plan.Links.Single(option => option.Id == linkedId).Label}";
        rules.Log("status.deploy", log, changes: rules.TakePlacements());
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
        if (Pick("freeDeploymentGroup", options, ArgText("prompt")!, choosingSeat: "p1", hideOptionCount: true) is not { } groupId)
            return;

        var figures = Board.Figures.Where(figure => figure.GroupId == groupId).ToArray();
        var hidden = !StoryVisibility.CanSeeGroup(Board, groupId, null);
        var origins = BoardActions.FreeDeploymentOrigins(rules);
        Cell? origin = null;
        if (origins is not null)
        {
            var usable = origins.Where(point => BoardActions.FreeDeploymentCells(rules.Room, Board,
                figures[0], figures.Length - 1, point).Length > 0).ToArray();
            origin = PickCell("freeDeploymentPoint", usable, "用哪个部署点？", choosingSeat: "p1", hideOptionCount: hidden);
            if (origin is null)
                return;
        }

        // 选完所有棋子的落点再放上桌。待选过程中对手仍看不到这个组。
        var planned = Board with { Figures = [.. Board.Figures] };
        var selected = new List<Cell>();
        foreach (var (figure, index) in figures.Select((figure, index) => (figure, index)))
        {
            var cells = BoardActions.FreeDeploymentCells(rules.Room, planned, figure, figures.Length - index - 1, origin);
            if (PickFit($"freeDeploy:{figure.Id}", figure.W, cells, "部署在哪格？",
                new(figure.Id, GroupDisplay.InSentence(rules.Room, Board, figure, Seat), index + 1, figures.Length, [.. selected]),
                choosingSeat: "p1", hideOptionCount: hidden) is not { } fit)
                return;
            var cell = fit.Cell;
            figures[index] = fit.Orient(figure);
            planned.Figures[planned.Figures.FindIndex(item => item.Id == figure.Id)] =
                figures[index] with { X = cell.X, Y = cell.Y, Defeated = false };
            selected.Add(cell);
        }

        var log = BoardActions.PlaceFreeDeploymentGroup(rules, groupId, figures, selected);
        rules.Log("status.deploy", log, changes: rules.TakePlacements());
        state.Changed = true;
    }

    private MovementFootprint? PickFit(string key, int width, MovementFootprint[] fits, string prompt,
        PlacementChoiceView? placement = null, string? choosingSeat = null, bool hideOptionCount = false)
    {
        // 续跑时已按存档里的待选验证过编号。旧存档允许的原朝向落点不一定仍是两种朝向中最近的。
        if (state.Selections.TryGetValue(key, out var saved) && TryCell(saved, out var cell)
            && fits.FirstOrDefault() is { } shape && shape.W != shape.H)
            return new(cell, width, shape.W == width ? shape.H : shape.W);
        var options = fits.Select(fit => fit.Option(width, $"cell:{fit.Cell.X}:{fit.Cell.Y}")).ToArray();
        return Pick(key, options, prompt, placement, choosingSeat: choosingSeat, hideOptionCount: hideOptionCount,
            deploymentCell: true) is { } id
            ? fits[Array.FindIndex(options, option => option.Id == id)] : null;
    }

    private Cell? PickCell(string key, Cell[] candidates, string prompt, PlacementChoiceView? placement = null,
        string? choosingSeat = null, bool deploymentCell = false, bool hideOptionCount = false)
    {
        var options = candidates.Select(cell => new ChoiceOptionView(
            $"cell:{cell.X}:{cell.Y}", CellLabel.For(cell.X, cell.Y)) { Cell = cell }).ToArray();
        return Pick(key, options, prompt, placement, choosingSeat: choosingSeat, hideOptionCount: hideOptionCount,
            deploymentCell: deploymentCell) is { } id
            && TryCell(id, out var cell)
            ? cell : null;
    }
}
