using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;
using Tactable.Geometry;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions(RoomState room, BoardState board, string seat, OperationInput input,
    RuleBatchContext? rules = null, string? attackSourceEffectId = null)
{
    internal ActionContext? Action => rules is null ? null : ActionEngine.Context(rules);

    public string Apply(string type) => type switch
    {
        "group.create" => CreateGroup(),
        "group.remove" => RemoveGroup(),
        "group.setActivated" => SetActivated(),
        "group.setActivationTokens" => SetActivationTokens(),
        "activation.start" => StartActivation(),
        "activation.figure" => ChangeActivationFigure(),
        "activation.setActions" => SetActions(),
        "activation.end" => EndActivation(),
        "activation.pass" => PassActivation(),
        "activation.passTurn" => SetActivationTurn(),
        "action.move" => ActionEngine.GrantMovement(room, board, seat, rules),
        "action.strainMove" when rules is not null => ActionEngine.BuyMovement(rules, seat),
        "status.deploy" => DeployInStatus(reinforce: false),
        "status.deployDone" => seat == "p1" && rules?.Story is { } story
            ? story.CloseDeploymentWindow() : throw new OperationError("仅指挥官方可以关闭剧本部署窗口"),
        "status.reinforce" => DeployInStatus(reinforce: true),
        "activationTurn.set" => SetActivationTurn(),
        "figure.move" => MoveFigure(),
        "figure.adjust" => AdjustFigure(),
        "figure.strain" => ChangeStrain(),
        "figure.rest" => RestFigure(),
        "figure.conditionDiscard" => DiscardFigureCondition(),
        "figure.defeatConfirm" => ConfirmDefeat(),
        "figure.defeat" => DefeatFigure(true),
        "figure.restore" => DefeatFigure(false),
        "interact" => Interact(),
        "token.claimSupply" => LegacyClaimSupply(),
        "token.pickup" => PickUpToken(),
        "token.drop" => DropToken(),
        "token.move" when IsCarriedToken(input.Text("tokenId")) => throw new OperationError("请先放下携带的任务标记"),
        "token.place" => PlaceToken(),
        "token.move" => Token("移动"),
        "token.flip" => Token("翻面"),
        "token.remove" => Token("移除"),
        "door.toggle" => ToggleDoor(),
        "door.destroy" => DestroyDoor(),
        "object.adjust" => AdjustObject(),
        "card.add" => AddCards(),
        "card.removeInstance" => ChangeCard("移除"),
        "card.draw" => DrawCards(),
        "card.move" => MoveCard(),
        "card.playCommands" when rules is not null => CommandPlay.Start(rules, input),
        "card.shuffle" => Shuffle(),
        "card.exhaust" => ExhaustCard(),
        "card.setExhausted" => ChangeCard(input.Bool("exhausted") ? "横置" : "复位"),
        "tracker.create" => CreateTracker(),
        "tracker.set" => ChangeTracker("设置"),
        "tracker.adjust" => ChangeTracker("调整"),
        "tracker.remove" => ChangeTracker("移除"),
        "initiative.set" => SetInitiative(),
        "dice.roll" => CreateRoll(false),
        "attack.declare" => DeclareAttack(rules ?? throw new OperationError("自动攻击需要规则批次")),
        "attack.roll" => CreateRoll(true),
        "roll.reroll" => Reroll(),
        "roll.addDice" => AddDice(),
        "roll.removeDie" => RemoveDie(),
        "roll.modify" => ModifyRoll(),
        "attack.apply" => ApplyAttack(),
        _ => throw new OperationError("未知桌面操作")
    };

    private string CreateGroup()
    {
        var def = Find(room.Package.Units, input.Text("unitDefId"), unit => unit.Id, "单位");
        var owner = Seat(input.Text("owner"));
        var label = input.OptionalText("label") ?? ContentName.Display(def.Name, def.NameZh);
        RequireRosterUnit(def, owner!);
        AddRosterGroup(def, owner!, label);
        return $"建立部署组 {label}，共 {def.Figures} 个棋子";
    }

    public string? RosterAudience { get; private set; }

    private void AddRosterGroup(UnitDef unit, string owner, string label)
    {
        if (owner != "p1" || board.Story is not { } story)
        {
            AddGroup(board, unit, owner, label);
            return;
        }

        if (room.Package.Scenarios.Single(s => s.Id == room.ScenarioId).Script?.Setup
            is { SharedOpenSlotLimits: { } limits, OpenGroupCount: { } count } setup)
        {
            // 预备和额外部署只扣模型份数。手动建组和同一方案的各组共享名额。
            if (limits.ContainsKey(unit.Id)
                && StoryEngine.RemainingOpeningDeploymentCopies(board, setup, room.Package, limits)[unit.Id] == 0)
                throw new OperationError("该单位已无可用部署组份数");
            var roster = board.Groups.Where(g => story.ManualOpenGroups.Contains(g.Id))
                .Select(g => g.UnitDefId).Append(unit.Id).ToArray();
            var shared = roster.Count(limits.ContainsKey);
            if (roster.Length - shared + Math.Min(shared, 1) > count)
                throw new OperationError("本任务的开放组名额已满");
        }
        var group = AddGroup(board, unit, owner, label);
        story.ManualOpenGroups.Add(group.Id);
        // 与效果加入的开放组共用展示和部署资格。保密不影响指挥官方把它部署上场。
        story.AdditionalOpenDeploymentGroups.Add(group.Id);
        if (!story.OpenDeploymentGroupsPublic)
        {
            story.UnrevealedReserveGroups.Add(group.Id, group.FigureIds);
            RosterAudience = "p1";
        }
    }

    private void RequireRosterUnit(UnitDef unit, string owner)
    {
        if (unit.Mode is not null && unit.Mode != room.Mode)
            throw new OperationError($"当前模式不能加入 {ContentName.Display(unit.Name, unit.NameZh)}");
        if (board.Story is null)
            return;
        if (owner == "p1" && unit.Unique && room.CampaignId is not null)
        {
            var unavailable = board.Story.UnearnedUniqueUnits;
            // 旧房间没有开场快照，按同一战役的存档判断。
            if (unavailable is null && rules?.Story?.TryActiveCampaign() is { } campaign)
                unavailable = StoryEngine.UnearnedUniqueUnits(campaign);
            if (unavailable?.Contains(unit.Id) == true)
                throw new OperationError($"本战役尚未取得 {ContentName.Display(unit.Name, unit.NameZh)} 的部署资格");
        }
        if (owner == "p1" && board.Story.OpenDeploymentGroups is not null)
            throw new OperationError("本任务的指挥官方阵容由剧本选定");
        var script = room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId).Script;
        if (script is not null && (script.RosterExclusions?.GetValueOrDefault(owner)?.Contains(unit.Id) == true
            && (owner != "p1" || !board.Story.IgnoreOpenDeploymentRosterExclusions)
            || owner == "p1" && StoryEngine.ExcludedByOpenDeploymentRules(unit, script, board.Story)))
            throw new OperationError($"本任务的阵容不能加入 {ContentName.Display(unit.Name, unit.NameZh)}");
    }

    internal static GroupView AddGroup(BoardState board, UnitDef def, string owner, string label,
        int healthBonus = 0, int activationTokens = 1)
    {
        var groupId = RoomState.NewId();
        int? health = healthBonus == 0 ? null : checked(def.Health + healthBonus);
        if (health is <= 0)
            throw new OperationError("英雄生命上限必须大于零");
        var figures = Enumerable.Range(1, def.Figures)
            .Select(index => new FigureView(RoomState.NewId(), groupId, owner, def.Id, $"{label} {index}", null, null,
                def.Size.W, def.Size.H, 0, 0, [], [], false) { Health = health }).ToArray();
        var group = new GroupView(groupId, owner, def.Id, label, false, figures.Select(figure => figure.Id).ToArray())
        {
            ActivationTokens = activationTokens
        };
        board.Groups.Add(group);
        board.Figures.AddRange(figures);
        return group;
    }

    private string RemoveGroup()
    {
        var index = GroupIndex(input.Text("groupId"));
        var group = board.Groups[index];
        GroupAttachments.Return(board, group.Id, rules);
        foreach (var figure in board.Figures.Where(figure => figure.GroupId == group.Id).ToArray())
            DropCarriedTokens(board, figure);
        board.Story?.ManualOpenGroups.Remove(group.Id);
        board.Story?.AdditionalOpenDeploymentGroups.Remove(group.Id);
        board.Story?.UnrevealedReserveGroups.Remove(group.Id);
        board.Groups.RemoveAt(index);
        board.Figures.RemoveAll(figure => figure.GroupId == group.Id);
        if (board.Activation?.GroupId == group.Id)
            board.Activation = null;
        return $"移除部署组 {group.Label}";
    }

    internal static void DropCarriedTokens(BoardState board, FigureView figure)
    {
        foreach (var token in board.Tokens.Where(token => board.Interaction.Carriers.GetValueOrDefault(token.Id) == figure.Id).ToArray())
        {
            var cell = figure.X is { } x && figure.Y is { } y ? new Cell(x, y) : new(token.X, token.Y);
            ChangeTokenCarrier(board, token, new(token.Id, cell));
        }
    }

    private string MoveFigure()
    {
        var index = Index(board.Figures, input.Text("figureId"), figure => figure.Id, "棋子");
        var figure = board.Figures[index];
        if (figure.IsWithdrawn && FigureDamage.IsHero(room, board, figure))
            throw new OperationError("英雄已退出任务");
        if (board.Story?.EvacuatedFigures.Contains(figure.Id) == true)
            throw new OperationError("棋子已撤离任务");
        var x = input.OptionalInt("x");
        var y = input.OptionalInt("y");
        if ((x is null) != (y is null))
            throw new OperationError("横纵坐标必须一起提供");
        if (x is { } mapX && y is { } mapY)
            CheckCell(mapX, mapY);

        var reason = input.OptionalText("reason");
        if (reason is not null && string.IsNullOrWhiteSpace(reason))
            throw new OperationError("手动修正须填写理由");
        if (reason is null && figure.Owner == "p1" && figure.X is null && x is not null
            && room.Mode == "campaign" && board.Phase == BoardState.StatusPhase)
            throw new OperationError("状态阶段请使用整组部署。手动摆放须填写修正理由");
        if (reason is null && rules?.Board.Activation?.FigureId == figure.Id
            && board.ActionState.BlockedActions.Contains("move"))
            throw new OperationError("本次激活不能执行移动");
        var destination = x is { } left && y is { } top ? LogLocation.To(room, board, left, top) : "到备战区";
        var label = GroupDisplay.InSentence(room, board, figure);
        var path = input.Property("path");
        var strain = input.OptionalInt("strain");
        if (strain is not null && (strain is < 1 or > 2 || rules is null || reason is not null || figure.X is null || figure.Y is null))
            throw new OperationError("只有正常移动可以补 1 或 2 点疲劳");
        if (reason is null && figure.X is not null && figure.Y is not null)
        {
            if (x is null || y is null)
                throw new OperationError("移回备战区须填写手动修正理由");
            string? payment = null;
            if (strain is not null)
            {
                ActionEngine.RequireFigure(board, seat, figure.Id);
                payment = ActionEngine.BuyMovement(rules!, seat, strain.Value);
                figure = board.Figures[index];
            }
            var (costs, steps, footprints) = ActionEngine.PlanMovement(room, board, seat, figure, new Cell(x.Value, y.Value), path);
            var cost = costs.Sum();
            var start = MovementFootprint.Of(figure);
            if (payment is not null && steps.Count == 0)
                throw new OperationError("请选择要走到的格子");
            var end = footprints?[^1] ?? (start with { Cell = new(x.Value, y.Value) });
            if (payment is null && rules is not null && !FigureConditionHooks.StepwisePush(rules, figure)
                && StartMassivePush(rules, figure, end, steps, footprints))
                return $"{label} 开始移动并推离棋子";
            if (rules is not null && steps.Count > 0)
            {
                if (rules.StartMovement(figure, footprints ?? steps.Select(cell => start with { Cell = cell }).ToArray(),
                    costs[0], strain ?? 0))
                {
                    if (payment is not null)
                        return payment;
                    rules.Prompt = new("figure.move", figure.Id);
                    return $"{label} 开始移动";
                }
            }
            else
            {
                board.ActionState = board.ActionState with { MovementPoints = board.ActionState.MovementPoints - cost };
                board.Figures[index] = figure with { X = x, Y = y, W = end.W, H = end.H };
            }
            if (rules?.OperationMovement is { } walk)
                rules.MovementSummary = BattleReport.Walk(label, walk);
            return $"移动 {label}{LogLocation.Route(start.Cell, end.Cell)}，花费 {cost} 点移动{rules?.OperationMovement?.ExtraText()}";
        }

        if (x is not null && board.Groups.Find(g => g.Id == figure.GroupId) is { SetAside: true } reserved)
        {
            if (reason is null)
                throw new OperationError("此组正在等待延迟部署");
            board.Groups[board.Groups.IndexOf(reserved)] = reserved with { SetAside = false };
        }
        if (reason is null && (figure.Defeated || board.Activation is not null))
            throw new OperationError("此摆放须填写手动修正理由");
        if (reason is null && x is { } deploymentX && y is { } deploymentY
            && StoryDeploymentCells.AllowedCells(StoryDeploymentCells.CurrentStage(room, board), board, figure) is { } area
            && !StoryPlacement.Footprint(figure, new(deploymentX, deploymentY)).All(area.Contains))
            throw new OperationError("指定的部署格不在该单位的可部署范围内");
        if (reason is null && x is { } leftCell && y is { } topCell
            && ActionEngine.ForbiddenInterior(room, board, figure) is { } interior
            && interior.Overlaps(StoryPlacement.Footprint(figure, new(leftCell, topCell))))
            throw new OperationError("巨型棋子不能进入室内格");
        var deploying = reason is null && figure.X is null && x.HasValue;
        var massiveDeployment = deploying && ActionEngine.IsMassive(room, figure);
        if (deploying && board.Story is { } story)
        {
            // 同名的预留组和开放组可以同时存在。是否已经公开也不能代替部署资格。
            if (story.OpenDeploymentGroups?.Contains(figure.GroupId) == true
                || story.AdditionalOpenDeploymentGroups.Contains(figure.GroupId)
                || story.ManualOpenGroups.Contains(figure.GroupId))
                throw new OperationError("开放组请通过整组部署上场。手动修正须填写理由");
            if (story.UnrevealedReserveGroups.ContainsKey(figure.GroupId))
                throw new OperationError("预留组须等待剧本部署。手动修正须填写理由");
        }
        if (deploying)
        {
            // 单格和多格都检查完整底座。只有巨型棋子可以推离占格者。
            var anchor = new Cell(x!.Value, y!.Value);
            var placement = new StoryPlacementDef(figure.Owner) { IgnoreTerrain = EffectRuntime.IsMobile(board, figure) };
            if (StoryPlacement.Candidates(room, board, placement, [anchor], [], figure, deploy: true).Length == 0)
                throw new OperationError(massiveDeployment
                    ? "指定的部署格放不下完整底座或无法推离其他棋子" : "指定的部署格放不下完整底座");
        }
        board.Figures[index] = figure with { X = x, Y = y };
        if (rules is not null)
            rules.RecordMovement(MovementView.Place(figure, board.Figures[index]));
        if (massiveDeployment)
            DeploymentPush(rules, figure);
        if (x is null && GroupAttachments.OffMap(board, figure.GroupId))
            GroupAttachments.ReturnSupply(board, figure.GroupId, rules);
        if (room.Mode == "skirmish" && rules is not null && reason is null && figure.X is null && x is not null
            && board.Figures.Where(item => item.GroupId == figure.GroupId && !item.Defeated && !item.IsWithdrawn)
                .All(EffectRuntime.InPlay))
            GroupAttachments.Deployed(rules, board.Groups.Single(group => group.Id == figure.GroupId));
        return reason is null ? $"移动 {label}{destination}" : $"手动修正 {label}{destination}，理由：{reason}";
    }

    private string AdjustFigure()
    {
        var index = Index(board.Figures, input.Text("figureId"), figure => figure.Id, "棋子");
        var figure = board.Figures[index];
        if (figure.IsWithdrawn && FigureDamage.IsHero(room, board, figure))
            throw new OperationError("英雄已退出任务");
        var added = input.TextArray("conditionsAdd") ?? [];
        var removed = input.TextArray("conditionsRemove") ?? [];
        var flags = new Dictionary<string, bool>(figure.Flags);
        var flagChanges = input.Property("flags");
        if (flagChanges.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            if (flagChanges.ValueKind != JsonValueKind.Object)
                throw OperationInput.Missing("flags");
            foreach (var flag in flagChanges.EnumerateObject())
            {
                if (flag.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw OperationInput.Missing("flags");
                flags[flag.Name] = flag.Value.GetBoolean();
            }
        }

        var adjusted = ApplyFigureAdjustment(room, board, figure, input.OptionalInt("damage") ?? 0,
            input.OptionalInt("strain") ?? 0, added, removed, flags);
        // 修正只看当时这一面，负伤翻面会重置伤害。
        var unit = ActionEngine.Unit(room, figure);
        var hpBefore = BattleReport.Remaining(figure, unit);
        var hpAfter = Math.Max(0, FigureRules.CurrentHealth(figure, unit) - adjusted.Damage);
        board.Figures[index] = adjusted;
        rules?.NoteFigure(figure, adjusted, hpBefore: hpBefore, hpAfter: hpAfter);
        FigureConditionHooks.NotifyConditionChanges(rules, adjusted, figure.Conditions, adjusted.Conditions);
        if (FigureDamage.IsHero(room, board, figure))
        {
            // 兼容旧客户端直接点负伤和退出的按钮，也执行完整的桌面变更。
            if (adjusted.IsWithdrawn)
                return WithdrawHero(index);
            if (adjusted.IsWounded && !figure.IsWounded)
            {
                board.Figures[index] = adjusted with { Flags = figure.Flags };
                return WoundHero(index);
            }
            if (figure.IsWounded && !adjusted.IsWounded)
                throw new OperationError("请用撤销取消负伤");
        }
        var changes = new List<string> { $"调整 {GroupDisplay.InSentence(room, board, figure)}" };
        if (adjusted.Damage != figure.Damage)
            changes.Add($"伤害 {figure.Damage} → {adjusted.Damage}");
        if (adjusted.Strain != figure.Strain)
            changes.Add($"疲劳 {figure.Strain} → {adjusted.Strain}");

        var addedConditions = adjusted.Conditions.Except(figure.Conditions).ToArray();
        var removedConditions = figure.Conditions.Except(adjusted.Conditions).ToArray();
        if (addedConditions.Length > 0)
            changes.Add($"添加状态 {ConditionNames(addedConditions)}");
        if (removedConditions.Length > 0)
            changes.Add($"移除状态 {ConditionNames(removedConditions)}");

        var otherFlags = new List<string>();
        foreach (var (name, value) in flags)
        {
            var existed = figure.Flags.TryGetValue(name, out var previousValue);
            if (value == previousValue && (existed || name is "wounded" or "withdrawn"))
                continue;

            switch (name)
            {
                case "wounded":
                    changes.Add(value ? "负伤" : "取消负伤");
                    break;
                case "withdrawn":
                    changes.Add(value ? "退出任务" : "取消退出任务");
                    break;
                default:
                    otherFlags.Add($"{name}={value}");
                    break;
            }
        }
        if (otherFlags.Count > 0)
            changes.Add($"标记 {string.Join("、", otherFlags)}");

        if (changes.Count == 1)
            throw new NoChangeError();
        var text = string.Join("，", changes);
        if (rules is not null && adjusted.Damage != figure.Damage)
        {
            changes[1] = BattleReport.Resource("生命", hpBefore, hpAfter);
            rules.CorrectionSummary = string.Join("，", changes);
        }
        return text;
    }

    private static FigureView ApplyFigureAdjustment(RoomState room, BoardState board, FigureView figure, int damage, int strain, string[] added,
        string[] removed, Dictionary<string, bool> flags) => figure with
    {
        Damage = Math.Max(0, checked(figure.Damage + damage)),
        Strain = Math.Max(0, checked(figure.Strain + strain)),
        Conditions = figure.Conditions.Union(added.Where(id =>
            !FigureDamage.ConditionBlocked(room, board, figure, id))).Except(removed).ToArray(),
        Flags = flags
    };

    private string ConditionNames(string[] ids) => string.Join("、", ids.Select(id =>
    {
        var def = room.Package.Conditions.FirstOrDefault(condition => condition.Id == id);
        return def is null ? id : ContentName.Display(def.Name, def.NameZh);
    }));

    private string PlaceToken()
    {
        var defId = input.OptionalText("defId");
        var def = defId is null ? null : Find(room.Package.Tokens, defId, token => token.Id, "标记物定义");
        var (x, y) = Cell();
        var label = input.OptionalText("label") ?? (def is null ? "标记物" : ContentName.Display(def.Name, def.NameZh));
        var token = new TokenView(RoomState.NewId(), defId, label, input.OptionalText("color") ?? def?.Color,
            x, y, input.OptionalBool("faceUp") ?? true, Seat(input.OptionalText("owner")))
        {
            BackImage = def?.BackImage,
            BackColor = def?.BackColor
        };
        board.Tokens.Add(AttackableOptions.Initialize(TokenFaces.Turn(token, token.FaceUp, seat), def?.Attackable));
        return $"放置 {LogLabel(token)}{LogLocation.To(room, board, x, y)}";
    }

    // 剧本桌面的暗面日志只发给指挥官方，照旧写正面。其他桌面的日志双方都看得到。
    private string LogLabel(TokenView token) =>
        board.Story is { } story && StoryVisibility.CanSeeTokenFace(story, token, "p1")
            ? token.Label : TokenLabel(token);

    private string Token(string verb)
    {
        var index = Index(board.Tokens, input.Text("tokenId"), token => token.Id, "标记物");
        var token = board.Tokens[index];
        if (verb == "移除")
        {
            RemoveBoardToken(token);
            verb = TokenRemovalVerb(input.OptionalText("reason"));
        }
        else if (verb == "翻面")
        {
            if (SkirmishControl.Rule(room, board) is { } control && control.TokenDefId == token.DefId)
                throw new OperationError("计分标记不能手动翻面");
            board.Tokens[index] = TokenFaces.Turn(token, !token.FaceUp, seat);
            // 翻面的一瞬间双方都看得到正面。
            return $"翻面标记物 {token.Label}";
        }
        else
        {
            var (x, y) = Cell();
            board.Tokens[index] = token with { X = x, Y = y };
            return $"移动 {LogLabel(token)}{LogLocation.To(room, board, x, y)}";
        }

        return $"{verb}标记物 {LogLabel(token)}";
    }

    internal void RemoveBoardToken(TokenView token)
    {
        board.Tokens.Remove(token);
        board.Interaction.Carriers.Remove(token.Id);
        board.Interaction.RetainedSuccesses.Remove(token.Id);
        board.Interaction.UsedChecks.Remove(token.Id);
    }

    internal static string TokenRemovalVerb(string? reason) => reason switch
    {
        "claimed" => "拿取",
        "disarmed" => "拆除",
        "destroyed" => "摧毁",
        _ => "移除"
    };

    private const string DoorPush = "door.push";
    private sealed record DoorPushChoice(string DoorId, string[] Selected);

    internal static void RegisterDoorPush(RuleHooks hooks) =>
        hooks.RegisterChoice(DoorPush, (context, option, data) =>
        {
            var pending = data!.Value.Deserialize<DoorPushChoice>(Database.Json)!;
            var door = DoorObjects.Find(context.Board, DoorObjects.Groups(context.Room, context.Board), pending.DoorId)
                ?? throw new OperationError("找不到门");
            CloseDoor(context, door, [.. pending.Selected, option]);
        });

    private string ToggleDoor()
    {
        var groups = DoorObjects.Groups(room, board);
        var id = input.OptionalText("doorId");
        if (id is null)
        {
            // 旧客户端按边提交，也要操作整扇门。
            var edge = input.Text("edgeId");
            id = groups.FirstOrDefault(group => group.EdgeIds.Contains(edge))?.Id ?? edge;
        }
        var door = DoorObjects.Find(board, groups, id) ?? throw new OperationError("找不到门");
        var label = DoorLabel.ForLog(room, board, door);
        if (!DoorObjects.IsOpen(board, door))
        {
            DoorObjects.RequireManualOpening(room, board, door, seat);
            DoorObjects.Open(board, door);
            return $"打开{label}";
        }
        CloseDoor(rules!, door, []);
        return $"关闭{label}";
    }

    private static void CloseDoor(RuleBatchContext context, StoryDoor door, List<string> selected)
    {
        var board = context.Board;
        var closed = board.Map with
        {
            Edges = board.Map.Edges.Select(edge => door.EdgeIds.Contains(edge.Id) ? edge with { Open = false } : edge).ToArray()
        };
        var index = 0;
        var moves = DoorClosure.Plan(context.Room, board, closed, door.EdgeIds, (figure, options) =>
        {
            if (index < selected.Count)
                return selected[index++];
            if (options.Length == 1)
            {
                selected.Add(options[0].Id);
                return selected[index++];
            }
            var owner = figure.Owner is "p1" or "p2" ? figure.Owner : context.Seat;
            context.Ask(owner, DoorPush, $"{GroupDisplay.InSentence(context.Room, board, figure, owner)}移到最近的哪个空格？", options, DoorPush,
                JsonSerializer.SerializeToElement(new DoorPushChoice(door.Id, [.. selected]), Database.Json),
                resumeSeat: context.Seat, figureId: figure.Id);
            return null;
        });
        if (moves is null)
            return;
        board.Map = closed;
        foreach (var (figure, move) in moves)
            FigureConditionHooks.MoveAlongPath(context, figure, [.. move.Path], true, false,
                (end, report) => context.Log(DoorPush, $"{GroupDisplay.InSentence(context.Room, board, figure)}{FigureConditionHooks.ArrivalText(context, true, end)}",
                    FigureDamage.Audience(board, figure.Id), report));
    }

    private string CreateTracker()
    {
        var name = input.Text("name");
        var value = input.Int("value");
        board.Trackers.Add(new(RoomState.NewId(), name, Seat(input.OptionalText("owner")), value));
        return $"建立计数器 {name}，初始值 {value}";
    }

    private string ChangeTracker(string verb)
    {
        var index = Index(board.Trackers, input.Text("trackerId"), tracker => tracker.Id, "计数器");
        var tracker = board.Trackers[index];
        if (tracker.Id is "control-p1" or "control-p2")
            throw new OperationError("计分标记余量由任务自动结算");
        if (verb == "移除")
        {
            if (ModePreset.IsPresetTracker(tracker.Id) || SkirmishTrackers.IsDefined(room, board, tracker.Id))
                throw new OperationError("预设计数器只能调整数值");
            board.Trackers.RemoveAt(index);
            MissionValues.RefreshHealth(room, board, tracker.Id);
            return $"移除计数器 {tracker.Name}";
        }

        var value = verb == "设置" ? input.Int("value") : (long)tracker.Value + input.Int("delta");
        if (verb == "调整" && ResourceIncrease.CanRespond(rules, tracker, value - tracker.Value, "adjust"))
        {
            ResourceIncrease.Begin(rules!, tracker, value - tracker.Value, "adjust");
            return $"{verb}计数器 {tracker.Name}";
        }
        var updated = ModePreset.SetTracker(room, board, index, value, rules, "手动修正");
        return $"{verb}计数器 {SkirmishTrackers.Label(room, tracker)}，{tracker.Value} → {updated.Value}";
    }

    private string SetInitiative()
    {
        var initiative = Seat(input.Text("seat"))!;
        if (room.Mode == "campaign" && initiative != "p2")
            throw new OperationError("战役固定由英雄方先手");
        board.Initiative = initiative;
        return $"把先手设为 {room.Seats[board.Initiative].Label}";
    }

    private (int X, int Y) Cell()
    {
        var x = input.Int("x");
        var y = input.Int("y");
        CheckCell(x, y);
        return (x, y);
    }

    private void CheckCell(int x, int y)
    {
        if (x < 0 || x >= board.Map.Width || y < 0 || y >= board.Map.Height)
            throw new OperationError("坐标超出地图范围");
    }

    private static string? Seat(string? seat) =>
        seat is null or "p1" or "p2" ? seat : throw new OperationError("座位无效");

    private static int Index<T>(List<T> list, string id, Func<T, string> key, string kind)
    {
        var index = list.FindIndex(item => key(item) == id);
        return index >= 0 ? index : throw new OperationError($"找不到{kind}");
    }

    private static T Find<T>(IEnumerable<T> items, string id, Func<T, string> key, string kind) where T : class =>
        items.FirstOrDefault(item => key(item) == id) ?? throw new OperationError($"找不到{kind}");
}
