using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal static class OpeningAllies
{
    internal const string ChooseAlly = "story.openingAlly";
    private const string PlaceAlly = "story.placeOpeningAlly";
    private const string FinishAlly = "story.finishOpeningAlly";
    private const string Skip = "skip";
    private const string Seat = "p2";

    private sealed record Placement(string GroupId, Cell[] Cells, string? RewardId = null, int[]? Turned = null);

    internal static void Register(RuleHooks hooks)
    {
        hooks.RegisterChoice(ChooseAlly, (rules, option, data) =>
        {
            if (option == Skip)
                return;
            var unit = rules.Room.Package.Units.Single(item => item.Id == option["unit:".Length..]);
            var group = BoardActions.AddGroup(rules.Board, unit, Seat, ContentName.Display(unit.Name, unit.NameZh));
            ChooseCells(rules, new(group.Id, [], data?.GetString()));
        });
        hooks.RegisterChoice(PlaceAlly, (rules, option, data) =>
        {
            var placement = data!.Value.Deserialize<Placement>(Database.Json)!;
            var parts = option.Split(':')[0].Split(',');
            var cell = new Cell(int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
            var turned = placement.Turned ?? [];
            if (option.EndsWith(":turn", StringComparison.Ordinal))
                turned = [.. turned, placement.Cells.Length];
            ChooseCells(rules, placement with { Cells = [.. placement.Cells, cell], Turned = turned });
        });
        hooks.RegisterContinuation(FinishAlly, (rules, trigger) =>
            FinishPlacement(rules, trigger.Data!.Value.Deserialize<Placement>(Database.Json)!));
    }

    internal static string UndoSummary(RoomState room, BoardState before)
    {
        var board = room.Board;
        // 逐枚选格时整组还没上图。只说公开的组名和已选枚数，不报格子或奖励。
        if (room.PendingBatch?.Choice is { HandlerId: PlaceAlly, Placement: { } placement }
            && board.Figures.Find(f => f.Id == placement.FigureId) is { } member
            && StoryVisibility.CanSeeFigure(board, member.Id, null)
            && StoryVisibility.CanSeeGroup(board, member.GroupId, null)
            && board.Groups.Find(g => g.Id == member.GroupId) is { } pending)
        {
            var name = GroupDisplay.Group(board, pending);
            return placement.SelectedCells.Length == 0
                ? $"已选择盟友{name}，撤销后重新选盟友"
                : $"已为{name}选好 {placement.SelectedCells.Length} 枚棋子的落点，撤销后重新选盟友";
        }

        if (board.Story is { } story && board.Groups.Find(g =>
                (g.Id == story.OpeningAllyGroupId || story.ExtraAllyGroupIds.Contains(g.Id))
                && !before.Groups.Any(old => old.Id == g.Id)
                && StoryVisibility.CanSeeGroup(board, g.Id, null)) is { } deployed)
            return $"部署{GroupDisplay.Group(board, deployed)} {deployed.FigureIds.Length} 枚，撤销后重新选盟友";
        return "已处理开场盟友选择，撤销后重新选盟友";
    }

    internal static bool Offer(RuleBatchContext rules, Campaign? campaign)
    {
        var rule = Scenario(rules).Script?.OpeningAlly?.ForBook(rules.Board.Story!.StorybookId);
        if (campaign is null || rule?.Disabled == true)
            return false;
        var origins = OpeningDeployment.For(rules, true, OpeningHeroPlacement.Origins).Origins;
        if (origins.Length == 0 && rule?.RequiredUnitDefIds is null)
            return false;

        var owned = from card in campaign.OwnedCards
                    where card.Seat == Seat
                    join definition in rules.Room.Package.Cards on card.CardDefId equals definition.Id
                    where definition.Preparation?.AllyUnitDefId is not null
                    select definition.Preparation;
        var eligible = owned.GroupBy(item => item.AllyUnitDefId!).SelectMany(awards =>
            new[] { awards.Key }.Concat(awards.Skip(1).Any()
                ? awards.Select(item => item.AllyEliteUnitDefId).OfType<string>() : []))
            .ToHashSet();
        if (rule?.RequiredUnitDefIds is { } required)
        {
            eligible.IntersectWith(required);
            // 只有尚未获得任何指定盟友时才可借用。出场限制和禁用名单不能触发借用。
            if (eligible.Count == 0 && rule.LoanIfUnowned)
                eligible.UnionWith(required);
            if (rule.UnusedOnly)
                eligible.RemoveWhere(id => campaign.Tasks.Any(task =>
                    task.Status == "settled" && task.OpeningAllyUnitDefId == id));
        }
        var excluded = Scenario(rules).Script?.RosterExclusions?.GetValueOrDefault(Seat) ?? [];
        var options = rules.Room.Package.Units.Where(unit => eligible.Contains(unit.Id) && !excluded.Contains(unit.Id)
                && CanDeploy(rules, unit, origins))
            .Select(unit => new ChoiceOptionView($"unit:{unit.Id}", ContentName.Display(unit.Name, unit.NameZh))).ToArray();
        if (rule?.RequiredUnitDefIds is not null && options.Length == 0)
            throw new OperationError("本任务必须部署盟友，但没有符合条件且能落位的小组");
        if (options.Length == 0)
            return false;
        var prompt = rule?.SplitCost == true
            ? "带哪名盟友？对方先加一半费用的威胁，之后每轮再加2"
            : "带哪名盟友？费用会加到对方威胁上";
        rules.Ask(Seat, ChooseAlly, prompt,
            rule?.RequiredUnitDefIds is null ? [.. options, new(Skip, "跳过")] : options, ChooseAlly);
        return true;
    }

    internal static bool OfferExtra(RuleBatchContext rules, Campaign? campaign, HashSet<string> offered)
    {
        if (campaign?.Preparation is null || Scenario(rules).Script is not { } script)
            return false;
        var rule = script.OpeningAlly?.ForBook(rules.Board.Story!.StorybookId);
        if (rule?.Disabled == true)
            return false;
        foreach (var reward in campaign.OwnedCards.Where(card => card.Seat == Seat && !offered.Contains(card.Id)))
        {
            var definition = rules.Room.Package.Cards.FirstOrDefault(card => card.Id == reward.CardDefId);
            if (definition?.Preparation?.ExtraAllyUnitDefIds is not { } ids)
                continue;
            offered.Add(reward.Id);
            var origins = OpeningDeployment.For(rules, true, OpeningHeroPlacement.Origins).Origins;
            var excluded = script.RosterExclusions?.GetValueOrDefault(Seat) ?? [];
            var options = rules.Room.Package.Units.Where(unit => ids.Contains(unit.Id) && !excluded.Contains(unit.Id)
                    && (!unit.Unique || !rules.Board.Groups.Any(group => group.UnitDefId == unit.Id))
                    && origins.Length > 0 && CanDeploy(rules, unit, origins))
                .Select(unit => new ChoiceOptionView($"unit:{unit.Id}", ContentName.Display(unit.Name, unit.NameZh))).ToArray();
            if (options.Length == 0)
                continue;
            var label = ContentName.Display(definition.Name, definition.NameZh);
            rules.Ask(Seat, ChooseAlly, $"消耗「{label}」免费加派盟友",
                [.. options, new(Skip, "保留奖励")], ChooseAlly, JsonSerializer.SerializeToElement(reward.Id));
            return true;
        }
        return false;
    }

    private static bool CanDeploy(RuleBatchContext rules, UnitDef unit, Cell[] origins)
    {
        var figure = new FigureView("", "", Seat, unit.Id, "", null, null,
            unit.Size.W, unit.Size.H, 0, 0, [], [], false);
        return StoryPlacement.NearestDeploymentCells(rules.Room, rules.Board, figure, origins, [], unit.Figures - 1).Length > 0;
    }

    internal static void RestorePlacement(RoomState room, BoardState board, RuleBatch? batch)
    {
        if (batch?.Choice is not { HandlerId: PlaceAlly, Data: { } data })
            return;
        var rules = new RuleBatchContext(room, board, Seat, null, new RuleHooks(), batch);
        ChooseCells(rules, data.Deserialize<Placement>(Database.Json)!, batch);
    }

    private static void ChooseCells(RuleBatchContext rules, Placement placement, RuleBatch? restoring = null)
    {
        var board = rules.Board;
        var figures = Figures(board, placement.GroupId);
        var deployment = OpeningDeployment.For(rules, true, OpeningHeroPlacement.Origins);
        var selected = placement.Cells;
        var turned = placement.Turned ?? [];
        var cells = deployment.Next(rules, figures, ref selected, ref turned, restoring: restoring is not null);
        if (cells.Length > 0)
        {
            var figure = figures[selected.Length];
            var options = cells.Select(fit => fit.Option(figure.W)).ToArray();
            var data = JsonSerializer.SerializeToElement(placement with { Cells = selected, Turned = turned }, Database.Json);
            var view = new PlacementChoiceView(figure.Id, GroupDisplay.InSentence(rules.Room, board, figure, Seat),
                selected.Length + 1, figures.Length, selected);
            if (restoring is not null)
                restoring.Choice = restoring.Choice! with { Options = options, Data = data, Placement = view };
            else
                rules.Ask(Seat, StoryEngine.PlacementChoiceKind, "盟友部署在哪格？", options, PlaceAlly, data, view);
            return;
        }

        // 先选齐落点，再结算费用。整组落位和入账在同一次续跑提交。
        var group = board.Groups.Single(item => item.Id == placement.GroupId);
        var unit = rules.Room.Package.Units.Single(item => item.Id == group.UnitDefId);
        if (placement.RewardId is null)
            DeploymentCost.Enqueue(rules, group, figures[0].Id, "deploy", unit.Cost);
        rules.EnqueueContinuation(FinishAlly,
            JsonSerializer.SerializeToElement(placement with { Cells = selected, Turned = turned }, Database.Json));
    }

    private static void FinishPlacement(RuleBatchContext rules, Placement placement)
    {
        var board = rules.Board;
        var group = board.Groups.Single(item => item.Id == placement.GroupId);
        var unit = rules.Room.Package.Units.Single(item => item.Id == group.UnitDefId);
        var figures = Figures(board, group.Id);
        var cost = placement.RewardId is null
            ? DeploymentCost.Resolve(board, rules, group, figures[0].Id, "deploy", unit.Cost) : null;
        var deployment = OpeningDeployment.For(rules, true, OpeningHeroPlacement.Origins);
        var selected = placement.Cells;
        var turned = placement.Turned ?? [];
        deployment.Next(rules, figures, ref selected, ref turned, laterHeroes: 0);
        for (var i = 0; i < figures.Length; i++)
        {
            var cell = placement.Cells[i];
            board.Figures[board.Figures.FindIndex(figure => figure.Id == figures[i].Id)] = figures[i] with { X = cell.X, Y = cell.Y };
            BoardActions.DeploymentPush(rules, figures[i]);
            rules.Note(new("deploy", figures[i].Id));
        }
        // 额外盟友不改变常规盟友的分期威胁和部署窗口。选格完成后才消耗奖励。
        if (cost is null)
        {
            var reward = rules.Story!.ActiveCampaign().OwnedCards.Single(card => card.Id == placement.RewardId);
            CampaignCards.RemoveReward(rules, reward.Id);
            board.AgendaEffects.Add(new(reward, "consumeReward"));
            board.Story!.ExtraAllyGroupIds.Add(group.Id);
            rules.Log("deploy", $"消耗奖励，免费部署额外盟友 {group.Label} ×{figures.Length}。", changes: rules.TakePlacements());
            GroupAttachments.Deployed(rules, group);
            return;
        }
        var index = board.Trackers.FindIndex(tracker => tracker.Id == ModePreset.Threat);
        var tracker = board.Trackers[index];
        var story = board.Story!;
        story.OpeningAllyGroupId = group.Id;
        story.OpeningAllyUnitDefId = unit.Id;
        story.AllyThreatPayments = Scenario(rules).Script?.OpeningAlly?.ForBook(story.StorybookId)?.SplitCost == true
            ? cost.Total / 2 : 0;
        var immediate = cost.Total - story.AllyThreatPayments;
        if (story.AllyThreatPayments > 0)
            rules.Log("deploy", $"盟友部署后剩余 {story.AllyThreatPayments} 次状态阶段追加威胁。");
        if (ResourceIncrease.CanRespond(rules, tracker, immediate, "openingAlly"))
        {
            ResourceIncrease.Begin(rules, tracker, immediate, "openingAlly");
            rules.Log("deploy", $"部署盟友 {group.Label} ×{figures.Length}。", changes: rules.TakePlacements());
        }
        else
        {
            var updated = ModePreset.SetTracker(rules.Room, board, index, tracker.Value + immediate, rules, "部署盟友");
            rules.Log("deploy", $"部署盟友 {group.Label} ×{figures.Length}，威胁 {tracker.Value} → {updated.Value}。", changes: rules.TakePlacements());
        }
        story.OpeningAllyDeploymentPending = true;
        GroupAttachments.Deployed(rules, group, cost.Cards);
    }

    private static FigureView[] Figures(BoardState board, string groupId) =>
        board.Figures.Where(figure => figure.GroupId == groupId).ToArray();

    private static ScenarioDef Scenario(RuleBatchContext rules) =>
        rules.Room.Package.Scenarios.Single(item => item.Id == rules.Room.ScenarioId);

}
