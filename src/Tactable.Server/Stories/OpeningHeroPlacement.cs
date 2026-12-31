using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal static class OpeningHeroPlacement
{
    internal const string ChooseHero = "story.chooseOpeningHero";
    internal const string PlaceHero = "story.placeOpeningHero";
    private const string Seat = "p2";

    private sealed record Order(string[] RemainingGroupIds);
    private sealed record Placement(string[] RemainingGroupIds, string GroupId, Cell[] Cells, int[]? Turned = null);

    internal static void Register(RuleHooks hooks)
    {
        hooks.RegisterChoice(ChooseHero, (rules, option, data) =>
        {
            var order = data!.Value.Deserialize<Order>(Database.Json)!;
            if (order.RemainingGroupIds.Length == 0)
                rules.Story!.RunOpeningSetupActions();
            else
                SelectGroup(rules, order.RemainingGroupIds, option);
        });
        hooks.RegisterChoice(PlaceHero, (rules, option, data) =>
        {
            var placement = data!.Value.Deserialize<Placement>(Database.Json)!;
            var pieces = option.Split(':')[0].Split(',');
            var cell = new Cell(int.Parse(pieces[0], System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(pieces[1], System.Globalization.CultureInfo.InvariantCulture));
            var turned = placement.Turned ?? [];
            if (option.EndsWith(":turn", StringComparison.Ordinal))
                turned = [.. turned, placement.Cells.Length];
            ChooseCells(rules, placement with { Cells = [.. placement.Cells, cell], Turned = turned });
        });
    }

    private static IEnumerable<(GroupView Group, int Index, Cell Cell)> FixedHeroes(
        BoardState board, StoryFixedHeroPlacement[]? placements, List<string> remaining)
    {
        foreach (var placement in placements ?? [])
        {
            var group = board.Groups.FirstOrDefault(group =>
                group.UnitDefId == placement.UnitDefId && remaining.Contains(group.Id));
            if (group is null)
                continue;
            remaining.Remove(group.Id);
            yield return (group, board.Figures.FindIndex(f => f.GroupId == group.Id),
                new Cell(placement.Cell[0], placement.Cell[1]));
        }
    }

    internal static HashSet<Cell>? ReservedCells(RoomState room, BoardState board)
    {
        // 只有开场前段会抢占尚未摆放的英雄格。进入英雄摆位时续接点已经清掉。
        if (board.Story is not { StartAfterHeroPlacement: not null } story)
            return null;
        var placements = room.Package.Scenarios.Single(s => s.Id == room.ScenarioId).Script?.Setup?.FixedHeroPlacements;
        var cells = new HashSet<Cell>();
        var deploying = story.StartAfterHeroPlacement.DeployingHeroes ?? [.. story.HeroGroups];
        foreach (var (_, index, cell) in FixedHeroes(board, placements, [.. deploying]))
        {
            var hero = board.Figures[index];
            cells.UnionWith(new MovementFootprint(cell, hero.W, hero.H).Cells());
        }
        return cells;
    }

    internal static string[] PlaceFixed(RuleBatchContext rules, StoryFixedHeroPlacement[]? placements, string[] deploying)
    {
        var remaining = deploying.ToList();
        foreach (var (group, index, cell) in FixedHeroes(rules.Board, placements, remaining))
        {
            var figure = rules.Board.Figures[index];
            var legal = StoryPlacement.Candidates(rules.Room, rules.Board, new(Seat), [cell], [], figure, deploy: true);
            if (legal.Length == 0)
                throw new OperationError($"英雄 {group.Label} 的固定开局部署格不可用");
            rules.Board.Figures[index] = figure with { X = cell.X, Y = cell.Y };
            BoardActions.DeploymentPush(rules, figure);
            rules.Note(new("deploy", figure.Id));
            rules.Log("deploy", $"部署英雄 {group.Label}，落在{CellLabel.For(cell.X, cell.Y)}。",
                changes: rules.TakePlacements(), summary: LogLocation.DeploymentSummary(group.Label, 1));
        }
        return [.. remaining];
    }

    internal static bool Begin(RuleBatchContext rules, string[] remaining)
    {
        var scenario = rules.Room.Package.Scenarios.Single(item => item.Id == rules.Room.ScenarioId);
        // 只有显式均分或公开入口标记默认触发选格。普通部署区仍可沿用剧本指定站位。
        var enabled = scenario.Script?.ChooseOpeningHeroPlacement
            ?? (scenario.Script?.Setup?.OpeningSplit is not null || EntranceTokens(rules).Length > 0);
        if (!enabled || remaining.Length == 0 || OpeningDeployment.For(rules, false, Origins).Origins.Length == 0)
            return false;

        OfferNext(rules, remaining);
        return true;
    }

    internal static void RestorePlacement(RoomState room, BoardState board, RuleBatch? batch)
    {
        if (batch?.Choice is not { HandlerId: ChooseHero or PlaceHero, Data: { } data } pending
            || batch.PendingMissionStart is null || board.Story is not { } story)
            return;

        var rules = new RuleBatchContext(room, board, Seat, new StoryEngine(room, board, room.Seq), new RuleHooks(), batch);
        var deploying = rules.DeployingHeroes();
        // 旧局也可能已经摆了随后要收起的棋子。先腾出它占的入口，再重算本次待选。
        foreach (var groupId in story.HeroGroups.Except(deploying))
            foreach (var figure in Figures(board, groupId).Where(f => f.X.HasValue))
                board.Figures[board.Figures.IndexOf(figure)] = figure with { X = null, Y = null };
        var placement = pending.HandlerId == PlaceHero ? data.Deserialize<Placement>(Database.Json) : null;
        var remaining = placement?.RemainingGroupIds ?? data.Deserialize<Order>(Database.Json)!.RemainingGroupIds;
        remaining = remaining.Intersect(deploying).ToArray();

        // 读档只重建问题，不执行剧情。即使只剩一个落格，也留给玩家确认。
        batch.Choice = null;
        if (placement is not null && deploying.Contains(placement.GroupId))
            ChooseCells(rules, placement with { RemainingGroupIds = remaining }, restoring: true);
        else if (remaining.Length > 0)
            OfferNext(rules, remaining, restoring: true);
        else
            rules.Ask(Seat, ChooseHero, "英雄已经部署完毕", [new("done", "继续")], ChooseHero,
                JsonSerializer.SerializeToElement(new Order([]), Database.Json));
        batch.Choice = batch.Choice! with { Id = pending.Id };
    }

    private static void OfferNext(RuleBatchContext rules, string[] groupIds, bool restoring = false)
    {
        if (groupIds.Length == 0)
        {
            rules.Story!.RunOpeningSetupActions();
            return;
        }
        var origins = OpeningDeployment.For(rules, false, Origins).Origins;
        var options = groupIds.Where(id =>
        {
            var figures = Figures(rules.Board, id);
            return StoryPlacement.NearestDeploymentCells(rules.Room, rules.Board, figures[0], origins,
                [], figures.Length - 1).Length > 0;
        }).Select(id => new ChoiceOptionView(id, rules.Board.Groups.Single(group => group.Id == id).Label)).ToArray();
        if (options.Length == 0)
            throw new OperationError("没有足够的合法英雄开局部署格");
        if (options is [var only])
        {
            SelectGroup(rules, groupIds, only.Id, restoring);
            return;
        }
        rules.Ask(Seat, ChooseHero, "先把哪名英雄放进部署区？", options, ChooseHero,
            JsonSerializer.SerializeToElement(new Order(groupIds), Database.Json));
    }

    private static void SelectGroup(RuleBatchContext rules, string[] groupIds, string groupId, bool restoring = false) =>
        ChooseCells(rules, new(groupIds.Where(id => id != groupId).ToArray(), groupId, []), restoring);

    private static void ChooseCells(RuleBatchContext rules, Placement placement, bool restoring = false)
    {
        var figures = Figures(rules.Board, placement.GroupId);
        var deployment = OpeningDeployment.For(rules, false, Origins);
        var selected = placement.Cells;
        var turned = placement.Turned ?? [];
        var later = rules.Board.Figures.Count(item => placement.RemainingGroupIds.Contains(item.GroupId));
        var candidates = deployment.Next(rules, figures, ref selected, ref turned, later, restoring);
        if (candidates.Length > 0)
        {
            var figure = figures[selected.Length];
            var options = candidates.Select(fit => fit.Option(figure.W)).ToArray();
            rules.Ask(Seat, StoryEngine.PlacementChoiceKind, "把英雄放到部署区哪格？", options, PlaceHero,
                JsonSerializer.SerializeToElement(placement with { Cells = selected, Turned = turned }, Database.Json),
                new(figure.Id, GroupDisplay.InSentence(rules.Room, rules.Board, figure, "p2"), selected.Length + 1, figures.Length, selected));
            return;
        }
        for (var i = 0; i < figures.Length; i++)
        {
            var figure = figures[i];
            var cell = selected[i];
            rules.Board.Figures[rules.Board.Figures.FindIndex(item => item.Id == figure.Id)] =
                figure with { X = cell.X, Y = cell.Y };
            BoardActions.DeploymentPush(rules, figure);
            rules.Note(new("deploy", figure.Id));
        }
        var group = rules.Board.Groups.Single(item => item.Id == placement.GroupId);
        var points = StoryDeploymentCells.ResolveRegions(StoryDeploymentCells.CurrentStage(rules.Room, rules.Board), rules.Board)
            .Where(r => !r.PrivateLocation && (r.Id == "entrance" || r.Deployment?.Seat == Seat)
                && r.Cells.Any(c => deployment.Origins.Contains(new(c[0], c[1])))).ToArray();
        var point = points.FirstOrDefault(r => r.Cells.Any(c => selected.Contains(new(c[0], c[1]))))
            ?? (points.Length == 1 ? points[0] : null);
        var pointName = point is not null ? LogLocation.PointName(point) : EntranceTokens(rules).Length > 0 ? "入口" : null;
        var origin = pointName is null ? "" : $"从{pointName}进场，";
        rules.Log("deploy", $"部署英雄 {group.Label}，{origin}落在{LogLocation.Cells(selected)}。",
            changes: rules.TakePlacements(), summary: LogLocation.DeploymentSummary(group.Label, selected.Length, pointName));
        OfferNext(rules, placement.RemainingGroupIds);
    }

    private static Cell[] EntranceTokens(RuleBatchContext rules) =>
        rules.Board.Tokens.Where(token => token.DefId == "entrance" && token.FaceUp
                && StoryDeploymentCells.OnGround(rules.Board, token) && StoryVisibility.CanSeeToken(rules.Board.Story!, token.Id, null))
            .Select(token => new Cell(token.X, token.Y)).Distinct().ToArray();

    internal static Cell[] Origins(RuleBatchContext rules)
    {
        var entrances = EntranceTokens(rules);
        if (entrances.Length > 0)
            return entrances;

        var entranceRegions = StoryDeploymentCells.ResolveRegions(
                StoryDeploymentCells.CurrentStage(rules.Room, rules.Board), rules.Board)
            .Where(region => region.Id == "entrance")
            .SelectMany(region => region.Cells)
            .Select(cell => new Cell(cell[0], cell[1])).Distinct().ToArray();
        if (entranceRegions.Length > 0)
            return entranceRegions;

        var deploymentPoints = StoryDeploymentCells.ActivePoints(rules.Room, rules.Board, Seat);
        if (deploymentPoints.Count > 0)
            return [.. deploymentPoints];

        var scenario = rules.Room.Package.Scenarios.Single(item => item.Id == rules.Room.ScenarioId);
        return scenario.Zones.Where(zone => zone.Seat == Seat).SelectMany(zone => zone.Cells)
            .Select(cell => new Cell(cell[0], cell[1])).Distinct().ToArray();
    }

    private static FigureView[] Figures(BoardState board, string groupId) =>
        board.Figures.Where(figure => figure.GroupId == groupId).ToArray();
}
