using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal static class SkirmishOpening
{
    internal const string Prepare = "skirmish.prepare";
    private const string Initiative = "skirmish.initiative";
    private const string AskZone = "skirmish.askZone";
    private const string Zone = "skirmish.zone";
    private const string Deploy = "skirmish.deploy";
    private const string Delayed = "skirmish.delayed";
    private const string DelayedZone = "skirmish.delayedZone";
    private const string Figure = "skirmish.figure";
    private const string Place = "skirmish.place";
    private const string Placed = "skirmish.placed";
    private sealed record Placement(string ZoneSeat, string FigureId, int Width, int Height);
    private static string Other(string seat) => seat == "p1" ? "p2" : "p1";

    internal const string Unready = "skirmish.unready";

    internal static RoomState ForViewer(RoomState room, string? seat)
    {
        var board = room.Board;
        if (board.SkirmishReadySeats is null)
            return room;

        // 先裁剪，再计算标签、动作和牌区数量。观众不属于任一方。
        return room with
        {
            Board = board with
            {
                Groups = board.Groups.Where(g => g.Owner == seat).ToList(),
                Figures = board.Figures.Where(f => f.Owner == seat).ToList(),
                Zones = board.Zones.Select(z => z.Owner == seat ? z : z with { Cards = [] }).ToList()
            },
            Log = room.Log.Where(entry => seat is not null && entry.Seat == seat
                && entry.Audience == StoryVisibility.Only(seat)).ToList(),
            UndoSnapshots = seat is not null && room.UndoSnapshots.LastOrDefault() is { } step && step.Seat == seat
                ? [step] : []
        };
    }

    internal static RoomState LeaveRoster(RoomState room, string seat)
    {
        // 对方还可以撤销自己的操作，但旧快照不能把已离座玩家的阵容带回来。
        BoardState Clear(BoardState board) => board with
        {
            SkirmishReadySeats = board.SkirmishReadySeats?.Where(s => s != seat).ToArray(),
            Groups = board.Groups.Where(g => g.Owner != seat).ToList(),
            Figures = board.Figures.Where(f => f.Owner != seat).ToList(),
            Zones = board.Zones.Select(z => z.Owner == seat ? z with { Cards = [] } : z).ToList()
        };

        return room with
        {
            Seq = room.Seq + 1,
            Board = Clear(room.Board),
            Log = room.Log.Where(entry => entry.Seat != seat).ToList(),
            UndoSnapshots = room.UndoSnapshots.Where(step => step.Seat != seat)
                .Select(step => step with { Board = Clear(step.Board) }).ToList()
        };
    }

    internal static void RequireRosterAction(BoardState board, string seat, string type, OperationInput input)
    {
        if (board.SkirmishReadySeats is not { } ready)
            return;
        if (ready.Length == 2)
        {
            if (type != Prepare)
                throw new OperationError("双方已公开阵容，只能重新部署");
            return;
        }
        if (ready.Contains(seat))
        {
            if (type != Unready)
                throw new OperationError("已确认阵容，请先取消准备");
            return;
        }

        bool OwnZone(string key) => board.Zones.Any(z => z.Owner == seat && z.Id == input.Text(key));
        bool OwnCard() => board.Zones.Any(z => z.Owner == seat && z.Cards.Any(c => c.Id == input.Text("cardId")));
        var allowed = type switch
        {
            Prepare or "plan.apply" => true,
            "group.create" => input.Text("owner") == seat,
            "group.remove" => board.Groups.Any(g => g.Owner == seat && g.Id == input.Text("groupId")),
            "card.add" or "card.shuffle" => OwnZone("zoneId"),
            "card.removeInstance" => OwnCard(),
            "card.move" => OwnCard() && OwnZone("toZoneId"),
            "card.draw" => OwnZone("fromZoneId") && OwnZone("toZoneId"),
            _ => false
        };
        if (!allowed)
            throw new OperationError("标准开场前只能编辑本方阵容和牌区");
    }

    internal static bool CanBegin(RoomState room, BoardState board) =>
        !room.FreeSetup && SkirmishSetup.CanComplete(room, board) && board.Figures.TrueForAll(f => f.X is null && !f.Defeated)
        && board.Groups.Any(g => g.Owner == "p1") && board.Groups.Any(g => g.Owner == "p2")
        && room.Seats.Values.All(seat => seat.PlayerId is not null)
        && (Scenario(room).SkirmishMissionDecks is not null || Scenario(room).HasSkirmishZones());

    private static ScenarioDef Scenario(RoomState room) =>
        room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId);

    internal static void Register(RuleHooks hooks)
    {
        hooks.RegisterChoice(Initiative, (rules, option, _) => ChooseZone(rules, option));
        hooks.RegisterContinuation(AskZone, (rules, trigger) => AskForZone(rules, trigger.Data!.Value.GetString()!));
        hooks.RegisterContinuation(Deploy, (rules, trigger) => BeginPlacement(rules, trigger.Data!.Value.GetString()!));
        hooks.RegisterChoice(Zone, (rules, option, data) =>
        {
            var first = rules.Board.Initiative;
            var seat = data?.GetString() ?? first;
            var zone = Scenario(rules.Room).Zones.Single(z => z.Seat == option);
            // 部署区按首轮选择固定，轮末交接先手不能把区域也换回去。
            rules.Board.SkirmishZonesSwapped = seat != option;
            if (rules.Board.SkirmishZonesSwapped)
                SkirmishTokens.SwapOwners(rules.Board, Scenario(rules.Room));
            rules.Log(Zone, $"{rules.Room.Seats[seat].Label} 选择部署区 {zone.Name}");
            // 任务可以在摆第一枚棋子之前插入选择，全部结算完再部署。
            rules.Enqueue(RuleTiming.SkirmishBeforeDeployment, RuleTiming.SkirmishBeforeDeployment);
            rules.EnqueueContinuation(Deploy, JsonSerializer.SerializeToElement(seat == first ? option : Other(option)));
        });
        hooks.RegisterContinuation(Placed, (rules, trigger) =>
        {
            if (trigger.Data?.GetString() is { } zone)
                DeploySecond(rules, zone);
            else
                SkirmishSetup.Complete(rules);
        });
        hooks.RegisterContinuation(Delayed, (rules, trigger) =>
        {
            var group = rules.Board.Groups.Single(g => g.Id == trigger.Data!.Value.GetString());
            var zones = Scenario(rules.Room).Zones;
            rules.Ask(group.Owner, "effect", $"{GroupDisplay.Group(rules.Board, group)}用哪个部署区？",
                zones.Select(z => new ChoiceOptionView(z.Seat, z.Name)).ToArray(), DelayedZone, trigger.Data);
        });
        hooks.RegisterChoice(DelayedZone, (rules, option, data) =>
        {
            var group = rules.Board.Groups.Single(g => g.Id == data!.Value.GetString());
            ChooseFigure(rules, group.Owner, option, group);
        });
        hooks.RegisterChoice(Figure, (rules, option, data) =>
        {
            var zone = data!.Value.GetString()!;
            var id = option.Split('@')[0];
            var figure = rules.Board.Figures.Single(f => f.Id == id);
            var candidates = SkirmishPlacement.Options(rules, Remaining(rules.Board, figure.Owner, Scope(rules, figure)), Cells(rules.Room, zone));
            ChooseCell(rules, zone, candidates.Single(candidate => candidate.Id == option));
        });
        hooks.RegisterChoice(Place, (rules, option, data) =>
        {
            var next = data!.Value.Deserialize<Placement>(Database.Json)!;
            var position = option.Split(',');
            var x = int.Parse(position[0], System.Globalization.CultureInfo.InvariantCulture);
            var y = int.Parse(position[1], System.Globalization.CultureInfo.InvariantCulture);
            PlaceFigure(rules, next, x, y);
        });
    }

    internal static string Begin(RuleBatchContext rules)
    {
        var room = rules.Room;
        if (room.Seats.Values.Any(s => s.PlayerId is null))
            throw new OperationError("标准开场需要双方入座");
        // 第一方只能检查自己的牌。另一方完成确认前，不读取或报告其组军错误。
        if (rules.Board.SkirmishReadySeats is { Length: 0 })
        {
            SkirmishRoster.Validate(rules, rules.Seat);
            rules.Board.SkirmishReadySeats = [rules.Seat];
            return "已确认本方阵容";
        }
        BeginDeployment(rules);
        rules.Board.SkirmishReadySeats = null;
        return "双方已确认阵容，开始部署";
    }

    private static void BeginDeployment(RuleBatchContext rules)
    {
        var room = rules.Room;
        if (!CanBegin(room, rules.Board))
            throw new OperationError("标准开场需要两个部署区，双方入座并建组，所有棋子留在备战区");
        var red = SkirmishRoster.Validate(rules, "p1");
        var blue = SkirmishRoster.Validate(rules, "p2");
        rules.Log(Prepare, $"双方部署费用 {red} 比 {blue}");
        if (red != blue)
        {
            rules.Ask(red < blue ? "p1" : "p2", "effect", "由部署费用较低的一方选择首轮先手",
                [new("p1", room.Seats["p1"].Label), new("p2", room.Seats["p2"].Label)], Initiative);
            return;
        }

        // 规则参考手册第 14、18 页。同费逐次比较先手骰的精度，平手重掷。
        var id = room.Package.Settings?.SkirmishInitiativeDie
            ?? (room.Package.Dice.Any(d => d.Id == "blue") ? "blue" : "aim");
        var die = room.Package.Dice.SingleOrDefault(d => d.Id == id);
        if (die is not { Pool: "attack" } || die.Faces.Select(f => f.Accuracy).Distinct().Count() < 2)
            throw new OperationError("同费开场须配置距离有变化的先手骰");
        int Roll() => die.Faces[room.Next(rules.Board, "initiative:" + id, die.Faces.Length)].Accuracy;
        do
        {
            red = Roll();
            blue = Roll();
            rules.Log(Initiative, $"先手骰距离 {red} 比 {blue}" + (red == blue ? "，平手重掷" : ""));
        } while (red == blue);
        ChooseZone(rules, red > blue ? "p1" : "p2");
    }

    private static void ChooseZone(RuleBatchContext rules, string seat)
    {
        rules.Board.Initiative = seat;
        rules.Board.NextActivationSeat = null;
        rules.Log(Initiative, $"{rules.Room.Seats[seat].Label} 获得首轮先手");
        DrawMission(rules, seat);
        // 任务已经抽取。只有一方持有选区升级时，选区者和先部署者才会分开。
        var red = SkirmishRoster.HasUpgrade(rules, "p1", u => u.ChooseZoneDeployLast);
        var blue = SkirmishRoster.HasUpgrade(rules, "p2", u => u.ChooseZoneDeployLast);
        var chooser = seat;
        if (red != blue)
        {
            chooser = red ? "p1" : "p2";
            rules.Board.Initiative = Other(chooser);
            rules.Log(Initiative, $"升级生效，{rules.Room.Seats[chooser].Label} 选区，{rules.Room.Seats[Other(chooser)].Label} 先部署并持有首轮先手");
        }
        rules.Enqueue(RuleTiming.SkirmishBeforeZones, RuleTiming.SkirmishBeforeZones);
        rules.EnqueueContinuation(AskZone, JsonSerializer.SerializeToElement(chooser));
    }

    private static void AskForZone(RuleBatchContext rules, string chooser) =>
        rules.Ask(chooser, "effect", chooser == rules.Board.Initiative ? "先手选择部署区" : "选哪块部署区？对方先部署",
            Scenario(rules.Room).Zones.Select(zone => new ChoiceOptionView(zone.Seat, zone.Name)).ToArray(),
            Zone, JsonSerializer.SerializeToElement(chooser));

    private static void DrawMission(RuleBatchContext rules, string seat)
    {
        // 规则参考手册第 18 页。只抽先手的牌堆，选区和后续待选不再抽取。
        var scenario = Scenario(rules.Room);
        if (scenario.SkirmishMissionDecks is not { } decks)
            return;
        var pool = decks[seat];
        var id = pool[rules.Room.Next(rules.Board, "mission", pool.Length)];
        var package = rules.Room.Package;
        var selected = package.Scenarios.Single(s => s.Id == id);
        var board = rules.Board;
        var previous = SkirmishTrackers.For(scenario).Select(tracker => tracker.Id).ToHashSet();
        board.Trackers.RemoveAll(tracker => previous.Contains(tracker.Id));
        board.Trackers.AddRange(SkirmishTrackers.For(selected));
        rules.SelectScenario(id);
        var map = package.Maps.Single(item => item.Id == selected.MapId);
        board.Map = map with { Edges = [.. map.Edges] };
        board.Tokens.Clear();
        board.Tokens.AddRange(RoomState.ScenarioTokens(package, selected, rules));
        board.TokenPools = SkirmishTokens.Pools(selected);
        board.Interaction.Carriers.Clear();
        board.Interaction.RetainedSuccesses.Clear();
        board.Interaction.UsedChecks.Clear();
        DoorObjects.Initialize(board, selected.Doors ?? []);
        rules.Log("skirmish.mission", $"{rules.Room.Seats[seat].Label} 抽到任务「{ContentName.Display(selected.Name, selected.NameZh)}」");
    }

    private static Cell[] Cells(RoomState room, string area)
    {
        // 任务延后部署的组放进命名区域，其余按座位取部署区。
        var scenario = Scenario(room);
        var cells = scenario.Zones.FirstOrDefault(z => z.Seat == area) is { } zone ? zone.DeployCells ?? zone.Cells
            : scenario.Regions!.Single(region => region.Id == area).Cells;
        return cells.Select(cell => new Cell(cell[0], cell[1])).Distinct().ToArray();
    }

    internal static void BeginPlacement(RuleBatchContext rules, string zone)
    {
        var first = rules.Board.Initiative;
        if (SkirmishAttachments.Assign(rules, first, firstZone: zone)
            && SkirmishAttachments.Assign(rules, Other(first), firstZone: zone))
        {
            if (SkirmishGroupDeployment.Alternating(rules))
                SkirmishGroupDeployment.NextGroup(rules, first);
            else
                ChooseFigure(rules, first, zone);
        }
    }

    internal static void AfterGroup(RuleBatchContext rules, GroupView ended)
    {
        var board = rules.Board;
        if (rules.Room.Mode != "skirmish" || board.Round <= 1 || ended.IsCompanion)
            return;
        var seat = Other(ended.Owner);
        foreach (var group in board.Groups.Where(g => g.Owner == seat && g.SetAside))
        {
            var kit = SkirmishAttachments.AttachedCard(rules.Room, board, seat, group.Id);
            if (kit?.Definition.SkirmishUpgrade?.Attachment?.DeployAfterSpentGroups is not { } threshold)
                continue;
            var spent = board.Groups.Count(g => g.Owner == seat && !g.SetAside && !g.IsCompanion
                && (GroupAttachments.LastDefeated(board, g.Id)
                    || g.Activated && !GroupAttachments.OffMap(board, g.Id)));
            if (spent >= threshold)
                rules.EnqueueContinuation(Delayed, JsonSerializer.SerializeToElement(group.Id));
        }
    }

    private static GroupView? Reserved(BoardState board, FigureView figure) =>
        board.Groups.Find(g => g.Id == figure.GroupId && g.SetAside);

    // 逐组摆放时记住正在摆哪一组。通常的开局整军一起摆，没有这个范围。
    private static GroupView? Scope(RuleBatchContext rules, FigureView figure) => Reserved(rules.Board, figure)
        ?? (SkirmishGroupDeployment.Alternating(rules) ? SkirmishGroupDeployment.LeadGroup(rules.Board, figure) : null);

    // 留组进场时只摆该组，不把其他候场棋子带进本次部署。
    private static IEnumerable<FigureView> Deploying(BoardState board, string seat, GroupView? group) =>
        board.Figures.Where(f => f.Owner == seat && (group is null ? Reserved(board, f) is null
            : f.GroupId == group.Id || !group.SetAside && SkirmishGroupDeployment.LeadGroup(board, f).Id == group.Id));

    private static FigureView[] Remaining(BoardState board, string seat, GroupView? reserved) =>
        Deploying(board, seat, reserved).Where(f => f.X is null).ToArray();

    internal static void DeploySecond(RuleBatchContext rules, string zone)
    {
        var first = rules.Board.Initiative;
        if (SkirmishAttachments.Assign(rules, first, zone))
            ChooseFigure(rules, Other(first), zone);
    }

    internal static void ChooseFigure(RuleBatchContext rules, string seat, string zone, GroupView? reserved = null)
    {
        var figures = Remaining(rules.Board, seat, reserved);
        if (figures.Length == 0)
        {
            if (reserved is { SetAside: false })
            {
                SkirmishGroupDeployment.AfterGroup(rules, reserved);
                return;
            }
            if (reserved is not null)
            {
                var group = reserved with { SetAside = false };
                rules.Board.Groups[rules.Board.Groups.IndexOf(reserved)] = group;
                SkirmishAttachments.AttachWaiting(rules, group);
                GroupAttachments.Deployed(rules, group);
                return;
            }
            // 一方整军摆完才算部署。该方各组的部署后效果结算完，再轮到对方或结束开场。
            foreach (var group in rules.Board.Groups.Where(g => g.Owner == seat && !g.SetAside).ToArray())
                GroupAttachments.Deployed(rules, group);
            rules.EnqueueContinuation(Placed, JsonSerializer.SerializeToElement(seat == rules.Board.Initiative ? Other(zone) : null));
            return;
        }
        var candidates = SkirmishPlacement.Options(rules, figures, Cells(rules.Room, zone));
        if (candidates.Length == 0)
            throw new OperationError("没有可达的部署格，请撤销并重新部署");
        if (candidates.Length == 1)
        {
            ChooseCell(rules, zone, candidates[0]);
            return;
        }
        rules.Ask(seat, "effect", "部署哪枚棋子？底座朝哪边？", candidates.Select(candidate =>
        {
            var figure = candidate.Figure;
            var label = GroupDisplay.InSentence(rules.Room, rules.Board, figure);
            return new ChoiceOptionView(candidate.Id, figure.W == figure.H ? label : $"{label}（{figure.W}×{figure.H}）");
        }).ToArray(), Figure, JsonSerializer.SerializeToElement(zone));
    }

    private static void ChooseCell(RuleBatchContext rules, string zone, SkirmishPlacement candidate)
    {
        var figure = candidate.Figure;
        var placement = new Placement(zone, figure.Id, figure.W, figure.H);
        if (candidate.Cells is [var only])
        {
            PlaceFigure(rules, placement, only.X, only.Y);
            return;
        }
        var seat = figure.Owner;
        var reserved = Scope(rules, figure);
        var total = Deploying(rules.Board, seat, reserved).Count();
        var index = total - Remaining(rules.Board, seat, reserved).Length + 1;
        var options = candidate.Cells.Select(cell => new ChoiceOptionView(
            FormattableString.Invariant($"{cell.X},{cell.Y}"), CellLabel.For(cell.X, cell.Y)) { Cell = cell }).ToArray();
        rules.Ask(seat, StoryEngine.PlacementChoiceKind, "部署在哪格？", options, Place,
            JsonSerializer.SerializeToElement(placement, Database.Json),
            new(figure.Id, GroupDisplay.InSentence(rules.Room, rules.Board, figure), index, total, []), deploymentCell: true);
    }

    private static void PlaceFigure(RuleBatchContext rules, Placement next, int x, int y)
    {
        var index = rules.Board.Figures.FindIndex(f => f.Id == next.FigureId);
        var figure = rules.Board.Figures[index];
        // 自动落位和手选格都恢复部署前的行动席，留组和交替部署按组主继续。
        var reserved = Scope(rules, figure);
        rules.ResumeAs(reserved?.Owner ?? rules.Board.Initiative);
        rules.Board.Figures[index] = figure with { X = x, Y = y, W = next.Width, H = next.Height };
        rules.Log(Place, $"{GroupDisplay.InSentence(rules.Room, rules.Board, figure)}部署到本方部署区");
        ChooseFigure(rules, figure.Owner, next.ZoneSeat, reserved);
    }
}
