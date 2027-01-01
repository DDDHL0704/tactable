using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static class ActionProjection
{
    public static ActionContext Create(RoomState room, string? seat, StatusDeploymentView? deployment = null,
        StoryView? storyView = null)
    {
        var board = room.Board;
        var activation = board.Activation;
        var ended = board.SkirmishResult is not null || board.Story?.ResultId is not null
            || room.CampaignTaskStatus == RoomState.SettledTask;
        var phase = ended ? "ended" : board.Phase;
        var choice = room.PendingBatch?.Choice;
        var deploymentWindowSeat = !ended && board.Story?.DeploymentWindowOpen == true ? "p1" : null;
        var activeSeat = choice?.Seat ?? (ended ? null
            : deploymentWindowSeat ?? (phase == BoardState.StatusPhase ? room.Mode == "campaign" ? "p1" : board.Initiative
            : activation?.Seat ?? BoardActions.ActivationTurn(board)));
        var reason = activeSeat is not null && seat != activeSeat
            ? $"当前轮到{room.Seats[activeSeat].Label}" : null;
        ActionOptionView[] available = [];
        var actions = new BoardActions(room, board, activation?.Seat ?? seat ?? "", default)
            { ExplainActions = seat is not null && seat == activation?.Seat };
        if (choice is null && !ended)
        {
            if (board.SkirmishReadySeats is { } ready)
            {
                if (seat is not null)
                    available = ready.Length == 2
                        ? [Option(SkirmishOpening.Prepare, "重新部署", null)]
                        : ready.Contains(seat)
                        ? [Option(SkirmishOpening.Unready, "取消准备", null)]
                        : [Option(SkirmishOpening.Prepare, "确认本方阵容", SkirmishRoster.PrepareReason(room, seat))];
            }
            else if (deploymentWindowSeat is not null)
            {
                if (seat == deploymentWindowSeat)
                {
                    var window = board.Story?.DeploymentWindow;
                    deployment ??= StatusDeployment.View(room);
                    var groups = deployment.DeployableGroupIds;
                    var deployReason = groups.Length == 0 ? "没有可部署的组" : null;
                    var costs = window?.WindowCosts;
                    var deploy = Option("status.deploy", costs?.Deploy is { } price
                        ? $"部署（基础费用 {price}）" : "花威胁部署", deployReason, groups)
                        with { BaseCost = costs?.Deploy };
                    var done = Option("status.deployDone", window is { DeployedGroups: 0, WindowCosts.UnusedThreat: { } gain }
                        ? $"放弃部署得{gain}威胁" : "完成剧本部署", null);
                    var reinforcements = deployment.ReinforceableGroupIds;
                    available = board.Story?.DeploymentWindow?.AllowReinforcement == true
                        ? [deploy, Option("status.reinforce", costs?.Reinforce is { } fee
                            ? $"增援（基础费用 {fee}）" : "花威胁增援",
                            reinforcements.Length == 0 ? "没有可增援的组" : null, reinforcements)
                            with { BaseCost = costs?.Reinforce }, done]
                        : [deploy, done];
                }
            }
            else if (phase == BoardState.StatusPhase)
                available = [new("statusDone", "statusDone", room.Mode == "campaign" ? "完成部署和增援" : "进入下一回合",
                    reason is null, reason)];
            else if (activation is not null)
                available = ActivationOptions(room, seat, reason, actions);
            else
            {
                var groups = BoardActions.AvailableActivationGroups(board)
                    .Where(group => group.Owner == activeSeat && StoryVisibility.CanSeeGroup(board, group.Id, seat))
                    .Select(group => group.Id).ToArray();
                var startReason = reason ?? (groups.Length == 0 ? "本轮没有可激活的部署组" : null);
                var labels = board.Groups.Where(group => groups.Contains(group.Id))
                    .ToDictionary(group => group.Id, group => GroupDisplay.Group(board, group));
                available = [new("activationStart", "activation.start", "开始激活", startReason is null, startReason, groups)
                    { TargetLabels = labels }];
                if (seat is not null && seat == activeSeat && BoardActions.CanPassActivation(room, board, seat))
                    available = [.. available, Option("activation.pass", "让过", null)];
                if (seat == board.Initiative && SkirmishSetup.CanComplete(room, board))
                    available = [Option(RuleTiming.SkirmishSetupComplete, "完成开场布置", null), .. available];
                // 升级前已公开组军的旧房间没有准备字段，保留原有标准部署入口。
                if (seat is not null && SkirmishOpening.CanBegin(room, board))
                    available = [Option(SkirmishOpening.Prepare, "按标准规则开场", null), .. available];
            }
        }

        var choiceRollId = choice?.RollId ?? board.Attack?.Id;
        var choiceRoll = choiceRollId is null ? null : board.Rolls.Find(item => item.Id == choiceRollId);
        // 花威胁时还没有骰卡，按稍后写入的检定方和棋子判断可见范围。
        bool SeesChoiceRoll(string? viewer) => choiceRoll is not null
            ? StoryVisibility.CanSeeRoll(board, choiceRoll, viewer)
            : choice is { Kind: "interact.checkThreat", RollId: not null, ResumeSeat: { } actorSeat, FigureId: { } tester }
                && StoryVisibility.Allows(actorSeat, viewer) && StoryVisibility.CanSeeFigure(board, tester, viewer);
        var seesRoll = choiceRollId is not null && SeesChoiceRoll(seat);
        // 宣告攻击时效果先带上攻击编号，此时还没掷骰，不能据此隐藏公开选项。
        var privateRoll = !seesRoll && (choiceRoll is not null || choice?.Kind == "interact.checkThreat");
        choice = choice?.ForViewer(room, seat, privateRoll);
        var choiceView = choice?.View(seat, room);
        // 只有余单失效、轮到原席改选时才把它投影出来。响应和等待窗口都不能带出余单。
        if (choiceView?.Kind == BoardActions.SurgeChoice && board.Attack?.NextSurgeIds is { Length: > 0 } rest)
            choiceView = choiceView with { NextSurgeIds = rest };
        if (choiceView is not null && board.Attack is { } attack &&
            choice!.Kind is "attack.confirm" or "attack.weapon" or "attack.target" or "attack.cell"
                or "attack.dice" or "attack.powerMarker" or "attack.redirect")
        {
            var target = attack.Position?.Target ?? (attack.Candidates is [var only] ? only.Target : null);
            if (attack.WeaponChoices is [{ Candidates: [var first] }, ..] weapons
                && weapons.All(w => w.Candidates is [var candidate] && candidate.Target == first.Target))
                target = first.Target;
            if (StoryVisibility.CanSeeFigure(board, attack.AttackerId, seat)
                && (target?.Kind != "figure" || StoryVisibility.CanSeeFigure(board, target.Id, seat))
                && (target?.Kind != "token" || board.Story is null || StoryVisibility.CanSeeToken(board.Story, target.Id, seat)))
                choiceView = choiceView with
                {
                    Attack = new(attack.AttackerId, target, attack.Weapon?.CardId, attack.Position?.Cell)
                };
        }
        if (choiceView is not null && seesRoll)
            choiceView = choiceView with { RollId = choiceRollId };
        // 只按已经公开的攻击、掷骰或棋子说明等待原因。不能按手牌或候选项决定是否显示。
        if (choiceView is not null && seat is not null && choice!.Seat != seat && !choice.HideOptionCount)
        {
            choiceView = choiceView with
            {
                WaitText = choice.Kind switch
                {
                    OpeningHeroPlacement.ChooseHero => "摆放英雄",
                    StoryEngine.PlacementChoiceKind when choice.HandlerId == OpeningHeroPlacement.PlaceHero => "摆放英雄",
                    StoryEngine.ChoiceKind => "决定剧情",
                    Campaigns.CampaignRewards.RewardChoice => "选奖励",
                    "interact.checkThreat" when choiceView.RollId is not null && SeesChoiceRoll(choice.Seat) => "决定是否花费威胁",
                    "interact.checkStrainReroll" when choiceView.RollId is not null && SeesChoiceRoll(choice.Seat) => "决定要不要重掷",
                    "attack.target" when choiceView.Attack is not null => "选攻击目标",
                    "attack.cell" when choiceView.Attack is not null => "选目标占格",
                    "attack.confirm" when choiceView.Attack is not null => "确认攻击",
                    "attack.reroll" when choiceView.RollId is not null => "重掷骰子",
                    "surge" when choiceView.RollId is not null => "用电",
                    "door.push" or "figure.massivePush" when choice.FigureId is { } id
                        && StoryVisibility.CanSeeFigure(board, id, seat) => "选推到哪格",
                    _ => null
                }
            };
        }
        var goals = !ended && seat is not null && board.Story is not null
            ? (activation is null || activation.Seat == seat ? actions : new BoardActions(room, board, seat, default))
                .ProjectObjectives(available, storyView) : default;
        var baseActions = activation?.FigureId is null ? 0 : board.ActionState.BaseActions;
        return new(phase, activeSeat, activation?.Id, activation?.GroupId, activation?.FigureId,
            activation?.FigureId is null ? 0 : baseActions + board.ActionState.GrantedActions - activation.ActionsLeft, activation?.ActionsLeft ?? 0,
            activation is null ? 0 : board.ActionState.MovementPoints,
            activation is null ? 0 : board.ActionState.StrainMoveUses,
            available, seat == activeSeat ? null : activeSeat, choiceView)
        {
            PendingMovement = !ended && room.PendingBatch is { Choice: not null } batch
                ? FigureConditionHooks.PendingRoute(room, batch, seat) : null,
            ObjectiveInteractions = goals.Hints,
            TargetDistances = goals.Distances,
            Suspended = ended ? null : RuleBatchContext.SuspendedTurns(board, room.PendingBatch, seat),
            InsertedActor = !ended && RuleBatchContext.CurrentInsert(room.PendingBatch) is { } actor
                && actor.Visible(board, seat) ? actor : null,
            BaseActions = baseActions,
            // 换点入口已经检查席位、行动限制和移动点来源。当前没有移动点也能补点。
            StrainMoveRemaining = available.Any(option => option.Type == "action.strainMove" && option.Enabled)
                && ActionEngine.CurrentFigure(board) is { } hero && ActionEngine.Endurance(room, board, hero) is { } endurance
                ? Math.Min(2 - board.ActionState.StrainMoveUses, endurance - hero.Strain) : 0,
            DeploymentWindowSeat = deploymentWindowSeat
        };
    }

    private static ActionOptionView[] ActivationOptions(RoomState room, string? seat, string? turnReason, BoardActions actions)
    {
        var board = room.Board;
        var active = board.Activation!;
        var figure = ActionEngine.CurrentFigure(board);
        var nextFigures = BoardActions.RemainingActivationFigures(board, active)
            .Where(candidate => StoryVisibility.CanSeeFigure(board, candidate.Id, seat)).Select(candidate => candidate.Id).ToArray();
        var first = active.FigureId is null && active.DoneFigureIds.Length == 0;
        var select = Option("activation.figure", first ? "本组谁先行动？" : "本组接着谁行动？", turnReason, nextFigures);
        if (active.FigureId is null)
            return [select];

        if (room.ReselectStep(seat) is not null)
            select = select with { Label = "换人", Reselect = true };
        var actorReason = turnReason ?? (figure is null ? "当前没有可行动的棋子" : null);
        string? ActionReason(string kind) => actorReason ?? ActionEngine.ActionReason(room, board, active, figure!, kind);
        var leaveReason = actorReason ?? ActionEngine.MoveBlocked(room, board, figure!);
        var attackBlocked = actorReason is null ? FigureConditionHooks.AttackBlocked(room.Package, board, figure!) : null;
        var points = board.ActionState.MovementPoints;
        var movement = leaveReason is null && (points > 0 || TokenEntryCosts.CanMoveFree(board))
            ? ActionEngine.Movement(room, board, figure!, seat) : null;
        var rotations = movement?.RotationOptions(MovementFootprint.Of(figure!), points) ?? [];
        var reach = movement?.Reach(points) ?? [];
        var cells = reach.Where(cell => cell.CanEnd && cell.Previous is not null).ToArray();
        var attackReason = ActionReason("attack") ?? attackBlocked;
        var (attacks, weapons) = attackReason is null ? actions.AttackOptions(figure!) : ([], null);
        var interactBlocked = actorReason is null ? EffectRuntime.InteractionBlocked(room, board, figure!) : null;
        var interactReason = ActionReason("interact") ?? interactBlocked;
        InteractionRegionView[]? targetRegions = null;
        Dictionary<string, string>? targetLabels = null;
        var interactions = actorReason is null && interactBlocked is null
            && (interactReason is null || MissionInteractions.HasMovementCosts(room, board) || actions.HasFreeInteraction(figure!))
            ? actions.InteractionTargetIds(figure!, out targetRegions, out targetLabels) : [];
        var visible = figure is not null && StoryVisibility.CanSeeFigure(board, figure.Id, seat);
        var rest = visible && FigureDamage.IsHero(room, board, figure!)
            ? new[] { Option("rest", "休息", ActionReason("rest") ??
                (ActionEngine.Endurance(room, board, figure!) is null ? "只有战役英雄可以休息" : null)) } : [];
        var discardable = visible ? FigureConditionHooks.Discardable(board, room.Package, figure!) : [];

        return
        [
            Option("move", "移动行动", ActionReason("move") ?? leaveReason),
            Option("figure.move", "花移动点", leaveReason ?? (cells.Length != 0 || rotations.Length != 0
                ? null : points == 0 ? "没有可用移动点" : "没有可达格"), cells: cells.Select(c => new[] { c.Cell.X, c.Cell.Y }).ToArray())
                with
                {
                    // 只可路过的格子也可能是前一步，不能只发落点之间的连线。
                    MoveLinks = cells.Length == 0 ? null :
                        [.. from c in reach where c.Previous is not null
                            select new[] { c.Cell.X, c.Cell.Y, c.Previous!.Value.X, c.Previous!.Value.Y }],
                    MoveCosts = cells.Length == 0 ? null : cells.Select(c =>
                        new MovementCost(c.Cost, c.DifficultExtra, c.EnemyExtra)).ToArray(),
                    RotationDetails = rotations.Length == 0 ? null : rotations.Select(r =>
                        movement!.Entry(MovementFootprint.Of(figure!), new(new(r.Cell[0], r.Cell[1]), figure!.H, figure.W))).ToArray(),
                    RotationOptions = rotations.Length == 0 ? null : rotations.Select(r => r.Cell).ToArray(),
                    RotationCosts = rotations.Length == 0 ? null : rotations.Select(r => r.Cost).ToArray()
                },
            Option("action.strainMove", "支付疲劳换移动点",
                actorReason ?? ActionEngine.StrainMoveReason(room, board, figure!)),
            Option("attack", figure is null ? "攻击" : actions.AttackLabel(figure),
                attackReason ?? (attacks.Length == 0 ? actions.AttackHint : null), attacks) with { Weapons = weapons },
            Option("interact", "互动", interactions.Length == 0 ? interactReason ?? actions.InteractionHint : null, interactions)
                with { TargetRegions = targetRegions, TargetLabels = targetLabels,
                    RegionShortfalls = actions.RegionShortfalls.Count == 0 ? null : [.. actions.RegionShortfalls.Distinct()],
                    ReasonKind = interactions.Length != 0 ? null : interactReason is null ? actions.InteractionHintKind : "blocked" },
            .. rest,
            .. discardable.Length > 0
                ? new[] { Option("figure.conditionDiscard", "解除状态", ActionReason("special"), discardable) } : [],
            Option("endActivation", "结束激活", turnReason),
            .. nextFigures.Length > 0 ? new[] { select } : [],
            .. ActivationReselection.OtherGroups(room, seat) is { } other ? new[] { other } : []
        ];
    }

    private static ActionOptionView Option(string type, string label, string? reason,
        string[]? targets = null, int[][]? cells = null) =>
        new(type, type, label, reason is null, reason, targets, cells);
}
