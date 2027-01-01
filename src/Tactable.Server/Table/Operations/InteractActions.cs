using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record InteractionState
{
    public Dictionary<string, string> Carriers { get; init; } = [];
    public HashSet<string> SearchedSupplyCrateIds { get; init; } = [];
    public HashSet<string> ExhaustedCardIds { get; init; } = [];
    public Dictionary<string, Dictionary<string, int>> RetainedSuccesses { get; init; } = [];
    // 沿用旧快照的字段名，保留已通过的互动记录。
    [JsonPropertyName("passedChecks")]
    public Dictionary<string, HashSet<string>> UsedChecks { get; init; } = [];
    // 同样沿用旧字段名。除检定外，也记没有检定但限每次激活一次的互动。
    [JsonPropertyName("activationCheckUses")]
    public Dictionary<string, string> ActivationUses { get; init; } = [];
}

internal sealed partial class BoardActions
{
    private const string InteractionChoice = "interact.choose";
    private const string CheckThreatChoice = "interact.checkThreat";
    private const string CheckStrainBonusChoice = "interact.checkStrainBonus";
    private const string CheckStrainRerollChoice = "interact.checkStrainReroll";
    private const string CheckRerollDieChoice = "interact.checkRerollDie";
    private const string DropChoice = "token.chooseDropCell";
    internal const string DamageDropContinuation = "token.dropAfterDamage";
    private const string PickUp = "token.pickup";
    private const string FlipControlToken = "control.flip";
    private const string InteractWithToken = "token.interact";
    private const string InteractWithRegion = "region.interact";
    private const string InteractWithFigure = "figure.interact";
    private const string BeforeInteractionContinuation = "interact.pipeline.beforeAction";
    private const string SupplyClaimContinuation = "interact.pipeline.claimSupply";
    private const string ClaimSupply = "token.claimSupply";
    private const string FinishSupplyDraw = "supply.finishClaim";
    private const string OpenDoor = "door.open";
    private const string InteractWithClosedDoor = "door.interact";

    private sealed record InteractionSelection(string FigureId, AttackTarget Target, string RuleId,
        string? Operation = null, bool? PayStrainBonus = null, EffectContinuation? Continuation = null,
        bool CheckedActionResponse = false, bool WaiveAction = false, bool AsHero = false, int BonusSuccesses = 0, string? RollId = null);
    private sealed record InteractionCandidate(AttackTarget Target, InteractionRule Rule, string Label,
        int PaidSuccesses = 0)
    {
        [JsonIgnore]
        public InteractionRegionView? Region { get; init; }
    }
    private sealed record InteractionReroll(InteractionSelection Selection, InteractionCandidate Candidate,
        string RollId, string Seed, int Cost, int PriorRetained, ActivationView? Action = null, int RerollsUsed = 0);
    private sealed record InteractionTestTrigger(string? Seat, string FigureId, string AttackId,
        InteractionSelection Selection, InteractionCandidate Candidate, int PriorRetained,
        int? AutomaticSuccesses, string? Seed, int RerollCost, ActivationView? Action = null,
        bool ApplyConditions = false);

    private RuleBatchContext InteractionBatch => rules ?? throw new OperationError("当前操作没有规则批次");

    internal static void RegisterInteractionHooks(RuleHooks hooks)
    {
        hooks.RegisterChoice(InteractionChoice, (context, option, data) =>
        {
            var choices = data!.Value.Deserialize<InteractionSelection[]>(Database.Json)!;
            var selected = choices[int.Parse(option, System.Globalization.CultureInfo.InvariantCulture)];
            var actions = new BoardActions(context.Room, context.Board, context.Seat, default, context);
            actions.ResolveInteraction(selected);
        });
        hooks.RegisterChoice(CheckThreatChoice, (context, option, data) =>
        {
            var selected = data!.Value.Deserialize<InteractionSelection>(Database.Json)!;
            var actions = new BoardActions(context.Room, context.Board, context.Seat, default, context);
            actions.ResolveInteraction(selected, payThreat: option == "pay");
        });
        hooks.RegisterChoice(CheckStrainBonusChoice, (context, option, data) =>
        {
            var selected = data!.Value.Deserialize<InteractionSelection>(Database.Json)!;
            var actions = new BoardActions(context.Room, context.Board, context.Seat, default, context);
            actions.ResolveInteraction(selected with { PayStrainBonus = option == "pay" });
        });
        hooks.RegisterChoice(CheckStrainRerollChoice, ResolveInteractionStrainReroll);
        hooks.RegisterChoice(CheckRerollDieChoice, ResolveInteractionDieReroll);
        hooks.Register(RuleTiming.TestBeforeRoll, RuleHookScope.AfterSides, 0, "test.pipeline.beforeRoll",
            (context, trigger) => ContinueInteractionBeforeRoll(context, trigger));
        hooks.Register(RuleTiming.TestRoll, RuleHookScope.AfterSides, 0, InteractionTestRollHook,
            (context, trigger) => ContinueInteractionTest(context, trigger, RuleTiming.TestResolve));
        hooks.Register(RuleTiming.TestResolve, RuleHookScope.AfterSides, 0, InteractionTestResolveHook,
            (context, trigger) => FinishInteractionTest(context, trigger));

        hooks.RegisterContinuation(BeforeInteractionContinuation, (context, trigger) =>
        {
            var selected = EffectRuntime.Field(trigger.Data, "selection").Deserialize<InteractionSelection>(Database.Json)!;
            var waived = context.EffectOutputs.RemoveAll(output => output.TriggerKey == trigger.Key
                && output.Type == "waiveInteractionAction") > 0;
            // 互动前的选择可以由对方来作，选完仍由原来那一方继续互动。
            context.ResumeAs(EffectRuntime.Text(EffectRuntime.Field(trigger.Data, "seat")));
            new BoardActions(context.Room, context.Board, context.Seat, default, context)
                .ResolveInteraction(selected with { CheckedActionResponse = true, WaiveAction = waived });
        });
        hooks.RegisterContinuation(SupplyClaimContinuation, (context, trigger) =>
        {
            var claim = trigger.Data!.Value.Deserialize<SupplyClaim>(Database.Json)!;
            new BoardActions(context.Room, context.Board, claim.Seat, default, context).FinishSupplyClaim(context, claim);
        });
        hooks.RegisterContinuation(FinishSupplyDraw, (context, trigger) =>
            context.FinishSupply(EffectRuntime.Field(trigger.Data, "cardId").GetString()!));
        hooks.RegisterChoice(DropChoice, ResolveDropChoice);
        CampaignCards.RegisterLifecycleHooks(hooks);
        hooks.Register(RuleTiming.FigureDefeated, RuleHookScope.Mission, int.MaxValue, DropChoice, OnFigureDefeated);
    }

    private string LegacyClaimSupply()
    {
        var tokenId = input.Text("tokenId");
        var figure = RequireInteractingFigure(input.Text("figureId"));
        if (HasMissionTokenInteraction(tokenId) || IsCarriedToken(tokenId))
        {
            if (!CampaignSupply.IsCrate(room.Package, RequireInteractionToken(tokenId)))
                throw new OperationError("请选择物资箱");
            return StartInteraction(figure, [new("token", tokenId)], requested: true);
        }
        var token = RequireInteractionToken(tokenId);
        if (!CampaignSupply.IsCrate(room.Package, token))
            throw new OperationError("请选择物资箱");
        if (SupplyUnavailable(figure) is { } reason)
            throw new OperationError(reason);
        StartSupplyClaim(InteractionBatch, figure, tokenId,
            new(seat, figure.Id, Values: EffectRuntime.Fields(("interact.target", tokenId))));
        return "领取物资箱";
    }

    private string Interact()
    {
        var figure = RequireInteractingFigure(input.Text("figureId"));
        var requested = input.Property("target").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
        var targets = requested ? [AttackTarget.Read(input)] : InteractionTargets();
        return StartInteraction(figure, targets, requested);
    }

    // 场景有不同费用时，先选规则再付费。沿用旧场景在发出待选前扣行动的顺序。
    internal bool PaysInteractionOnSelection(string? operation) =>
        IsMarkedCrateInteraction(operation) || operation == "interact" && board.Activation is not null
            && board.Figures.Find(item => item.Id == input.OptionalText("figureId")) is { } figure
            && InteractionTargets().Any(target => IsMarkedCrate(figure, target)) ||
        operation is "interact" or "token.interact" or "token.claimSupply" or "token.pickup"
            && (MissionInteractions.PaysOnSelection(room, board)
                || board.Activation is not null && EffectRuntime.HasBeforeInteraction(room))
            && (operation == "interact" || HasMissionTokenInteraction(input.Text("tokenId")));

    private bool IsMarkedCrateInteraction(string? operation)
    {
        if (operation != "interact" || input.Property("target").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return false;
        var target = AttackTarget.Read(input);
        var actor = board.Figures.Find(figure => figure.Id == input.OptionalText("figureId"));
        var token = board.Tokens.Find(item => item.Id == target.Id);
        return target.Kind == "token" && actor is not null && FigureDamage.IsHero(room, board, actor)
            && token is not null && CampaignSupply.IsCrate(room.Package, token)
            && InstanceMarkers.Count(token.Markers, "recon") > 0;
    }

    internal bool HasMissionTokenInteraction(string tokenId) =>
        MissionInteractions.For(room, board, "token", MissionInteractions.TokenRef(board, tokenId), tokenId).Any();

    internal string InteractWithMissionToken(string tokenId, string figureId) =>
        StartInteraction(RequireInteractingFigure(figureId), [new("token", tokenId)], requested: true);

    internal void BeginEffectInteraction(string figureId, AttackTarget target, EffectContinuation continuation,
        bool asHero = false, int bonusSuccesses = 0)
    {
        var figure = RequireInteractingFigure(figureId);
        var legal = InteractionOptions(figure, [target], strict: true, asHero).ToArray();
        if (legal.Length == 0)
            throw new OperationError("目标当前不能互动");
        var candidates = legal.Where(candidate => EffectInteractionCostReason(candidate) is null).ToArray();
        if (candidates.Length == 0)
            throw new OperationError(EffectInteractionCostReason(legal[0])!);
        SelectEffectInteraction(figure, candidates, continuation, asHero, bonusSuccesses);
    }

    internal bool HasEffectInteractionCandidate(string figureId, bool asHero) =>
        FindInteractingFigure(figureId) is { } figure && EffectInteractionCandidates(figure, asHero).Any();

    internal void ChooseEffectInteraction(string figureId, EffectContinuation continuation, bool asHero, int bonusSuccesses)
    {
        var figure = RequireInteractingFigure(figureId);
        var candidates = EffectInteractionCandidates(figure, asHero).ToArray();
        if (candidates.Length == 0)
            throw new OperationError("附近没有可互动的目标");
        SelectEffectInteraction(figure, candidates, continuation, asHero, bonusSuccesses);
    }

    private IEnumerable<InteractionCandidate> EffectInteractionCandidates(FigureView figure, bool asHero) =>
        EffectRuntime.InteractionBlocked(room, board, figure, asHero: asHero) is null
            ? InteractionOptions(figure, InteractionTargets(), strict: false, asHero)
                .Where(candidate => EffectInteractionCostReason(candidate) is null)
            : [];

    private void SelectEffectInteraction(FigureView figure, InteractionCandidate[] candidates, EffectContinuation continuation,
        bool asHero, int bonusSuccesses)
    {
        var choices = candidates.Select(candidate => new InteractionSelection(figure.Id, candidate.Target,
            candidate.Rule.Id, Continuation: continuation, AsHero: asHero, BonusSuccesses: bonusSuccesses)).ToArray();
        if (choices.Length == 1)
        {
            ResolveInteraction(choices[0]);
            return;
        }

        InteractionBatch.Ask(seat, InteractionChoice, "要做哪项互动？",
            candidates.Select(InteractionOptionView).ToArray(),
            InteractionChoice, JsonSerializer.SerializeToElement(choices, Database.Json),
            hideOptionCount: candidates.Any(PrivateInteraction));
    }

    private string StartInteraction(FigureView figure, AttackTarget[] targets, bool requested)
    {
        return StartInteractionOptions(figure, InteractionOptions(figure, targets, strict: requested).ToArray(), targets.Length);
    }

    private string StartInteractionOptions(FigureView figure, InteractionCandidate[] candidates, int targetCount)
    {
        var operation = input.OptionalText("type");
        var payOnSelection = PaysInteractionOnSelection(operation);
        candidates = SelectableInteractions(figure, candidates, targetCount, payOnSelection);
        var choices = candidates.Select(candidate => new InteractionSelection(figure.Id, candidate.Target,
            candidate.Rule.Id, IsMarkedCrate(figure, candidate.Target) ? null : payOnSelection ? operation : null)).ToArray();
        if (choices.Length == 1)
        {
            var context = InteractionBatch;
            var logs = context.Story?.Logs ?? context.Logs;
            var start = logs.Count;
            ResolveInteraction(choices[0]);
            // 只从本次公开的结果提取动作，不复述私有选项、检定或未公开的标记。
            var result = logs.Skip(start).FirstOrDefault(entry => entry.Audience is null
                && entry.Type is "interact" or PickUp or ClaimSupply);
            return result?.Text ?? "完成互动";
        }

        InteractionBatch.Ask(seat, InteractionChoice, "要做哪项互动？",
            candidates.Select(InteractionOptionView).ToArray(),
            InteractionChoice, JsonSerializer.SerializeToElement(choices, Database.Json),
            hideOptionCount: candidates.Any(PrivateInteraction));
        InteractionBatch.Prompt = new("interact");
        return "请求选择互动";
    }

    private InteractionCandidate[] SelectableInteractions(FigureView figure, InteractionCandidate[] candidates,
        int targetCount, bool payOnSelection)
    {
        if (candidates.Length == 0)
            throw new OperationError(targetCount == 1 ? "目标不在互动范围内或当前不能互动" : "附近没有可互动的目标");

        if (payOnSelection)
        {
            ActionEngine.RequireFigure(board, seat, figure.Id);
            var affordable = candidates.Where(candidate => CanSelectInteraction(figure, candidate)).ToArray();
            if (affordable.Length == 0)
                throw new OperationError(InteractionCostReason(figure, candidates[0])!);
            candidates = affordable;
        }
        return candidates;
    }

    private string InteractionChoiceLabel(InteractionCandidate candidate) => candidate.Target.Kind == "token"
        ? TokenFaces.ChoiceLabel(board, seat, candidate.Target.Id, candidate.Label) : candidate.Label;

    private bool PrivateInteraction(InteractionCandidate candidate) =>
        candidate.Target.Kind == "token" && TokenInteractionAudience(candidate.Target.Id) is not (null or "all");

    private ChoiceOptionView InteractionOptionView(InteractionCandidate candidate, int index)
    {
        var token = candidate.Target.Kind == "token" && !IsCarriedToken(candidate.Target.Id)
            ? board.Tokens.Find(t => t.Id == candidate.Target.Id) : null;
        return new(index.ToString(System.Globalization.CultureInfo.InvariantCulture), InteractionChoiceLabel(candidate))
        {
            Region = candidate.Region,
            TokenId = token?.Id,
            Target = candidate.Target.Kind == "door" ? candidate.Target : null,
            Cell = candidate.Target.Kind switch
            {
                "token" when token is not null => new(token.X, token.Y),
                "figure" when board.Figures.Find(f => f.Id == candidate.Target.Id) is { X: { } x, Y: { } y } => new(x, y),
                _ => null
            }
        };
    }

    internal string[] InteractionTargetIds(FigureView figure) => InteractionTargetIds(figure, out _);

    internal string[] InteractionTargetIds(FigureView figure, out InteractionRegionView[]? regions) =>
        InteractionTargetIds(figure, out regions, out _);

    internal string[] InteractionTargetIds(FigureView figure, out InteractionRegionView[]? regions,
        out Dictionary<string, string>? labels)
    {
        var candidates = InteractionOptions(figure, InteractionTargets(), strict: false)
            .Where(candidate =>
            {
                if (CanSelectInteraction(figure, candidate))
                    return true;
                if (!ExplainActions)
                    return false;
                // 区域也可能允许相邻互动。这里只提示已经站在里面、仅差移动点的行动席。
                if (candidate.Region is { } region && candidate.Rule.MovementPointCost is { } points
                    && OccupiedCells(board, figure).Any(region.Cells.Contains))
                    RegionShortfalls.Add(new(region.Id, region.Label, points, points - board.ActionState.MovementPoints));
                if (candidate.Target.Kind == "token" && !SeesFace(candidate.Target.Id))
                    interactionBlock ??= "当前棋子不符合互动条件";
                else
                    interactionBlock ??= candidate.Rule.MovementPointCost is { } cost
                        ? $"互动还差 {cost - board.ActionState.MovementPoints} 个移动点"
                        : InteractionCostReason(figure, candidate);
                return false;
            }).ToArray();
        if (ExplainActions)
            selectableInteractions = candidates;
        var areas = candidates.Select(candidate => candidate.Region).OfType<InteractionRegionView>()
            .GroupBy(region => region.Id)
            .Select(group => group.Count() == 1 ? group.First() : group.First() with { MovementPointCost = null, ActionLabel = null })
            .ToArray();
        regions = areas.Length > 0 ? areas : null;
        var targets = candidates.GroupBy(candidate => candidate.Target.Id).ToArray();
        // 只有一种互动时提交就直接结算，先把要做什么、花多少告诉玩家。多种互动会弹待选，不在这里写。
        labels = targets.Where(target => (target.Count() == 1 || target.Key == figure.Id)
                && (target.First().Target.Kind != "token" || SeesFace(target.Key)
                    || MissionInteractions.PublicInteraction(room, board, target.First().Rule.MissionInteractionId) is not null))
            .ToDictionary(target => target.Key, target => InteractionChoiceLabel(target.First()));
        if (labels.Count == 0)
            labels = null;
        return targets.Select(target => target.Key).ToArray();
    }

    private bool SeesFace(string tokenId) => board.Tokens.Find(token => token.Id == tokenId) is { } token
        && (board.Story is { } story ? StoryVisibility.CanSeeTokenFace(story, token, seat) : KnowsFace(token));

    internal bool HasFreeInteraction(FigureView figure) =>
        EffectRuntime.InteractionBlocked(room, board, figure) is null
        && InteractionOptions(figure, InteractionTargets(), strict: false)
            .Any(candidate => candidate.Rule.MovementPointCost == 0 || IsMarkedCrate(figure, candidate.Target)
                || CanRespondBeforeInteraction(figure, candidate));

    private bool CanSelectInteraction(FigureView figure, InteractionCandidate candidate) =>
        InteractionCostReason(figure, candidate) is null || CanRespondBeforeInteraction(figure, candidate);

    private bool CanRespondBeforeInteraction(FigureView figure, InteractionCandidate candidate) =>
        candidate.Rule.MovementPointCost is null && !IsMarkedCrate(figure, candidate.Target)
        && EffectRuntime.HasBeforeInteraction(room)
        && EffectRuntime.CanRespondBeforeInteraction(room, board, BeforeInteractionWindow(figure, candidate.Target));

    private EffectWindow BeforeInteractionWindow(FigureView figure, AttackTarget target) =>
        new(figure.Owner, figure.Id, Values: EffectRuntime.Fields(
            ("interact.target", target.Id), ("interact.targetKind", target.Kind),
            ("interact.audience", target.Kind switch
            {
                "token" => TokenInteractionAudience(target.Id),
                "figure" => FigureDamage.Audience(board, target.Id),
                _ => null
            }),
            ("interact.targetRef", target.Kind == "token" ? MissionInteractions.TokenRef(board, target.Id) : null)));

    private bool IsMarkedCrate(FigureView figure, AttackTarget target) => target.Kind == "token"
        && FigureDamage.IsHero(room, board, figure)
        && board.Tokens.Find(item => item.Id == target.Id) is { } token
        && CampaignSupply.IsCrate(room.Package, token)
        && InstanceMarkers.Count(token.Markers, "recon") > 0;

    private string? InteractionCostReason(FigureView figure, InteractionCandidate candidate) =>
        candidate.Rule.MovementPointCost is not null ? EffectInteractionCostReason(candidate)
            : candidate.Rule.TargetId is { } targetId && IsMarkedCrate(figure, new("token", targetId)) ? null
            : board.Activation is { } active ? ActionEngine.ActionReason(room, board, active, figure, "interact") : null;

    private string? EffectInteractionCostReason(InteractionCandidate candidate)
    {
        if (candidate.Rule.MovementPointCost is not { } points || points <= board.ActionState.MovementPoints)
            return null;
        // 暗面费用可能透露标记身份。代替另一席行动时也不能报对方的余额。
        return board.Activation?.Seat != seat || candidate.Target.Kind == "token" && !SeesFace(candidate.Target.Id)
            ? "没有足够的移动点进行互动" : $"互动还差{points - board.ActionState.MovementPoints}移动点";
    }

    private IEnumerable<InteractionCandidate> InteractionOptions(FigureView figure, AttackTarget[] targets, bool strict, bool asHero = false)
    {
        var geometry = TableGeometry.For(board, room.Package);
        return targets.SelectMany(target => InteractionOptions(geometry, figure, target, strict, asHero));
    }

    private FigureView? FindInteractingFigure(string figureId) => board.Figures.Find(item =>
        item.Id == figureId && item.Owner == seat && !item.Defeated && !item.IsWithdrawn
        && item.X is not null && item.Y is not null && StoryVisibility.CanSeeGroup(board, item.GroupId, seat));

    private FigureView RequireInteractingFigure(string figureId) => FindInteractingFigure(figureId)
        ?? throw new OperationError("请选择本方在场的棋子");

    internal IEnumerable<(ChoiceOptionView Option, AttackTarget Target, bool Interact)> EffectDoorActions(
        string figureId, bool interact, int damage)
    {
        if (FindInteractingFigure(figureId) is not { } figure)
            yield break;
        var canInteract = interact && EffectRuntime.InteractionBlocked(room, board, figure) is null;
        foreach (var door in AdjacentClosedDoors(figure))
        {
            var target = new AttackTarget("door", door.Id);
            var label = DoorLabel.For(board.Map, door);
            if (canInteract && InteractionOptions(figure, [target], strict: false)
                    .Any(candidate => EffectInteractionCostReason(candidate) is null))
                yield return (new($"interact:{door.Id}", $"互动 {label}"), target, true);
            if (damage > 0 && board.DoorObjects.GetValueOrDefault(door.Id) is { Health: not null, IsIncapacitated: false })
                yield return (new($"damage:{door.Id}", $"对 {label} 造成 {damage} 点伤害"), target, false);
        }
    }

    internal IEnumerable<StoryDoor> AdjacentClosedDoors(FigureView figure) =>
        InteractionDoors(DoorObjects.Groups(room, board)).Where(door =>
            !DoorObjects.IsOpen(board, door) && DoorObjects.Cells(board, door).Any(cell => Occupies(figure, cell)));

    private IEnumerable<StoryDoor> InteractionDoors(StoryDoor[] groups) =>
        groups.Where(door => DoorObjects.Find(board, groups, door.Id) is not null)
            .Concat(board.Map.Edges.Where(edge => edge.Kind == "door" && !groups.Any(door => door.EdgeIds.Contains(edge.Id)))
                .Select(edge => new StoryDoor(edge.Id, [edge.Id])));

    // 只用当前地图上已公开的格。换图后同一编号沿用互动进度，位置重新取。
    private Cell[] RegionCells(StoryRegion region) => region.Cells
        .Where(cell => PackageValidation.IsPlayableCell(board.Map, cell[0], cell[1]))
        .Select(cell => new Cell(cell[0], cell[1])).ToArray();

    private AttackTarget[] InteractionTargets() =>
        [
            .. MissionInteractions.RegionIds(room, board).Select(id => new AttackTarget("region", id)),
            .. InteractionDoors(DoorObjects.Groups(room, board)).Select(door => new AttackTarget("door", door.Id)),
            .. board.Tokens.Where(token => board.Story is not { } story || StoryVisibility.CanSeeToken(story, token.Id, seat))
                .Select(token => new AttackTarget("token", token.Id)),
            .. board.Figures.Where(figure => MissionInteractions.IsOnBoard(figure)
                    && StoryVisibility.CanSeeGroup(board, figure.GroupId, seat)
                    && (MissionInteractions.ForFigure(room, board, figure).Any()
                        || board.Activation?.FigureId == figure.Id && EntryChecks(figure).Any()))
                .Select(figure => new AttackTarget("figure", figure.Id))
        ];

    private IEnumerable<InteractionCandidate> InteractionOptions(BoardGeometry geometry, FigureView actor, AttackTarget target, bool strict,
        bool asHero = false)
    {
        // 明示的代英雄互动和搬箱特例不放开其他任务目标。
        var companion = !asHero && board.Groups.Find(g => g.Id == actor.GroupId)?.IsCompanion == true;
        if (companion && (target.Kind != "token" || !CanCarrySupplyCrates(actor)))
            return [];
        if (target.Kind == "region")
        {
            var region = MissionInteractions.Region(room, board, target.Id);
            if (region is null || RegionCells(region) is not { Length: > 0 } cells)
                return [];
            var view = new InteractionRegionView(region.Id, region.NameZh ?? region.Name, cells);
            var options = MissionOptions(geometry, actor, target, new(target.Id, InteractionTargetKind.Region, cells),
                region.Id, InteractWithRegion, $"互动：{view.Label}", strict, asHero: asHero);
            return options?.Select(option => option with
            {
                Region = view with { MovementPointCost = option.Rule.MovementPointCost, ActionLabel = option.Rule.ActionLabel }
            }) ?? [];
        }

        if (target.Kind == "door")
        {
            var door = DoorObjects.Find(board, DoorObjects.Groups(room, board), target.Id)
                ?? throw new OperationError("找不到门");
            if (DoorObjects.IsOpen(board, door))
            {
                if (strict)
                    throw new OperationError("门已经打开");
                return [];
            }
            var doorTarget = new InteractionTarget(target.Id, InteractionTargetKind.Door, DoorObjects.Cells(board, door));
            var doorLabel = DoorLabel.For(board.Map, door);
            var label = $"打开{doorLabel}";
            if (MissionOptions(geometry, actor, target, doorTarget, door.Id, OpenDoor, label, strict,
                    closedDoorLabel: $"互动：{doorLabel}", asHero: asHero) is { } options)
                return options;
            if (DoorObjects.OpeningBlockReason(room, board, door, seat, actor) is { } reason)
            {
                if (strict)
                    throw new OperationError(reason);
                if (ExplainActions)
                    ExplainInteraction(geometry, actor, target, doorTarget, reason);
                return [];
            }
            return LegalOptions(geometry, actor, target, doorTarget,
                [(new(OpenDoor, InteractionTargetKind.Door, OpenDoor), label)]);
        }

        if (target.Kind == "figure")
        {
            if (asHero)
                return [];
            if (target.Id == actor.Id)
                return EntryChecks(actor);
            var other = board.Figures.Find(figure => figure.Id == target.Id
                && MissionInteractions.IsOnBoard(figure) && StoryVisibility.CanSeeGroup(board, figure.GroupId, seat));
            if (other is null)
                return [];
            return MissionOptions(geometry, actor, target, new(target.Id, InteractionTargetKind.Figure, OccupiedCells(board, other)),
                null, InteractWithFigure, $"互动：{GroupDisplay.InSentence(room, board, other, seat)}", strict, other) ?? [];
        }

        if (target.Kind != "token")
            throw new OperationError("互动目标须为门、标记物或棋子");
        var token = RequireInteractionToken(target.Id);
        // 入口和部署点用定义 ID 标识，暗面和不同语言的标记也用同一判定。
        if (token.DefId == "entrance" || token.DefId?.StartsWith("deployment-", StringComparison.Ordinal) == true)
            return [];
        var carry = CarryRule(token);
        var crate = carry is null && CampaignSupply.IsCrate(room.Package, token) && (board.Story is not null || KnowsFace(token));
        var missionInteraction = HasMissionTokenInteraction(token.Id);
        if (companion && (!crate || missionInteraction))
            return [];
        var objective = room.Package.Tokens.Any(definition => definition.Id == token.DefId && definition.Kind == "objective")
            && (KnowsFace(token) || missionInteraction || token.Kind == "objective") || carry is not null;
        if (IsCarriedToken(token.Id) && (!objective || crate))
        {
            // 只有明确允许搬运物资箱的同伴能让英雄领取携带中的箱子。
            if (!crate || !FigureDamage.IsHero(room, board, actor)
                || board.Figures.Find(item => item.Id == board.Interaction.Carriers[token.Id]) is not { } carrier
                || !CanCarrySupplyCrates(carrier))
                return [];
        }
        var kind = crate ? InteractionTargetKind.Crate
            : objective ? InteractionTargetKind.Objective : InteractionTargetKind.Terminal;
        var tokenTarget = new InteractionTarget(target.Id, kind, [new(token.X, token.Y)],
            TokenEndpoint: TableGeometry.TokenEndpoint(room, board, token));
        if (missionInteraction)
        {
            if (crate && SupplyUnavailable(actor) is not null)
                return [];
            if (kind == InteractionTargetKind.Objective && board.Interaction.Carriers.TryGetValue(token.Id, out var carrierId))
            {
                if (carrierId != actor.Id)
                    return [];
                // 标记坐标可能还没跟随本次移动刷新，使用携带者本身作为互动终点。
                return MissionOptions(geometry, actor, target, tokenTarget with
                    { Cells = OccupiedCells(board, actor), TokenEndpoint = MeasureTarget.ForFigure(actor.Id) },
                    MissionInteractions.TokenRef(board, token.Id), InteractWithToken, $"使用{TokenLabel(token)}", strict,
                    asHero: asHero, carried: true) ?? [];
            }
            var result = kind switch
            {
                InteractionTargetKind.Crate => ClaimSupply,
                InteractionTargetKind.Objective => PickUp,
                _ => InteractWithToken
            };
            return MissionOptions(geometry, actor, target, tokenTarget, MissionInteractions.TokenRef(board, token.Id),
                result, $"互动：{TokenLabel(token)}", strict, asHero: asHero)!;
        }
        return LegalOptions(geometry, actor, target, tokenTarget, TokenInteractionRules(actor, token, kind, strict));
    }

    private InteractionCandidate[]? MissionOptions(BoardGeometry geometry, FigureView actor, AttackTarget target,
        InteractionTarget position, string? reference, string result, string label, bool strict,
        FigureView? targetFigure = null, string? closedDoorLabel = null, bool asHero = false, bool carried = false)
    {
        var definitions = (targetFigure is null
            ? MissionInteractions.For(room, board, target.Kind, reference, target.Id)
            : MissionInteractions.ForFigure(room, board, targetFigure)).ToArray();
        if (definitions.Length == 0)
            return null;

        var choices = new List<(InteractionRule Rule, string Label)>();
        var needsAdjacent = false;
        HashSet<string>? outOfRange = null;
        var publicRange = false;
        var nothingToRecover = false;
        var usedThisRound = false;
        foreach (var definition in definitions)
        {
            if (definition.CarriedByActor != carried)
                continue;
            if (definition.CarryLimit is { } limit && (result != PickUp || board.Tokens.Count(t =>
                    t.DefId == definition.Target.DefId && board.Interaction.Carriers.GetValueOrDefault(t.Id) == actor.Id) >= limit))
                continue;
            // 只有明确以公开事件作本轮开关，且其余条件都满足时，才说明用过了。
            if (target.Kind == "token" && definition.When is { Type: "not", Condition: { Type: "event", Timing: "thisRound" } priorEvent } when
                && !StoryEngine.MatchesBoard(room, board, when))
            {
                usedThisRound |= MissionInteractions.Allows(room, board, geometry, actor, position.Cells, definition with { When = null })
                    && room.Package.Scenarios.Single(scene => scene.Id == room.ScenarioId).Script!.Events
                        .Any(item => item.Id == priorEvent.EventId && item.Audience is null or "all");
                continue;
            }
            var normallyAllowed = MissionInteractions.Allows(room, board, geometry, actor, position.Cells, definition);
            if (!normallyAllowed && !MissionInteractions.Allows(room, board, geometry, actor, position.Cells, definition, allowHero: true))
            {
                if (explainTarget && definition.RequireSameSpace && MissionInteractions.Allows(room, board, geometry,
                    actor, position.Cells, definition with { RequireSameSpace = false }))
                    ExplainRange(geometry, actor, position, 0, null);
                continue;
            }
            var ruleId = MissionInteractions.ProgressId(definition.Id);
            var once = definition.OncePerActivation || definition.Check?.OncePerActivation == true;
            var free = false;
            if ((once || definition.FirstFreePerActivation)
                && board.Activation is { Id: { } activationId, FigureId: var figureId } && figureId == actor.Id)
            {
                var used = board.Interaction.ActivationUses.GetValueOrDefault(ActivationUseKey(actor.Id, ruleId)) == activationId;
                if (once && used)
                {
                    if (explainTarget)
                        interactionFailure ??= new("used", SourceLabel: definition.Label);
                    continue;
                }
                free = definition.FirstFreePerActivation && !used;
            }
            if (definition.Check is { } usage && (usage.OncePassed || usage.OncePerTarget)
                && board.Interaction.UsedChecks.GetValueOrDefault(target.Id)?.Contains(ruleId) == true)
                continue;
            // 先排除已经做过的互动，再判断公开的距离，不根据标记正面挑选提示。
            publicRange |= definition.PublicWhileHidden;
            if (definition.RequireAdjacent && !geometry.IsAdjacent(MeasureTarget.ForFigure(actor.Id), position.TokenEndpoint!.Value))
            {
                needsAdjacent = true;
                if (!explainTarget)
                    continue;
                // 点查还要检查检定和费用，但不能把不相邻的做法当作可选。
                (outOfRange ??= []).Add(definition.Id);
            }
            if (definition.RequiresHeldCards && !StoryEngine.HasHeldCards(board, actor.GroupId))
            {
                nothingToRecover = true;
                continue;
            }
            // 只列当前应付的费用。首次免费也在开始互动时记次，检定失败后再试就要付费。
            var movementCost = free ? 0 : definition.MovementPointCost;
            var action = definition.KeepDoorClosed ? InteractWithClosedDoor : result;
            var baseLabel = definition.Label ?? (definition.KeepDoorClosed ? closedDoorLabel! : label);
            var actionLabel = baseLabel;
            // 费用不是一个行动时写进名字。有些内容自己已经写了，不重复写。
            if (movementCost is { } cost && !actionLabel.Contains("移动点", StringComparison.Ordinal))
                actionLabel += cost == 0 ? "（不花行动）" : $"（{cost} 移动点）";
            var rule = new InteractionRule(ruleId, position.Kind, action, target.Id,
                MissionInteractionId: definition.Id, MovementPointCost: movementCost,
                ActorInTargetRegion: definition.ActorRegionId is { } regionId
                    && MissionInteractions.ActorOccupiesRegion(room, board, actor, regionId),
                OncePerActivation: once || free, ActionLabel: baseLabel);
            if (definition.Check is not { } check)
            {
                if (normallyAllowed || asHero)
                    choices.Add((rule, actionLabel));
                continue;
            }
            var unit = Find(room.Package.Units, actor.UnitDefId, unit => unit.Id, "单位");
            var face = FigureRules.CurrentFace(unit, actor.IsWounded);
            // 有些门和标记可选多种属性。逐项检查放行资格，并沿用原规则的检定进度。
            bool CanUseAttribute(string attribute) => FigureRules.CanTestAttribute(face, attribute)
                && (normallyAllowed || asHero || target.Kind != "figure"
                    && EffectRuntime.CanUseHeroInteraction(room, board, actor, attribute));

            var penalty = check.Penalty is { } modifier && board.Figures.Any(figure =>
                figure.Id != actor.Id && MissionInteractions.IsOnBoard(figure)
                && MissionInteractions.Matches(board, room.Package, figure, modifier.Figure)
                && geometry.IsWithin(MeasureTarget.ForFigure(actor.Id), MeasureTarget.ForFigure(figure.Id), modifier.Distance))
                ? modifier.Successes : 0;
            // 每项只算一次，先合并同一掷骰的增减，负值不扣掉之前保留的成功数。
            var adjacent = check.TargetAdjacentModifiers?.Where(item => board.Figures.Any(other =>
                other.Id != actor.Id && MissionInteractions.IsOnBoard(other)
                && MissionInteractions.Matches(board, room.Package, other, item.Figure)
                && (geometry.IsAdjacent(position.TokenEndpoint!.Value, MeasureTarget.ForFigure(other.Id))
                    || item.IncludeSameSpace && OccupiedCells(board, other).Any(position.Cells.Contains))))
                .Sum(item => item.Delta) ?? 0;
            AttributeCheck Test(string attribute, int required) => new(attribute, required, checked(penalty - Math.Min(0, adjacent)),
                !check.OncePerTarget && check.DamagePerSuccess is null && (check.RetainSuccesses ?? true), check.Reveal, check.OncePassed)
            {
                AdjacentBonus = Math.Max(0, adjacent),
                ThreatResponse = check.ThreatResponse,
                StrainBonus = check.StrainBonus,
                SharedProgress = check.SharedProgress,
                OncePerTarget = check.OncePerTarget,
                StrainReroll = check.StrainReroll,
                StrainRerollLimit = check.StrainRerollLimit,
                DamagePerSuccess = check.DamagePerSuccess
            };
            if (check.ByTokenDef is { } cases)
            {
                var token = RequireInteractionToken(target.Id);
                // 候选和待选标题不能通过属性或候选数量泄露暗面。
                var canSeeFace = StoryVisibility.CanSeeTokenFace(board.Story!, token, actor.Owner);
                if (token.DefId is { } defId && cases.TryGetValue(defId, out var test)
                    && CanUseAttribute(test.Attribute)
                    && (canSeeFace || cases.Values.All(item => CanUseAttribute(item.Attribute))))
                    choices.Add((rule with { Check = Test(test.Attribute, test.RequiredSuccesses) }, actionLabel));
                continue;
            }
            var delta = MissionValues.Amount(check.RequiredSuccessesDelta,
                id => EffectRuntime.TrackerValue(board, id));
            var baseRequired = check.RequiredSuccesses.GetValueOrDefault();
            var required = (int)Math.Clamp(baseRequired + delta, baseRequired == 0 ? 0 : 1, int.MaxValue);
            var attributes = check.Attributes!;
            if (explainTarget && (check.CombineAttributes ? !attributes.All(CanUseAttribute) : !attributes.Any(CanUseAttribute)))
                interactionFailure ??= new("check", Attribute: attributes.First(a => !CanUseAttribute(a)), SourceLabel: definition.Label);
            if (check.CombineAttributes)
            {
                if (attributes.All(CanUseAttribute))
                {
                    var combined = string.Join(" + ", attributes);
                    choices.Add((rule with { Check = Test(combined, required) with { CombinedAttributes = attributes } },
                        $"{actionLabel}（{AttributeNames.Display(combined)}检定）"));
                }
                continue;
            }
            foreach (var attribute in attributes.Where(CanUseAttribute))
            {
                choices.Add((rule with { Id = $"{ruleId}:{attribute}", Check = Test(attribute, required), ProgressId = ruleId },
                    $"{actionLabel}（{AttributeNames.Display(attribute)}检定）"));
            }
        }
        if (usedThisRound && choices.Count == 0 && SeesFace(target.Id))
        {
            const string reason = "这一轮已经用过";
            if (strict)
                throw new OperationError(reason);
            if (ExplainActions)
                ExplainInteraction(geometry, actor, target, position, reason);
            return [];
        }
        var options = LegalOptions(geometry, actor, target, position, choices.ToArray(), needsAdjacent, outOfRange);
        if (strict && options.Length == 0 && target.Kind == "token"
            && (needsAdjacent || choices.Count > 0 && !SeesFace(target.Id))
            && (publicRange || SeesFace(target.Id) || RequireInteractionToken(target.Id).PublicKind is not null))
        {
            var extended = !needsAdjacent && CampaignSupply.Bonuses(room, board, actor).Any(item => item.ObjectRange > 1);
            throw new OperationError(extended ? "标记不在互动范围内" : "要走到标记旁边才能互动");
        }
        if (nothingToRecover && choices.Count == 0 && SeesFace(target.Id))
        {
            const string reason = "没有可取回的物品";
            if (strict)
                throw new OperationError(reason);
            if (ExplainActions)
                interactionBlock ??= reason;
        }
        if (strict && choices.Count == 0)
            throw new OperationError("当前棋子不符合互动条件");
        return options;
    }

    private bool KnowsFace(TokenView token) => token.FaceUp
        || (board.Story is null ? TokenFaces.CanSee(room, board, token, seat) : seat == "p1");

    private TokenView RequireInteractionToken(string id) => board.Story is null
        ? Find(board.Tokens, id, token => token.Id, "标记物") : StoryVisibility.RequireToken(board, id, seat);

    private (InteractionRule Rule, string Label)[] TokenInteractionRules(
        FigureView actor, TokenView token, InteractionTargetKind kind, bool strict)
    {
        if (SkirmishControl.Rule(room, board) is { } control && control.TokenDefId == token.DefId)
            return control.BackPoints is not null && !board.ControlFlips.Contains(seat)
                ? [(new(FlipControlToken, kind, FlipControlToken), $"翻面：{token.Label}")] : [];

        if (kind == InteractionTargetKind.Crate && CanCarrySupplyCrates(actor))
            return [(new(PickUp, kind, PickUp), $"拾取{TokenLabel(token)}")];
        if (kind == InteractionTargetKind.Crate && SupplyUnavailable(actor) is { } reason)
        {
            if (strict)
                throw new OperationError(reason);
            return [];
        }
        if (kind == InteractionTargetKind.Crate)
            return [(new(ClaimSupply, kind, ClaimSupply), $"领取{TokenLabel(token)}")];

        if (kind == InteractionTargetKind.Objective)
        {
            if (!IsCarriedToken(token.Id) && CarryUnavailable(actor, token) is { } unavailable)
            {
                if (strict)
                    throw new OperationError(unavailable);
                return [];
            }
            if (!IsCarriedToken(token.Id))
                return [(new(PickUp, kind, PickUp), $"拾取{TokenLabel(token)}")];
            if (strict)
                throw new OperationError("任务标记已被携带");
            return [];
        }

        var known = KnowsFace(token);
        var storyToken = board.Story?.Tokens.GetValueOrDefault(token.Id);
        var definitions = known ? (room.Package.Effects ?? []).Where(effect =>
            effect.Mode == "activated" && effect.Fallback is null && effect.Target is { Kind: "target", Selector: { } selector }
            && (selector == storyToken?.Ref || selector == token.DefId)
            && (effect.Visibility is null or "all" or "owner" || effect.Visibility == seat)
            && ((effect.Source.Kind == "scenario" && effect.Source.Ref == room.ScenarioId) ||
                (effect.Source.Kind == "mission" && effect.Source.Ref == room.MissionId))
            && effect.Operations is [{ Type: "test" }]).ToArray() : [];
        // 规则参考手册第 15、24 页。遭遇战里只能和任务指定的对象互动，终端只看控制权。
        // 任务不响应互动时不列，免得白花一个行动。按任务判断，不逐个标记试，暗面标记不会因此露馅。
        // 没选任务的自由桌和玩家手放的无定义标记不过滤，有什么用由玩家自己定。
        if (definitions.Length == 0 && token.DefId is not null && SkirmishControl.Scenario(room, board) is not null
            && (SkirmishCommandCards.IsTerminal(room, board, token) || !EffectRuntime.MissionRespondsToInteraction(room, board)))
            return [];
        // 战役也一样：剧本没写怎么用的标记不列。
        if (definitions.Length == 0 && token.DefId is not null && board.Story is not null
            && !MissionInteractions.Responds(room, board, token, known, seat!))
        {
            if (strict)
                throw new OperationError("任务没有写这枚标记可以互动");
            return [];
        }
        if (definitions.Length == 0)
            return [(new(InteractWithToken, kind, InteractWithToken), $"互动：{TokenLabel(token)}")];

        var unit = Find(room.Package.Units, actor.UnitDefId, unit => unit.Id, "单位");
        var face = FigureRules.CurrentFace(unit, actor.IsWounded);
        var options = new List<(InteractionRule Rule, string Label)>();
        foreach (var effect in definitions)
        {
            var args = effect.Operations[0].Arguments!;
            // 效果格式也允许上下文引用。互动目前只执行难度为固定整数的检定。
            if (args["difficulty"].ValueKind != JsonValueKind.Number || !args["difficulty"].TryGetInt32(out var difficulty))
                continue;
            var attribute = args["attribute"].GetString()!;
            if (!FigureRules.CanTestAttribute(face, attribute))
            {
                if (explainTarget)
                    interactionFailure ??= new("check", Attribute: attribute, SourceLabel: effect.NameZh ?? effect.Name);
                continue;
            }
            var check = new AttributeCheck(attribute, difficulty);
            var rule = new InteractionRule(effect.Id, kind, InteractWithToken, token.Id, check);
            options.Add((rule, effect.TextZh ?? effect.Text ?? $"检定：{AttributeNames.Display(attribute)}（{TokenLabel(token)}）"));
        }
        if (strict && options.Count == 0)
            throw new OperationError("这枚棋子不能做这项属性检定，换一枚");
        return options.ToArray();
    }

    private InteractionCandidate[] LegalOptions(BoardGeometry geometry, FigureView actor, AttackTarget target,
        InteractionTarget candidate,
        (InteractionRule Rule, string Label)[] choices, bool needsAdjacent = false, HashSet<string>? outOfRange = null)
    {
        var figure = new Figure(actor.Id, actor.Owner, []);
        var range = CampaignSupply.Bonuses(room, board, actor).Select(item => item.ObjectRange).DefaultIfEmpty(1).Max();
        var rules = choices.Select(choice => choice.Rule);
        if (outOfRange is not null)
            rules = rules.Where(r => !outOfRange.Contains(r.MissionInteractionId!));
        var legal = InteractionEngine.LegalInteractions(geometry, figure, [candidate], rules.ToArray(), range);
        if (explainTarget && legal.Count == 0 && choices.Length != 0)
        {
            // 别让玩家为了一个付不起的互动白走。多种做法先找现在能付的那一种。
            var payable = choices.Select(c => new InteractionCandidate(target, c.Rule, c.Label))
                .FirstOrDefault(option => CanSelectInteraction(actor, option));
            if (payable is null)
                interactionFailure = InteractionShortfall(actor, new(target, choices[0].Rule, choices[0].Label));
            else
                ExplainRange(geometry, actor, candidate,
                    outOfRange?.Contains(payable.Rule.MissionInteractionId!) == true ? 1 : range, payable.Rule);
        }
        // 明确要求相邻的互动已在组装选项时跳过，仍要和其他目标一起比较距离。
        if (ExplainActions && legal.Count == 0)
            ExplainInteraction(geometry, actor, target, candidate,
                choices.Length == 0 && !needsAdjacent ? "当前棋子不符合互动条件" : null);
        return choices.Where(choice => legal.Any(option => option.Rule.Id == choice.Rule.Id))
            .Select(choice => new InteractionCandidate(target, choice.Rule, choice.Label)).ToArray();
    }

    private void ResolveInteraction(InteractionSelection selected, bool? payThreat = null)
    {
        var context = InteractionBatch;
        var figure = RequireInteractingFigure(selected.FigureId);
        if (EffectRuntime.InteractionBlocked(room, board, figure, asHero: selected.AsHero) is { } blocked)
            throw new OperationError(blocked);
        var geometry = TableGeometry.For(board, room.Package);
        var candidate = InteractionOptions(geometry, figure, selected.Target, strict: true, selected.AsHero)
            .SingleOrDefault(item => item.Rule.Id == selected.RuleId)
            ?? throw new OperationError("这个互动选项已不可用");
        if (selected.Operation is not null)
            ActionEngine.RequireFigure(board, seat, figure.Id);
        if (selected.Operation is not null && candidate.Rule.MovementPointCost is null
            && !selected.CheckedActionResponse && CanRespondBeforeInteraction(figure, candidate))
        {
            // 先锁定具体目标和规则。响应完成后，从同一互动继续校验并结算。
            var window = BeforeInteractionWindow(figure, selected.Target);
            var data = JsonSerializer.SerializeToElement(new
            {
                window.Seat, window.FigureId, window.Values, Selection = selected
            }, Database.Json);
            if (context.Enqueue(RuleTiming.InteractBefore, $"interact-before:{RoomState.NewId()}", data,
                    BeforeInteractionContinuation))
                return;
        }
        if (selected.CheckedActionResponse && !selected.WaiveAction
            && InteractionCostReason(figure, candidate) is { } unavailable)
        {
            context.Log("interact", $"未执行互动：{unavailable}", seat);
            return;
        }
        var strainBonus = candidate.Rule.Check?.StrainBonus;
        if (selected.PayStrainBonus is null && strainBonus is { } bonus
            && FigureDamage.Endurance(room, board, figure) is { } endurance && bonus.Cost <= endurance - figure.Strain)
        {
            context.Ask(seat, CheckStrainBonusChoice, "检定前要不要受疲劳增加成功数？",
                [new("skip", "跳过"), new("pay", $"受{bonus.Cost}疲劳加{bonus.Successes}成功")],
                CheckStrainBonusChoice, JsonSerializer.SerializeToElement(selected, Database.Json));
            return;
        }
        if (candidate.Rule.Check?.ThreatResponse is { } response)
        {
            var index = board.Trackers.FindIndex(tracker => tracker.Id == ModePreset.Threat && tracker.Value >= response.Cost);
            if (payThreat is null && index >= 0)
            {
                selected = selected with { RollId = RoomState.NewId() };
                context.Ask("p1", CheckThreatChoice, "掷骰前要不要花威胁减少成功数？",
                    [new("skip", "跳过"), new("pay", $"花{response.Cost}威胁减{response.Penalty}成功")],
                    CheckThreatChoice, JsonSerializer.SerializeToElement(selected, Database.Json), resumeSeat: seat,
                    rollId: selected.RollId, figureId: figure.Id);
                return;
            }
            if (payThreat == true)
            {
                if (index < 0)
                    throw new OperationError("没有足够的威胁进行响应");
                var threat = board.Trackers[index];
                var updated = ModePreset.SetTracker(room, board, index, threat.Value - response.Cost, context, "检定响应");
                context.Log(CheckThreatChoice, $"花费 {response.Cost} 威胁，{threat.Value} → {updated.Value}");
                var check = candidate.Rule.Check;
                var penalty = (int)Math.Min(int.MaxValue, (long)check.Penalty + response.Penalty);
                candidate = candidate with { Rule = candidate.Rule with { Check = check with { Penalty = penalty } } };
            }
        }
        ActivationView? action = null;
        if (selected.Continuation is not null)
        {
            if (EffectInteractionCostReason(candidate) is { } reason)
                throw new OperationError(reason);
            if (candidate.Rule.MovementPointCost is { } points)
                board.ActionState = board.ActionState with { MovementPoints = board.ActionState.MovementPoints - points };
        }
        else if (selected.Operation is not null && !selected.WaiveAction)
        {
            if (InteractionCostReason(figure, candidate) is { } reason)
                throw new OperationError(reason);
            if (candidate.Rule.MovementPointCost is { } points)
                board.ActionState = board.ActionState with { MovementPoints = board.ActionState.MovementPoints - points };
            else
                action = board.Activation;
        }

        candidate = candidate with { PaidSuccesses = checked(selected.BonusSuccesses + (candidate.Rule.Check?.AdjacentBonus ?? 0)) };
        if (selected.PayStrainBonus == true && strainBonus is { } paid)
        {
            // 掷骰前才付款。续跑威胁待选时保留决定，之后只扣一次。
            figure = FigureDamage.ChangeStrain(context, figure.Id, StrainMode.Pay, paid.Cost);
            candidate = candidate with { PaidSuccesses = checked(candidate.PaidSuccesses + paid.Successes) };
            context.Log(CheckStrainBonusChoice, $"{GroupDisplay.InSentence(room, board, figure)}承受 {paid.Cost} 点疲劳，检定增加 {paid.Successes} 个成功", seat,
                changes: context.TakeChanges(figure.Id));
        }
        ApplyInteraction(context, figure, selected, candidate, action);
        if (action is not null && candidate.Rule.Check is null)
            ActionEngine.CompleteInteractionAction(context, selected.Operation!, action, selected.Target.Id);
    }

    private void ApplyInteraction(RuleBatchContext context, FigureView figure, InteractionSelection selected,
        InteractionCandidate candidate, ActivationView? action)
    {
        var rule = candidate.Rule;
        var audience = selected.Target.Kind == "token" ? TokenInteractionAudience(selected.Target.Id) : null;

        if (rule.OncePerActivation && board.Activation is { Id: { } activationId, FigureId: var figureId }
            && figureId == figure.Id)
            board.Interaction.ActivationUses[ActivationUseKey(figure.Id, rule.ProgressId ?? rule.Id)] = activationId;

        int? testSuccesses = null;
        if (rule.Check is { } check)
        {
            if (check.Reveal is "before" or "beforePublic")
            {
                context.Story!.RevealInteractionToken(selected.Target.Id, seat, publicly: check.Reveal == "beforePublic");
                audience = TokenInteractionAudience(selected.Target.Id);
            }
            var result = RollInteractionCheck(context, figure, selected, candidate, check, action);
            if (result is null)
                return;
            if (!result.Passed)
                return;
            testSuccesses = result.TotalSuccesses;
            if (check.Reveal == "passed")
            {
                context.Story!.RevealInteractionToken(selected.Target.Id, seat, publicly: true);
                audience = TokenInteractionAudience(selected.Target.Id);
            }
        }
        ApplyInteractionEffect(context, figure, selected, candidate, testSuccesses, audience);
    }

    private void ApplyInteractionEffect(RuleBatchContext context, FigureView figure, InteractionSelection selected,
        InteractionCandidate candidate, int? testSuccesses, string? audience)
    {
        var tokenRef = selected.Target.Kind == "token" ? board.Story?.Tokens.GetValueOrDefault(selected.Target.Id)?.Ref : null;
        var door = selected.Target.Kind == "door"
            ? DoorObjects.Find(board, DoorObjects.Groups(room, board), selected.Target.Id) : null;
        var cells = door is not null ? DoorObjects.Cells(board, door)
            : selected.Target.Kind == "token" && board.Tokens.Find(item => item.Id == selected.Target.Id) is { } targetToken
                ? [new Cell(targetToken.X, targetToken.Y)] : [];
        if (selected.Target.Kind == "token" && context.Story is { } story)
            story.TokenInteractionId = candidate.Rule.MissionInteractionId;
        if (candidate.Rule.ResultActionId == InteractWithClosedDoor)
        {
            context.Story!.RecordDoorInteraction(door!.Id, figure, seat);
            context.Log("interact", $"{GroupDisplay.InSentence(room, board, figure)}与 {DoorLabel.ForLog(room, board, door)} 互动",
                changes: [new("interact", DoorId: door.Id, SourceFigureId: figure.Id)]);
        }
        else if (candidate.Rule.ResultActionId == OpenDoor)
        {
            context.Story?.RecordDoorInteraction(door!.Id, figure, seat);
            DoorObjects.Open(board, door!);
            context.Story?.AfterOperation(room.Board, seat);
            context.Log("interact", $"打开{DoorLabel.ForLog(room, board, door!)}",
                changes: [new("interact", DoorId: door!.Id, SourceFigureId: figure.Id),
                    new("door.open", DoorId: door.Id, SourceFigureId: figure.Id)]);
        }
        else if (candidate.Rule.ResultActionId == FlipControlToken)
        {
            var token = RequireInteractionToken(selected.Target.Id);
            if (!board.ControlFlips.Add(seat))
                throw new OperationError("本轮已翻过计分标记");
            board.Tokens[board.Tokens.IndexOf(token)] = token with { FaceUp = !token.FaceUp };
            context.Log("interact", $"{GroupDisplay.InSentence(room, board, figure)}翻转了{token.Label}",
                changes: [new("interact", TokenId: token.Id, SourceFigureId: figure.Id)]);
        }
        else if (candidate.Rule.ResultActionId == ClaimSupply)
        {
            StartSupplyClaim(context, figure, selected.Target.Id,
                InteractionWindow(context, figure.Id, selected.Target, cells, audience, tokenRef, testSuccesses, candidate.Rule.MissionInteractionId),
                selected.Continuation);
            return;
        }
        else if (candidate.Rule.ResultActionId == PickUp)
            ApplyTokenPickup(figure, RequireInteractionToken(selected.Target.Id));
        else if (candidate.Rule.ResultActionId == InteractWithRegion)
        {
            var region = MissionInteractions.Region(room, board, selected.Target.Id)
                ?? throw new OperationError("互动区域已不可用");
            cells = RegionCells(region);
            context.Log("interact", $"{GroupDisplay.InSentence(room, board, figure)}与 {region.NameZh ?? region.Name} 互动");
        }
        else if (candidate.Rule.ResultActionId == InteractWithFigure)
        {
            var other = board.Figures.Find(item => item.Id == selected.Target.Id)!;
            context.Story?.InteractWithFigure(other.Id, figure, seat);
            var figureAudience = FigureDamage.Audience(board, other.Id);
            context.Log("interact", $"{GroupDisplay.InSentence(room, board, figure, figureAudience)}与{GroupDisplay.InSentence(room, board, other, figureAudience)}互动", figureAudience,
                changes: [new("interact", other.Id, SourceFigureId: figure.Id)]);
            if (candidate.Rule.Check?.DamagePerSuccess is { } perSuccess && testSuccesses is > 0)
            {
                var amount = (int)Math.Min((long)perSuccess * testSuccesses.Value, int.MaxValue);
                var damage = FigureDamage.SufferedDamage(board, other, room.Package, amount, fromInteractionCheck: true);
                if (damage > 0)
                {
                    context.Log("interact.damage", $"{GroupDisplay.InSentence(room, board, other)}受到 {damage} 点检定伤害", figureAudience,
                        changes: [new("damage", other.Id, Amount: damage, SourceFigureId: figure.Id)]);
                    FigureDamage.ApplyDamage(context, other.Id, damage, figureAudience, fromInteractionCheck: true, reported: true);
                }
            }
        }
        else
        {
            var token = RequireInteractionToken(selected.Target.Id);
            var text = context.Story?.Interact(token.Id, figure.Id, seat) ?? $"{GroupDisplay.InSentence(room, board, figure)}与 {TokenLabel(token)} 互动";
            context.Log("interact", text, audience,
                changes: [new("interact", TokenId: token.Id, SourceFigureId: figure.Id)]);
        }

        var hookStart = context.AppendedHookIndex;
        EnqueueInteractionAfter(context, figure.Id, selected.Target, cells, audience, tokenRef, testSuccesses,
            candidate.Rule.MissionInteractionId);
        if (selected.Continuation is { } continuation)
            context.ContinueAfterAppendedHooks(hookStart, EffectRuntime.MovementContinuationId,
                JsonSerializer.SerializeToElement(continuation, Database.Json));
    }

    private static void EnqueueInteractionAfter(RuleBatchContext context, string figureId, AttackTarget target,
        Cell[] cells, string? audience, string? tokenRef = null, int? testSuccesses = null, string? ruleId = null) =>
        EffectRuntime.Enqueue(context, RuleTiming.InteractAfter, $"interact:{context.Sequence}",
            InteractionWindow(context, figureId, target, cells, audience, tokenRef, testSuccesses, ruleId));

    private static EffectWindow InteractionWindow(RuleBatchContext context, string figureId, AttackTarget target,
        Cell[] cells, string? audience, string? tokenRef = null, int? testSuccesses = null, string? ruleId = null) => new(context.Seat, figureId,
            Values: EffectRuntime.Fields(("interact.target", target.Id), ("interact.targetKind", target.Kind),
                ("interact.origin", EffectRuntime.CellRefs(cells)), ("interact.audience", audience),
                ("interact.targetRef", tokenRef), ("interact.testSuccesses", testSuccesses), ("interact.ruleId", ruleId)));

    private static string ActivationUseKey(string figureId, string ruleId) =>
        $"{figureId.Length}:{figureId}{ruleId}";

    private sealed record DropSelection(string FigureId, string[] TokenIds, Cell[] Cells);
    internal sealed record DefeatedCarrier(string FigureId, Cell[]? Cells = null, Cell? TokenDropOrigin = null);

    private bool IsCarriedToken(string tokenId) => board.Interaction.Carriers.ContainsKey(tokenId);

    // 看不到正面时只有公开允许拾取的暗面标记才套用规则，免得从能不能拾取反推出正面。
    private SkirmishCarryRule? CarryRule(TokenView token) => KnowsFace(token) || token.Kind == "objective"
        ? SkirmishCarry.Rule(room, board, token.DefId) : null;

    private string? CarryUnavailable(FigureView actor, TokenView token) => CarryRule(token) is not { } rule ? null
        : !rule.Interact ? "这种标记不能通过互动拾取"
        : SkirmishCarry.AcrossImpassable(room, board, rule, actor, token) ? "隔着不可通行的边或角，不算与这枚标记相邻"
        : SkirmishCarry.Unavailable(board, rule, actor, token);

    private bool CanCarrySupplyCrates(FigureView actor) =>
        EffectRuntime.CanCarrySupplyCrates(room, board, actor);

    private string PickUpToken()
    {
        var figure = RequireInteractingFigure(input.Text("figureId"));
        var token = RequireInteractionToken(input.Text("tokenId"));
        var crate = CarryRule(token) is null && CampaignSupply.IsCrate(room.Package, token);
        if (SkirmishControl.Rule(room, board) is { } control && control.TokenDefId == token.DefId)
            throw new OperationError("计分标记不能拾取");
        if (CarryUnavailable(figure, token) is { } unavailable)
            throw new OperationError(unavailable);
        if (!crate && board.Groups.Find(g => g.Id == figure.GroupId)?.IsCompanion == true)
            throw new OperationError("同伴不能拾取任务标记");
        if (crate ? !CanCarrySupplyCrates(figure)
            : token.Health is not null && CarryRule(token) is null && !room.Package.Tokens.Any(def => def.Id == token.DefId && def.Kind == "objective"))
            throw new OperationError("这不是可携带的任务标记");

        var target = new AttackTarget("token", token.Id);
        if (crate || HasMissionTokenInteraction(token.Id))
        {
            var candidates = InteractionOptions(figure, [target], strict: true)
                .Where(candidate => candidate.Rule.ResultActionId == PickUp).ToArray();
            return StartInteractionOptions(figure, candidates, targetCount: 1);
        }

        var geometry = TableGeometry.For(board, room.Package);
        var rule = new InteractionRule(PickUp, InteractionTargetKind.Objective, PickUp);
        var legal = LegalOptions(geometry, figure, target, new(token.Id, InteractionTargetKind.Objective,
            [new(token.X, token.Y)], TokenEndpoint: TableGeometry.TokenEndpoint(room, board, token)), [(rule, "")]).Length != 0;
        if (!legal)
            throw new OperationError("棋子不在任务标记的互动范围内");
        var tokenRef = board.Story?.Tokens.GetValueOrDefault(token.Id)?.Ref;
        ApplyTokenPickup(figure, token);
        EnqueueInteractionAfter(InteractionBatch, figure.Id, target, [new(token.X, token.Y)], TokenInteractionAudience(token.Id), tokenRef);
        return "拾取任务标记";
    }

    private void ApplyTokenPickup(FigureView figure, TokenView token)
    {
        var state = WithCarrier(board, token);
        var pickedUp = ObjectiveTokenEngine.PickUp(state, figure.Id, new(figure.X!.Value, figure.Y!.Value),
            figureCanCarry: true, withinInteractionRange: true);
        if (!pickedUp.IsLegal)
            throw new OperationError(pickedUp.Reason!);
        ChangeTokenCarrier(board, token, pickedUp.Token!);
        var context = InteractionBatch;
        var audience = TokenInteractionAudience(token.Id);
        var text = context.Story?.Interact(token.Id, figure.Id, seat, pickup: true)
            ?? $"{GroupDisplay.InSentence(room, board, figure)}拾取 {TokenLabel(token)}";
        context.Log(PickUp, text, audience,
            changes: [new("interact", TokenId: token.Id, SourceFigureId: figure.Id)]);
        SkirmishCarry.LoseMovement(context, figure, token);
    }

    private string DropToken()
    {
        var figure = RequireInteractingFigure(input.Text("figureId"));
        var token = RequireInteractionToken(input.Text("tokenId"));
        if (board.Interaction.Carriers.GetValueOrDefault(token.Id) != figure.Id)
            throw new OperationError("该棋子没有携带任务标记");
        if (!room.Package.Tokens.Any(def => def.Id == token.DefId && def.AllowVoluntaryDrop == true))
            throw new OperationError("该任务标记不能主动放下");
        var cells = OccupiedCells(board, figure);
        var x = input.OptionalInt("x");
        var y = input.OptionalInt("y");
        if ((x is null) != (y is null))
            throw new OperationError("请同时填写放置格的横纵坐标");
        if (x is { } left && y is { } top)
        {
            var cell = new Cell(left, top);
            if (!cells.Contains(cell))
                throw new OperationError("请选择携带者占据的一格");
            cells = [cell];
        }
        DropOrAsk(InteractionBatch, figure.Id, figure.Owner, [token.Id], cells);
        return "放下任务标记";
    }

    internal static Cell[] OccupiedCells(BoardState board, FigureView figure)
    {
        if (figure.X is not { } x || figure.Y is not { } y)
            return [];
        return (from row in Enumerable.Range(y, figure.H)
                from column in Enumerable.Range(x, figure.W)
                where PackageValidation.IsPlayableCell(board.Map, column, row)
                select new Cell(column, row)).ToArray();
    }

    private static void OnFigureDefeated(RuleBatchContext context, RuleTrigger trigger)
    {
        var data = trigger.Data?.Deserialize<DefeatedCarrier>(Database.Json);
        if (data is null)
            return;
        var ids = CarriedTokens(context.Board, data.FigureId);
        if (ids.Length == 0)
            return;
        var original = context.Room.Board.Figures.Find(figure => figure.Id == data.FigureId);
        var figure = context.Board.Figures.Find(figure => figure.Id == data.FigureId) ?? original;
        if (figure is null)
            return;

        // 同一批次可能先移动再击败。优先用击败事件保存的坐标和棋子尺寸。
        var cells = data.Cells is { Length: > 0 } ? data.Cells
            : data.TokenDropOrigin is { } origin
                ? OccupiedCells(context.Board, figure with { X = origin.X, Y = origin.Y })
                : original is not null ? OccupiedCells(context.Room.Board, original) : [];
        if (cells.Length > 0)
            DropOrAsk(context, data.FigureId, figure.Owner, ids, cells);
    }

    internal static string[] CarriedTokens(BoardState board, string figureId) =>
        board.Interaction.Carriers.Where(item => item.Value == figureId).Select(item => item.Key).ToArray();

    internal static void QueueDamageDrop(RuleBatchContext context, FigureView figure, int damage)
    {
        if (damage == 0)
            return;
        var carried = CarriedTokens(context.Board, figure.Id);
        if (carried.Length == 0)
            return;
        var definitions = context.Room.Package.Tokens.Where(def =>
            def.DropOnDamage is { } threshold && damage >= threshold).Select(def => def.Id).ToHashSet();
        var ids = context.Board.Tokens.Where(token => carried.Contains(token.Id) &&
            token.DefId is { } id && definitions.Contains(id)).Select(token => token.Id).ToArray();
        if (ids.Length == 0 || OccupiedCells(context.Board, figure) is not { Length: > 0 } cells)
            return;

        QueueDrop(context, figure.Id, ids, cells);
    }

    internal static void QueueCarriedDrop(RuleBatchContext context, FigureView figure, string[] ids) =>
        QueueDrop(context, figure.Id, ids, OccupiedCells(context.Board, figure));

    // 用当时的占格。后续效果或击败可能挪走棋子。
    private static void QueueDrop(RuleBatchContext context, string figureId, string[] ids, Cell[] cells) =>
        context.EnqueueContinuation(DamageDropContinuation,
            JsonSerializer.SerializeToElement(new DropSelection(figureId, ids, cells), Database.Json));

    internal static void ResolveDamageDrop(RuleBatchContext context, RuleTrigger trigger)
    {
        var drop = trigger.Data!.Value.Deserialize<DropSelection>(Database.Json)!;
        var ids = drop.TokenIds.Where(id => context.Board.Interaction.Carriers.GetValueOrDefault(id) == drop.FigureId)
            .ToArray();
        if (ids.Length > 0)
        {
            var carrier = context.Board.Figures.Single(figure => figure.Id == drop.FigureId);
            DropOrAsk(context, carrier.Id, carrier.Owner, ids, drop.Cells);
        }
    }

    private static void DropOrAsk(RuleBatchContext context, string figureId, string owner, string[] ids, Cell[] cells)
    {
        if (cells.Length == 1)
        {
            DropCarried(context, figureId, ids, cells[0]);
            return;
        }

        var options = cells.Select((cell, index) => new ChoiceOptionView(
            index.ToString(System.Globalization.CultureInfo.InvariantCulture), CellLabel.For(cell.X, cell.Y)) { Cell = cell }).ToArray();
        var choosingSeat = context.Board.Story is { } story && ids.All(id => !StoryVisibility.CanSeeToken(story, id, owner))
            ? "p1" : owner;
        context.Ask(choosingSeat, DropChoice, "任务标记掉在哪格？", options, DropChoice,
            JsonSerializer.SerializeToElement(new DropSelection(figureId, ids, cells), Database.Json),
            hideOptionCount: context.Board.Story is { } state && ids.Any(id => !StoryVisibility.CanSeeToken(state, id, null)));
    }

    private static void ResolveDropChoice(RuleBatchContext context, string option, JsonElement? data)
    {
        var selection = data!.Value.Deserialize<DropSelection>(Database.Json)!;
        DropCarried(context, selection.FigureId, selection.TokenIds,
            selection.Cells[int.Parse(option, System.Globalization.CultureInfo.InvariantCulture)]);
    }

    private static void DropCarried(RuleBatchContext context, string figureId, string[] ids, Cell cell)
    {
        var board = context.Board;
        foreach (var id in ids)
        {
            var token = board.Tokens.Find(item => item.Id == id);
            if (token is null || board.Interaction.Carriers.GetValueOrDefault(id) != figureId)
                continue;
            var dropped = ObjectiveTokenEngine.DropOnWoundOrDefeat(WithCarrier(board, token), figureId, cell);
            ChangeTokenCarrier(board, token, dropped);
            var storyToken = board.Story?.Tokens.GetValueOrDefault(id);
            if (storyToken?.DropAudience is { } audienceOnDrop)
            {
                storyToken = storyToken with { Audience = audienceOnDrop, DropAudience = null };
                board.Story!.Tokens[id] = storyToken;
            }
            var audience = storyToken?.Audience;
            var label = TokenFaces.PublicLabel(context.Room, board, token);
            context.Log("token.drop", $"{label} 落地{LogLocation.To(context.Room, board, cell.X, cell.Y, "，位于")}", audience);
        }
    }

    internal static void FollowObjectiveTokens(BoardState board)
    {
        foreach (var (tokenId, figureId) in board.Interaction.Carriers.ToArray())
        {
            var token = board.Tokens.Find(item => item.Id == tokenId);
            if (token is null)
            {
                board.Interaction.Carriers.Remove(tokenId);
                board.Interaction.RetainedSuccesses.Remove(tokenId);
                board.Interaction.UsedChecks.Remove(tokenId);
                continue;
            }
            var figure = board.Figures.Find(item => item.Id == figureId);
            if (figure is { X: { } x, Y: { } y, Defeated: false })
            {
                var state = WithCarrier(board, token);
                var followed = ObjectiveTokenEngine.FollowCarrier(state, figureId, new(x, y));
                if (followed != state)
                    ChangeTokenCarrier(board, token, followed);
            }
        }
    }

    internal static ObjectiveTokenState WithCarrier(BoardState board, TokenView token) =>
        new(token.Id, new(token.X, token.Y), board.Interaction.Carriers.GetValueOrDefault(token.Id));

    internal static void ChangeTokenCarrier(BoardState board, TokenView token, ObjectiveTokenState state)
    {
        board.Tokens[board.Tokens.IndexOf(token)] = token with { X = state.Cell.X, Y = state.Cell.Y };
        if (state.CarrierFigureId is { } figureId)
            board.Interaction.Carriers[token.Id] = figureId;
        else
            board.Interaction.Carriers.Remove(token.Id);
    }

    private string? SupplyUnavailable(FigureView actor)
    {
        if (seat != "p2" || board.Groups.Find(group => group.Id == actor.GroupId)?.HeroId is null)
            return "选场上哪名英雄？";
        return board.Zones.Find(zone => zone.Id == CampaignSupply.ZoneId) switch
        {
            null => "此任务未配置补给牌堆",
            { Cards.Count: 0 } => "补给牌已抽完",
            _ => null
        };
    }

    private sealed record SupplyClaim(string Seat, string FigureId, string TokenId, string Key, EffectWindow After,
        EffectContinuation? Continuation = null);

    private void StartSupplyClaim(RuleBatchContext context, FigureView figure, string tokenId, EffectWindow after,
        EffectContinuation? continuation = null)
    {
        var key = $"supply:{context.Sequence}:{tokenId}";
        var claim = new SupplyClaim(seat, figure.Id, tokenId, key, after, continuation);
        var window = new EffectWindow(seat, figure.Id, Values: EffectRuntime.Fields(("interact.figure", figure.Id)));
        if (context.Enqueue(RuleTiming.BeforeSupplyDraw, key, JsonSerializer.SerializeToElement(window, Database.Json)))
            context.EnqueueContinuation(SupplyClaimContinuation, JsonSerializer.SerializeToElement(claim, Database.Json));
        else
            FinishSupplyClaim(context, claim);
    }

    private void FinishSupplyClaim(RuleBatchContext context, SupplyClaim claim)
    {
        var outputs = EffectRuntime.TakeOutputs(context, claim.Key);
        if (board.Tokens.Find(token => token.Id == claim.TokenId) is not { } crate)
            return;
        var story = context.Story ?? throw new OperationError("当前没有战役任务");
        var discardCrate = outputs.Any(output => output.Type == "discardSupplyCrate");
        var replacement = outputs.FirstOrDefault(output => output.Type == "replaceSupplyDraw");
        var selectedCardId = replacement is null ? null : replacement.Arguments["cardId"].GetString();
        var card = story.ClaimSupplyCrate(crate.Id, claim.FigureId, seat, discardCrate, selectedCardId);
        context.MarkTokenRemovalRecorded(crate.Id);
        var figure = board.Figures.Single(item => item.Id == claim.FigureId);
        var action = discardCrate ? "弃置物资箱并抽取补给牌" : "领取物资箱";
        context.Log(ClaimSupply, $"{GroupDisplay.InSentence(room, board, figure)}{action}，获得「{CampaignSupply.Name(room, card)}」",
            changes: [new("interact", TokenId: crate.Id, SourceFigureId: figure.Id),
                new("token.remove", TokenId: crate.Id, SourceFigureId: figure.Id)]);
        context.RecordSupply(crate.Id, figure.Id, card);
        if (selectedCardId is not null)
            context.ShuffleCards(board.Zones.Single(z => z.Id == CampaignSupply.ZoneId), Stories.StoryVisibility.Only(seat));
        var hookStart = context.AppendedHookIndex;
        var window = new EffectWindow(seat, figure.Id, card.Id, Values: EffectRuntime.Fields(("interact.figure", figure.Id)));
        if (!context.Enqueue(RuleTiming.SupplyDraw, claim.Key, JsonSerializer.SerializeToElement(window, Database.Json), FinishSupplyDraw))
            context.FinishSupply(card.Id);
        EffectRuntime.Enqueue(context, RuleTiming.InteractAfter, $"interact:{context.Sequence}", claim.After);
        if (claim.Continuation is { } continuation)
            context.ContinueAfterAppendedHooks(hookStart, EffectRuntime.MovementContinuationId,
                JsonSerializer.SerializeToElement(continuation, Database.Json));
    }

    private string? TokenInteractionAudience(string id)
    {
        var token = RequireInteractionToken(id);
        if (SkirmishControl.Rule(room, board) is { } control && control.TokenDefId == token.DefId)
            return null;
        return token.FaceUp ? board.Story?.Tokens.GetValueOrDefault(id)?.Audience : seat;
    }

    private InteractionCheckResult? RollInteractionCheck(RuleBatchContext context, FigureView figure,
        InteractionSelection selected, InteractionCandidate candidate, AttributeCheck check, ActivationView? action)
    {
        var unit = Find(room.Package.Units, figure.UnitDefId, unit => unit.Id, "单位");
        var face = FigureRules.CurrentFace(unit, figure.IsWounded);
        var attributes = check.CombinedAttributes ?? [check.Attribute];
        var hasDice = attributes.All(attribute => face.Attributes?.ContainsKey(attribute) == true);
        var automatic = hasDice ? null : face.FixedAttributeSuccesses;
        RollDie[] dice = [];
        string? seedText = null;
        if (automatic is null)
        {
            if (!hasDice)
                throw new OperationError("当前单位面没有该属性的检定骰池");
            var pool = attributes.SelectMany(attribute => InteractionEngine.DicePool(unit, figure.IsWounded, attribute)).ToArray();
            CheckDiceCount(pool.Length);
            var seed = context.IsPreview ? new byte[32] : ReplayRandom.RollSeed();
            seedText = Convert.ToHexStringLower(seed);
            dice = pool.Select((id, index) => CastAttackDie(id, "test", seed, index)).ToArray();
        }
        var ledgerId = check.SharedProgress ? SharedCheckLedger : candidate.Target.Id;
        var progressId = candidate.Rule.ProgressId ?? candidate.Rule.Id;
        var priorRetained = check.RetainSuccesses
            ? board.Interaction.RetainedSuccesses.GetValueOrDefault(ledgerId)?.GetValueOrDefault(progressId) ?? 0
            : 0;
        var result = EvaluateInteractionCheck(candidate, dice, priorRetained, automatic);
        var rerollCost = check.StrainReroll.GetValueOrDefault();
        var canReroll = rerollCost > 0
            && FigureDamage.Endurance(room, board, figure) is { } endurance
            && rerollCost <= endurance - figure.Strain;

        var id = selected.RollId ?? RoomState.NewId();
        var seq = room.PendingBatch is null ? room.Seq + 1 : room.Seq;
        board.RecordRoll(new(id, seq, seat, "test", check.Attribute, figure.Id, null, null, dice,
            new(0, 0, 0, 0, 0, 0, 0, []), null, false)
        {
            Target = candidate.Target,
            TargetLabel = candidate.Region?.Label,
            TargetAudience = seat,
            // 选骰期间种子留在批次内部，避免提前公开后续骰面。
            Seed = null,
            Test = new(candidate.Rule.Id, check.RequiredSuccesses, result.RolledSuccesses, result.TotalSuccesses,
                result.RetainedSuccesses, result.Passed)
            {
                Penalty = check.Penalty, AutomaticSuccesses = automatic, PriorRetained = priorRetained,
                SuccessModifier = candidate.PaidSuccesses, Operation = selected.Operation
            }
        }, context);

        var trigger = new InteractionTestTrigger(seat, figure.Id, id, selected, candidate, priorRetained, automatic,
            seedText, canReroll ? rerollCost : 0, action, ApplyConditions: true);
        var queued = context.Enqueue(RuleTiming.TestBeforeRoll, id, JsonSerializer.SerializeToElement(trigger, Database.Json));
        if (!queued)
        {
            // 旧的无规则批次只提供基础互动，直接完成检定。
            var seed = ApplyTestDicePool(context, id, seedText, id, applyConditions: true);
            ApplyInteractionTestResult(context, trigger with { Seed = seed }, id);
            return null;
        }
        // 普通互动从操作入口直接发起时没有外层规则循环，立即跑完检定流水线。
        // 已在规则队列中时由外层 Drain 继续处理，避免重入队列。
        if (!context.IsDraining)
            context.Drain();
        return null;
    }

    private const string InteractionTestRollHook = "test.pipeline.roll";
    private const string InteractionTestResolveHook = "test.pipeline.resolve";

    internal static bool IsInteractionTestHook(string effectId) =>
        effectId is "test.pipeline.beforeRoll" or InteractionTestRollHook or InteractionTestResolveHook;

    private static InteractionTestTrigger ResumeInteractionTest(RuleBatchContext context, RuleTrigger trigger)
    {
        var state = trigger.Data?.Deserialize<InteractionTestTrigger>(Database.Json)
            ?? throw new OperationError("检定窗口数据无效");
        // 对方可以在检定窗口里作出响应，检定和后续互动仍按检定方执行。
        context.ResumeAs(state.Seat);
        return state;
    }

    private static void ContinueInteractionTest(RuleBatchContext context, RuleTrigger trigger, string nextTiming)
    {
        var state = ResumeInteractionTest(context, trigger);
        var actions = new BoardActions(context.Room, context.Board, context.Seat, default, context);
        actions.ApplyWindowRerolls(context, state.AttackId, state.Seed, trigger.Key, "test");
        if (state.RerollCost > 0 && state.Seed is not null && context.Board.Rolls.Find(item => item.Id == state.AttackId) is { Dice.Length: > 0 } roll
            && FigureDamage.Endurance(context.Room, context.Board, FigureDamage.RequireFigure(context.Board, state.FigureId)) is { } endurance
            && state.RerollCost <= endurance - FigureDamage.RequireFigure(context.Board, state.FigureId).Strain)
        {
            var reroll = new InteractionReroll(state.Selection, state.Candidate, state.AttackId, state.Seed,
                state.RerollCost, state.PriorRetained, state.Action);
            var diceCount = state.Candidate.Rule.Check!.StrainRerollLimit is { } limit
                ? $"最多 {limit} 颗骰" : "任意数量的骰";
            context.Ask(state.Seat ?? context.Seat, CheckStrainRerollChoice,
                $"要不要受{state.RerollCost}疲劳重掷{diceCount}？",
                [new("skip", "不重掷"), new("pay", $"受{state.RerollCost}疲劳重掷")],
                CheckStrainRerollChoice, JsonSerializer.SerializeToElement(reroll, Database.Json), resumeSeat: state.Seat,
                rollId: state.AttackId);
            return;
        }
        context.Enqueue(nextTiming, trigger.Key, trigger.Data);
    }

    private static void ContinueInteractionBeforeRoll(RuleBatchContext context, RuleTrigger trigger)
    {
        var state = ResumeInteractionTest(context, trigger);
        var actions = new BoardActions(context.Room, context.Board, context.Seat, default, context);
        var seed = actions.ApplyTestDicePool(context, state.AttackId, state.Seed, trigger.Key, state.ApplyConditions,
            replaceAttribute: state.Candidate.Rule.Check?.CombinedAttributes is not { Length: > 1 });
        state = state with { Seed = seed };
        context.Enqueue(RuleTiming.TestRoll, trigger.Key, JsonSerializer.SerializeToElement(state, Database.Json));
    }

    private static void FinishInteractionTest(RuleBatchContext context, RuleTrigger trigger)
    {
        var state = ResumeInteractionTest(context, trigger);
        var actions = new BoardActions(context.Room, context.Board, context.Seat, default, context);
        actions.ApplyInteractionTestResult(context, state, trigger.Key);
    }

    internal void ApplyWindowRerolls(RuleBatchContext context, string rollId, string? seedText, string triggerKey,
        string pool)
    {
        var outputs = context.EffectOutputs.Where(output => output.TriggerKey == triggerKey && output.Type == "rerollDie").ToArray();
        context.EffectOutputs.RemoveAll(outputs.Contains);
        if (outputs.Length == 0)
            return;
        var index = board.Rolls.FindIndex(roll => roll.Id == rollId);
        if (index < 0 || seedText is null)
            return;
        var seed = Convert.FromHexString(seedText);
        var roll = board.Rolls[index];
        var dice = roll.Dice.ToArray();
        var draw = dice.Length + dice.Count(die => die.Rerolled);
        foreach (var output in outputs)
        {
            var args = output.Arguments;
            if (args["pool"].GetString() != pool)
                continue;
            var count = args.GetValueOrDefault("count").TryGetInt32(out var value) ? value : 1;
            var selector = args.GetValueOrDefault("selector");
            var wanted = selector.ValueKind == JsonValueKind.String ? selector.GetString() : null;
            var candidates = RerollCandidates(roll with { Dice = dice }, pool, wanted);
            if (args.TryGetValue("index", out var choice))
                candidates = candidates.Where(candidate => candidate.Index == choice.GetInt32()).ToArray();
            foreach (var (die, dieIndex) in candidates.Take(count))
            {
                dice[dieIndex] = CastAttackDie(die.DieId, pool, seed, draw++) with { Rerolled = true };
            }
        }
        board.Rolls[index] = roll with { Dice = dice };
        var rerolled = Enumerable.Range(0, dice.Length).Where(i => dice[i].Rerolled && !roll.Dice[i].Rerolled).ToArray();
        OfferRerollResponse(context, roll, roll.Seat, rerolled);
    }

    internal string? ApplyTestDicePool(RuleBatchContext context, string rollId, string? seedText, string triggerKey,
        bool applyConditions, bool replaceAttribute = true)
    {
        var outputs = context.EffectOutputs.Where(output => output.TriggerKey == triggerKey
            && output.Type is "addDie" or "replaceTestAttribute").ToArray();
        context.EffectOutputs.RemoveAll(outputs.Contains);
        var index = board.Rolls.FindIndex(roll => roll.Id == rollId);
        if (index < 0)
            return seedText;
        var roll = board.Rolls[index];
        var replacement = outputs.FirstOrDefault(output => output.Type == "replaceTestAttribute");
        if (replaceAttribute && roll.AttackerFigureId is { } tester
            && replacement?.Arguments.GetValueOrDefault("attribute").GetString() is { } attribute
            && attribute != roll.Label)
        {
            var figure = FigureDamage.RequireFigure(board, tester);
            var face = FigureRules.CurrentFace(ActionEngine.Unit(room, figure), figure.IsWounded);
            if (face.Attributes?.GetValueOrDefault(attribute) is { } pool)
            {
                context.PreviewCheck?.Sources.AddRange(Enumerable.Repeat(replacement.Source?.For(seat)?.Label, pool.Length));
                CheckDiceCount(pool.Length);
                var replacementSeed = seedText is not null ? Convert.FromHexString(seedText)
                    : context.IsPreview ? new byte[32] : ReplayRandom.RollSeed();
                seedText ??= Convert.ToHexStringLower(replacementSeed);
                roll = roll with
                {
                    Label = attribute,
                    Dice = pool.Select((die, draw) => CastAttackDie(die, "test", replacementSeed, draw)).ToArray(),
                    Test = roll.Test! with { AutomaticSuccesses = null }
                };
            }
            else if (face.FixedAttributeSuccesses is { } automatic)
                roll = roll with { Label = attribute, Dice = [], Test = roll.Test! with { AutomaticSuccesses = automatic } };
        }
        // 旧的待选已用过状态。新的检定在响应结束后才把状态纳入骰池。
        var conditions = applyConditions && roll.Test?.AutomaticSuccesses is null && roll.AttackerFigureId is { } figureId
            ? FigureConditionHooks.CaptureRoll(context, figureId, ConditionRollRole.Test) : null;
        var conditionDice = conditions?.Modifier.AddedDice ?? [];
        if (conditions is not null)
            FigureConditionHooks.ResolveRoll(context, roll.AttackerFigureId!, conditions, roll.TargetAudience);
        var addedDice = outputs.Where(output => output.Type == "addDie").ToArray();
        if (conditionDice.Length == 0 && addedDice.Length == 0)
        {
            board.Rolls[index] = roll;
            return seedText;
        }
        var seed = seedText is not null ? Convert.FromHexString(seedText)
            : context.IsPreview ? new byte[32] : ReplayRandom.RollSeed();
        seedText ??= Convert.ToHexStringLower(seed);
        var dice = roll.Dice.ToList();
        var draw = dice.Count + dice.Count(die => die.Rerolled);
        if (conditionDice.Length > 0)
            CheckDiceCount(checked(dice.Count + conditionDice.Length));
        if (context.PreviewCheck is { } preview)
        {
            while (preview.Sources.Count < dice.Count)
                preview.Sources.Add(null);
            preview.Sources.AddRange(Enumerable.Repeat("专注", conditionDice.Length));
        }
        foreach (var die in conditionDice)
            dice.Add(CastAttackDie(die, "test", seed, draw++));
        foreach (var output in addedDice)
        {
            var args = output.Arguments;
            if (args.GetValueOrDefault("pool").GetString() != "test")
                continue;
            var count = args.GetValueOrDefault("count").TryGetInt32(out var value) ? value : 1;
            var die = args.GetValueOrDefault("die").GetString();
            if (die is null)
                continue;
            CheckDiceCount(checked(dice.Count + count));
            context.PreviewCheck?.Sources.AddRange(Enumerable.Repeat(output.Source?.For(seat)?.Label ?? "检定效果", count));
            for (var i = 0; i < count; i++)
                dice.Add(CastAttackDie(die, "test", seed, draw++));
        }
        board.Rolls[index] = roll with { Dice = dice.ToArray() };
        return seedText;
    }

    internal ChoiceOptionView[] WindowRerollOptions(string rollId, string pool, string? selector)
    {
        var roll = board.Rolls.Single(item => item.Id == rollId);
        return RerollCandidates(roll, pool, selector)
            .Select(item => Option(item.Index, $"第 {item.Index + 1} 颗，{DiceText([item.Die], showResult: true)}") with { DieIndex = item.Index }).ToArray();
    }

    internal static int TakeTestSuccessModifiers(RuleBatchContext context, string triggerKey)
    {
        var modifiers = 0;
        foreach (var output in context.EffectOutputs.Where(output => output.TriggerKey == triggerKey && output.Type == "modifyRoll"
            && output.Arguments.GetValueOrDefault("field").GetString() is "successes" or "surge"))
        {
            if (!output.Arguments.GetValueOrDefault("delta").TryGetInt32(out var amount))
                continue;
            modifiers = checked(modifiers + amount);
            context.PreviewCheck?.Modifiers.Add(new(amount, output.Source?.For(context.Seat)?.Label));
        }
        context.EffectOutputs.RemoveAll(output => output.TriggerKey == triggerKey && output.Type == "modifyRoll");
        return modifiers;
    }

    private void ApplyInteractionTestResult(RuleBatchContext context, InteractionTestTrigger state, string triggerKey)
    {
        var index = board.Rolls.FindIndex(roll => roll.Id == state.AttackId);
        if (index < 0)
            return;
        var roll = board.Rolls[index];
        var modifiers = TakeTestSuccessModifiers(context, triggerKey);
        var result = EvaluateInteractionCheck(state.Candidate, roll.Dice, state.PriorRetained, roll.Test!.AutomaticSuccesses, modifiers);
        var test = roll.Test! with
        {
            Rolled = result.RolledSuccesses,
            Total = result.TotalSuccesses,
            Retained = result.RetainedSuccesses,
            PriorRetained = state.PriorRetained,
            SuccessModifier = checked(state.Candidate.PaidSuccesses + modifiers),
            Passed = result.Passed
        };
        board.Rolls[index] = roll with { Test = test, Applied = true, Seed = state.Seed };
        if (context.PreviewCheck is { } preview)
        {
            preview.Finished = true;
            return;
        }
        var figure = FigureDamage.RequireFigure(board, state.Selection.FigureId);
        CommitInteractionCheck(context, figure, state.Candidate, result, test, roll.Label!, roll.Id);
        if (state.Candidate.Rule.ResultActionId == ReduceEntryCost)
        {
            // 零成功也用掉本次机会，只记录所有重掷和修正完成后的结果。
            board.ActionState = board.ActionState with
            {
                EntryDiscounts = new(board.ActionState.EntryDiscounts ?? []) { [state.Candidate.Rule.Id] = result.TotalSuccesses }
            };
            return;
        }
        if (state.Selection.Target.Kind == "token")
            context.Story?.RecordTokenCheck(state.Selection.Target.Id, figure.Id, seat, result.Passed);
        if (result.Passed)
        {
            var audience = state.Selection.Target.Kind == "token" ? TokenInteractionAudience(state.Selection.Target.Id) : null;
            if (state.Candidate.Rule.Check?.Reveal == "passed")
            {
                context.Story!.RevealInteractionToken(state.Selection.Target.Id, seat, publicly: true);
                audience = TokenInteractionAudience(state.Selection.Target.Id);
            }
            ApplyInteractionEffect(context, figure, state.Selection, state.Candidate, result.TotalSuccesses, audience);
        }
        if (state.Action is not null)
            ActionEngine.CompleteInteractionAction(context, state.Selection.Operation!, state.Action, state.Selection.Target.Id);
    }

    private static void ResolveInteractionStrainReroll(RuleBatchContext context, string option, JsonElement? data)
    {
        var state = data!.Value.Deserialize<InteractionReroll>(Database.Json)!;
        var actions = new BoardActions(context.Room, context.Board, context.Seat, default, context);
        if (option == "skip")
        {
            actions.ResumeInteractionCheck(state);
            return;
        }

        var figure = FigureDamage.ChangeStrain(context, state.Selection.FigureId, StrainMode.Pay, state.Cost);
        context.Log(CheckStrainRerollChoice, $"{GroupDisplay.InSentence(context.Room, context.Board, figure)}承受 {state.Cost} 点疲劳以重掷检定骰",
            changes: context.TakeChanges(figure.Id));
        actions.AskInteractionDieReroll(state);
    }

    private static void ResolveInteractionDieReroll(RuleBatchContext context, string option, JsonElement? data)
    {
        var state = data!.Value.Deserialize<InteractionReroll>(Database.Json)!;
        var actions = new BoardActions(context.Room, context.Board, context.Seat, default, context);
        if (option == "finish")
        {
            actions.ResumeInteractionCheck(state);
            return;
        }

        if (!int.TryParse(option, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var index))
            throw new OperationError("检定重掷选项无效");
        actions.RerollInteractionDie(state, index);
    }

    private void AskInteractionDieReroll(InteractionReroll state)
    {
        var roll = board.Rolls.Single(item => item.Id == state.RollId);
        var options = roll.Dice.Select((die, index) => (die, index))
            .Where(item => !item.die.Rerolled)
            .Select(item => new ChoiceOptionView(item.index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                $"重掷第 {item.index + 1} 颗骰") { DieIndex = item.index })
            .Append(new("finish", "结束重掷"))
            .ToArray();
        InteractionBatch.Ask(seat, CheckRerollDieChoice, "哪颗检定骰还要重掷？只能选没重掷过的",
            options, CheckRerollDieChoice, JsonSerializer.SerializeToElement(state, Database.Json),
            resumeSeat: seat, rollId: state.RollId);
    }

    private void RerollInteractionDie(InteractionReroll state, int index)
    {
        var rollIndex = board.Rolls.FindIndex(item => item.Id == state.RollId);
        if (rollIndex < 0 || index < 0 || index >= board.Rolls[rollIndex].Dice.Length)
            throw new OperationError("检定骰已不可重掷");
        var roll = board.Rolls[rollIndex];
        var die = roll.Dice[index];
        if (die.Rerolled)
            throw new OperationError("这颗检定骰已重掷");
        var dice = (RollDie[])roll.Dice.Clone();
        var draw = dice.Length + dice.Count(candidate => candidate.Rerolled);
        dice[index] = CastAttackDie(die.DieId, die.Pool, Convert.FromHexString(state.Seed), draw) with { Rerolled = true };
        var test = roll.Test!;
        var result = EvaluateInteractionCheck(state.Candidate, dice, state.PriorRetained, test.AutomaticSuccesses);
        board.Rolls[rollIndex] = roll with
        {
            Dice = dice,
            Test = test with
            {
                Rolled = result.RolledSuccesses,
                Total = result.TotalSuccesses,
                Retained = result.RetainedSuccesses,
                Passed = result.Passed
            }
        };
        InteractionBatch.Log(CheckRerollDieChoice,
            $"重掷检定的第 {index + 1} 颗骰", seat);
        // 其他效果已重掷的骰仍不可选，但不占这次付费的次数。
        state = state with { RerollsUsed = state.RerollsUsed + 1 };
        if (state.Candidate.Rule.Check!.StrainRerollLimit is { } limit && state.RerollsUsed >= limit)
            ResumeInteractionCheck(state);
        else
            AskInteractionDieReroll(state);
    }

    private InteractionCheckResult EvaluateInteractionCheck(InteractionCandidate candidate, RollDie[] dice,
        int priorRetained, int? automatic, int successModifier = 0)
    {
        var check = candidate.Rule.Check!;
        var pool = dice.Select(die => die.DieId).ToArray();
        var result = InteractionEngine.ResolveCheck(pool, dice, room.Package.Dice.ToDictionary(die => die.Id),
            check.RequiredSuccesses, candidate.Rule.ResultActionId, priorRetained, check.Penalty, automatic ?? 0,
            checked(candidate.PaidSuccesses + successModifier));
        return check.RetainSuccesses ? result : result with { RetainedSuccesses = 0 };
    }

    // 多格物件共用同一互动规则的进度。实际目标仍用于骰卡、移除和单目标限次。
    private const string SharedCheckLedger = "mission:shared";

    private void CommitInteractionCheck(RuleBatchContext context, FigureView figure, InteractionCandidate candidate,
        InteractionCheckResult result, InteractionTestView test, string attribute, string rollId)
    {
        var check = candidate.Rule.Check!;
        var ledger = board.Interaction.RetainedSuccesses;
        var targetId = candidate.Target.Id;
        var progressId = candidate.Rule.ProgressId ?? candidate.Rule.Id;
        var ledgerId = check.SharedProgress ? SharedCheckLedger : targetId;
        var retainedByRule = ledger.GetValueOrDefault(ledgerId) ?? new Dictionary<string, int>();
        if (result.RetainedSuccesses > 0)
        {
            retainedByRule[progressId] = result.RetainedSuccesses;
            ledger[ledgerId] = retainedByRule;
        }
        else if (retainedByRule.Remove(progressId) && retainedByRule.Count == 0)
            ledger.Remove(ledgerId);
        if (check.OncePerTarget || (check.OncePassed && result.Passed))
        {
            if (!board.Interaction.UsedChecks.TryGetValue(targetId, out var used))
                board.Interaction.UsedChecks[targetId] = used = [];
            used.Add(progressId);
        }
        var outcome = result.Passed ? "成功" : result.RetainedSuccesses > 0
            ? $"部分成功，保留 {result.RetainedSuccesses} 点" : "失败";
        var adjustment = check.Penalty > 0 ? $"，本次扣 {check.Penalty} 点" : "";
        var successes = test.AutomaticSuccesses is { } count ? $"自动取得 {count} 点" : $"掷出 {result.RolledSuccesses} 点";
        context.Log("interact.test", $"{GroupDisplay.InSentence(room, board, figure)}检定「{AttributeNames.Display(attribute)}」{successes}{adjustment}，累计 {result.TotalSuccesses}/{check.RequiredSuccesses}，{outcome}", seat,
            kind: "check.result", rollId: rollId,
            summary: BattleReport.Check(GroupDisplay.InSentence(room, board, figure), AttributeNames.Display(attribute), test));
    }

    private void ResumeInteractionCheck(InteractionReroll state)
    {
        var context = InteractionBatch;
        var rollIndex = board.Rolls.FindIndex(item => item.Id == state.RollId);
        var roll = board.Rolls[rollIndex];
        var automatic = roll.Test!.AutomaticSuccesses;
        var result = EvaluateInteractionCheck(state.Candidate, roll.Dice, state.PriorRetained, automatic);
        var view = roll.Test! with
        {
            Rolled = result.RolledSuccesses, Total = result.TotalSuccesses,
            Retained = result.RetainedSuccesses, Passed = result.Passed
        };
        board.Rolls[rollIndex] = roll with { Test = view, Applied = false, Seed = state.Seed };
        var trigger = new InteractionTestTrigger(seat, state.Selection.FigureId, state.RollId,
            state.Selection, state.Candidate, state.PriorRetained, automatic, state.Seed, 0, state.Action);
        if (!context.Enqueue(RuleTiming.TestResolve, state.RollId, JsonSerializer.SerializeToElement(trigger, Database.Json)))
            ApplyInteractionTestResult(context, trigger, state.RollId);
        if (!context.IsDraining)
            context.Drain();
    }
}
