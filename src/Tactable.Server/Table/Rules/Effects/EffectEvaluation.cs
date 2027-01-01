using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed record EffectTarget(string Id, string Label, string Kind, string? Owner, MeasureTarget Point,
    string[] Tags, FigureView? Figure = null, Cell[]? Cells = null, string? TokenDefId = null, string? UnitDefId = null);

internal sealed partial class EffectExecution
{
    // 默认数个数，也可以把每枚棋子的单体费用加起来比。
    private int Measured(TargetSpec spec, string? measure)
    {
        var targets = Candidates(spec, limit: false);
        return measure is null ? targets.Length
            : targets.Sum(target => EffectRuntime.FigureCost(rules.Room, Board, target.Figure!) ?? 0);
    }

    internal bool Matches(ConditionExpr? expression)
    {
        if (expression is null)
            return true;
        if (expression.Seat is { } seat && seat != Seat)
            return false;
        return expression.Type switch
        {
            "all" => expression.All!.All(Matches),
            "any" => expression.Any!.Any(Matches),
            "not" => !Matches(expression.Not),
            "hasTargets" => Candidates(expression.Target!, limit: false).Length >= (expression.Target!.MinCount ?? 1),
            "canAttack" => CanAttack(expression),
            "canInteract" => CanInteract(expression.Ref!),
            "hasInteractionCandidate" => Reference(expression.Ref!) is { } actorId
                && new BoardActions(rules.Room, Board, Seat, default, rules)
                    .HasEffectInteractionCandidate(actorId, expression.AsHero == true),
            "markerCount" => MarkerCountMatches(expression),
            "compare" => Compare(ComparisonOperand(expression.Ref), expression.Operator!, ComparisonValue(expression.Value!.Value)),
            "counter" or "storyVariable" => Compare(Value(expression.Ref), expression.Operator!, expression.Value!.Value),
            "tag" => HasTag(expression.Ref, expression.Tag!),
            "sharedTag" => SharesTag(expression.Ref, expression.OtherRef),
            "phase" => expression.Phase == (Board.Story?.ResultId is not null ? "ended" : Board.Phase),
            "round" => Board.Round == expression.Round,
            "distance" => IsNear(expression.Ref, expression.Distance!.Value),
            "lineOfSight" => SightTo(expression.Ref) is { } sight && sight == expression.LineOfSight,
            "figureState" => FigureHasState(expression.Ref, expression.State!),
            "canDiscardCondition" => FindTarget(Reference(expression.Ref))?.Figure is { } holder
                && holder.Conditions.Contains(expression.State!)
                && !FigureConditionHooks.Retained(Board, rules.Room.Package, holder, expression.State!),
            "cardState" => CardHasState(expression.Ref, expression.State!),
            "missionEvent" when expression.Scope == "round" =>
                Board.Story?.LastTriggered.GetValueOrDefault(expression.Ref!, -1) == Board.Round,
            "missionEvent" => Board.Story?.Events.Any(item => item.Id == expression.Ref) == true,
            "actionHistory" => HasActionHistory(expression),
            "activationMovement" => HasActivationMovement(expression),
            "firstActivation" => IsFirstActivation(expression.Scope!),
            "deploymentZone" => IsInDeploymentZone(expression),
            "moreTargets" => Measured(expression.Target!, expression.Measure) > Measured(expression.Than!, expression.Measure),
            "selectedZone" => SelectedZone(expression.Value!.Value.GetString()!),
            "poolToken" => PoolShows(expression.Ref!, expression.Value!.Value.GetString()!),
            "sourceControlsToken" => SourceControlsToken(expression.Ref!),
            "regionControlled" => ControlRegions()
                    .FirstOrDefault(region => region.Id == expression.Ref) is { } region
                && TableGeometry.RegionController(rules.Room, Board, region) == expression.Value!.Value.GetString() switch
                {
                    "owner" => Seat,
                    "opponent" => EffectRuntime.Opponent(Seat),
                    var fixedSeat => fixedSeat
                },
            _ => false
        };
    }

    private bool IsInDeploymentZone(ConditionExpr expression)
    {
        var id = Reference(expression.Ref) ?? DefaultTarget ?? Source.FigureId;
        var figure = Board.Figures.Find(item => item.Id == id && EffectRuntime.InPlay(item));
        var scenario = rules.Room.Package.Scenarios.FirstOrDefault(item => item.Id == rules.Room.ScenarioId);
        if (figure is null || scenario is null)
            return false;

        var zoneSeat = expression.ZoneOwner == "opponent" ? EffectRuntime.Opponent(figure.Owner) : figure.Owner;
        return SkirmishControl.InZone(scenario, Board, figure, zoneSeat);
    }

    private bool CanAttack(ConditionExpr expression)
    {
        var targetId = expression.TargetRef is null ? null : Reference(expression.TargetRef);
        return (expression.TargetRef is null || targetId is not null)
            && CanAttack(Reference(expression.Ref), targetId, expression.ControlAttacker == true);
    }

    private bool CanAttack(string? attackerId, string? targetId, bool controlAttacker = false)
    {
        // 攻击候选本身会发现被动规则、视线和供骰能力，避免候选检查再次发起攻击预检。
        if (state.Trigger.Timing is RuleTiming.AttackTargetCheck or RuleTiming.AttackTargeting or RuleTiming.VisibilityCheck
            // 已在正式待选里选中反击时，副本须复核这一个选项。内层新建的候选仍禁止递归预检。
            || rules.IsPreview && state.Trigger.Timing is (RuleTiming.AttackBeforeDeclare or RuleTiming.AttackDeclare or RuleTiming.AttackDicePool)
                && !(state.Trigger.Timing == RuleTiming.AttackDeclare && state.Selections.ContainsKey("choose"))
            || Board.Figures.Find(figure => figure.Id == attackerId) is not { IsIncapacitated: false } attacker
            || FigureConditionHooks.AttackBlocked(rules.Room.Package, rules.Board, attacker) is not null)
            return false;

        var attackSeat = AttackControllerSeat(attacker, controlAttacker);
        var target = targetId is null ? null : new AttackTarget("figure", targetId);
        return new BoardActions(rules.Room, Board, attackSeat, default).AttackOptions(attacker, target).Targets.Length > 0;
    }

    private bool HasActionHistory(ConditionExpr expression)
    {
        var activation = Board.Activation;
        if (activation is null)
            return false;
        var figureId = Reference("source.figure") ?? Source.FigureId ?? state.Window.FigureId ?? activation.FigureId;
        var figure = Board.Figures.Find(item => item.Id == figureId);
        var groupId = figure?.GroupId ?? activation.GroupId;
        var actions = Board.Effects.ActionHistory.Where(item => item.Round == Board.Round && item.ScopeMatches(
            expression.Scope!, Seat, groupId, figureId));
        if (expression.Action is { } kind)
            actions = actions.Where(item => item.Kind == kind);
        if (expression.TargetRef is { } targetReference)
        {
            var targetId = Reference(targetReference) ?? targetReference;
            actions = actions.Where(item => item.TargetId == targetId);
        }
        return actions.Any();
    }

    private bool HasActivationMovement(ConditionExpr expression)
    {
        var activation = Board.Activation;
        var figureId = Reference("source.figure") ?? Source.FigureId ?? state.Window.FigureId;
        if (activation?.FigureId is null || activation.FigureId != figureId)
            return false;
        return expression.State == "leftStartingSpace"
            ? Board.ActionState.LeftStartingSpace
            : !Board.ActionState.LeftStartingSpace;
    }

    private bool IsFirstActivation(string scope)
    {
        var activation = Board.Activation;
        if (activation?.Id is not { } activationId)
            return false;
        var current = Board.Effects.Activations.Find(item => item.Round == Board.Round && item.ActivationId == activationId);
        if (current is null)
            return false;
        return !Board.Effects.Activations.Any(item => item.Round == Board.Round
            && item.ActivationId != activationId
            && item.ScopeMatches(scope, current));
    }

    private JsonElement ComparisonValue(JsonElement value) => value.ValueKind == JsonValueKind.Object
        ? ComparisonOperand(EffectRuntime.Text(EffectRuntime.Field(value, "ref"))) : value;

    private JsonElement ComparisonOperand(string? key)
    {
        // 出牌门槛和判胜都看总分。支付选项、费用与实际转移仍读已得分。
        if (state.Trigger.Timing == RuleTiming.CommandCardPlay && key is "vp-p1" or "vp-p2")
            return JsonSerializer.SerializeToElement(SkirmishBonusPoints.Score(Board, key[3..]));
        return Value(key);
    }

    internal static bool Compare(JsonElement actual, string comparison, JsonElement expected)
    {
        if (actual.ValueKind == JsonValueKind.Undefined || expected.ValueKind == JsonValueKind.Undefined)
            return false;
        if (comparison == "in")
            return expected.ValueKind == JsonValueKind.Array && expected.EnumerateArray().Any(item => Compare(actual, "eq", item));
        if (comparison is "eq" or "neq")
            return JsonElement.DeepEquals(actual, expected) == (comparison == "eq");
        if (actual.ValueKind != JsonValueKind.Number || !actual.TryGetInt64(out var left) ||
            expected.ValueKind != JsonValueKind.Number || !expected.TryGetInt64(out var right))
            return false;
        return comparison switch
        {
            "gt" => left > right, "gte" => left >= right,
            "lt" => left < right, "lte" => left <= right, _ => false
        };
    }

    private bool HasTag(string? reference, string tag)
    {
        if (reference == "attack.weapon")
            return Value("attack.weapon.traits") is { ValueKind: JsonValueKind.Array } traits
                && traits.EnumerateArray().Any(item => EffectRuntime.Text(item) == tag);

        var id = Reference(reference) ?? Source.FigureId;
        if (FindTarget(id) is { } target)
            return target.Tags.Contains(tag);

        if (state.Trigger.Timing == RuleTiming.DeployCost && id == Reference("deploy.figure")
            && Board.Figures.Find(item => item.Id == id && StoryVisibility.CanSeeFigure(Board, item.Id, Seat)) is { } placing)
            return EffectRuntime.FigureTags(rules.Room, Board, placing).Contains(tag);

        // 被击败的棋子已离开普通候选，击败窗口仍可检查它的单位特性。
        return state.Trigger.Timing == RuleTiming.FigureDefeated && id == Reference("defeat.figure")
            && Board.Figures.Find(item => item.Id == id && StoryVisibility.CanSeeGroup(Board, item.GroupId, Seat)) is { } figure
            && EffectRuntime.FigureTags(rules.Room, Board, figure).Contains(tag);
    }

    private bool SharesTag(string? reference, string? otherReference)
    {
        string[] Tags(string? key) => key == "revealedGroup"
            && state.Values.TryGetValue("revealedGroup.unitDefId", out var value)
            && EffectRuntime.Text(value) is { } unitId
                ? UnitTags(unitId) : FindTarget(Reference(key))?.Tags ?? [];

        return Tags(reference).Intersect(Tags(otherReference)).Any();
    }

    private bool FigureHasState(string? reference, string status)
    {
        var id = Reference(reference) ?? Source.FigureId ?? state.Window.FigureId;
        var figure = Board.Figures.Find(item => item.Id == id && StoryVisibility.CanSeeGroup(Board, item.GroupId, Seat));
        return figure is not null && (status switch
        {
            "defeated" => figure.Defeated,
            "deployed" or "inPlay" => EffectRuntime.InPlay(figure),
            "healthy" => !figure.IsWounded && !figure.Defeated,
            "damaged" => figure.Damage > 0,
            _ => figure.Flags.GetValueOrDefault(status) || figure.Conditions.Contains(status)
        });
    }

    private bool CardHasState(string? reference, string status)
    {
        var id = CardReference(reference);
        foreach (var zone in Board.Zones)
        {
            var card = zone.Cards.Find(item => item.Id == id && CanSeeCard(zone, item));
            if (card is not null)
                return status == zone.Kind || (status switch
                {
                    "exhausted" => card.Exhausted,
                    "ready" => !card.Exhausted && !card.Disabled && !Board.Interaction.ExhaustedCardIds.Contains(card.Id),
                    "faceUp" => card.FaceUp, "disabled" => card.Disabled, _ => false
                });
        }
        return false;
    }

    private BoardGeometry Geometry(FigureView? actor) => TableGeometry.For(Board, rules.Room.Package, actor);
    private string? DefaultTarget => state.Steps.FirstOrDefault()?.DefaultTarget;
    private EffectTarget? Anchor(string? reference) => FindTarget(Reference(reference) ?? Source.FigureId ?? state.Window.FigureId);
    private EffectTarget? DistanceTarget(string? reference) => FindTarget(Reference(reference) ?? Reference("attack.target"));

    private int? TestTeamDistance(EffectTarget from, EffectTarget to) =>
        state.Window.TestTeam is { } team && from.Figure is not null && to.Figure is not null
        && team.Contains(from.Id) && team.Contains(to.Id) ? (from.Id == to.Id ? 0 : 1) : null;

    private bool IsNear(string? reference, int spaces) => Anchor(null) is { } from && DistanceTarget(reference) is { } to
        && (TestTeamDistance(from, to) is { } team ? team <= spaces
            : Geometry(from.Figure).IsWithin(from.Point, to.Point, spaces));

    private bool? SightTo(string? reference) => Anchor(null) is { } from && DistanceTarget(reference) is { } to
        ? HasSight(Geometry(from.Figure), from, to, ignoreFigures: false) : null;

    private string TargetChoiceLabel(EffectTarget item, string chooser) => item.Kind switch
    {
        "figure" or "hero" when item.Figure is { } figure => GroupDisplay.InSentence(rules.Room, Board, figure, chooser),
        "token" => TokenFaces.ChoiceLabel(Board, chooser, item.Id, item.Label, twoSidedRoom: rules.Room),
        "damageable" => TokenFaces.ChoiceLabel(Board, chooser, item.Id, item.Label),
        _ => item.Label
    };

    private ChoiceOptionView TargetOption(EffectTarget item) => TargetOption(item, Seat);

    private ChoiceOptionView TargetOption(EffectTarget item, string chooser) =>
        new(item.Id, TargetChoiceLabel(item, chooser))
        {
            Cell = item.Figure is { X: { } x, Y: { } y } ? new(x, y)
                : item.Kind == "space" ? item.Point.Cell
                : item.Kind is "token" or "damageable" && !Board.Interaction.Carriers.ContainsKey(item.Id)
                    && (Board.Story is null || StoryVisibility.CanSeeToken(Board.Story, item.Id, chooser))
                    && Board.Tokens.Find(token => token.Id == item.Id) is { } marker ? new(marker.X, marker.Y) : null
        };

    private EffectTarget? Target(string key = "target", Func<EffectTarget, bool>? legal = null, string? prompt = null,
        bool optional = false, string skipLabel = "跳过")
    {
        var spec = TargetSpecFor(key);
        var candidates = TargetCandidates(spec, legal);
        if (spec is null)
            return candidates.SingleOrDefault();
        if (spec.Kind == "random" && candidates.Length > 1)
        {
            if (rules.IsPreview)
                throw new OperationError("费用窗口需要随机选择目标");
            if (!state.Selections.TryGetValue(key, out var id))
                state.Selections[key] = id = candidates[rules.Room.Next(Board, "target", candidates.Length)].Id;
            return candidates.FirstOrDefault(item => item.Id == id);
        }
        var privateRange = MayIncludePrivateTargets(spec);
        var automaticLabel = spec.Kind == "playerChoice" && !optional && PublicEffectStarted
            && !privateRange && candidates is [var only]
            && key is not ("destination" or "occupiedTarget" or "attackTarget")
            && !(key == "target" && Step.Operation.Type is "extraAttack" or "replaceAttackTarget" or "cleave")
            ? PublicTargetLabel(only) : null;
        // 同一步可能因后续待选再次进入，只记录第一次选定的目标。
        if (automaticLabel is not null && !state.Selections.ContainsKey(key))
        {
            state.HasAutomaticTarget = true;
            state.Details.Add($"选择了「{automaticLabel}」。");
        }
        var selected = Pick(key, candidates.Select(item => item.Kind == "token"
            ? new ChoiceOptionView(item.Id, $"{TargetChoiceLabel(item, Seat)} {CellLabel.For(item.Point.Cell.X, item.Point.Cell.Y)}")
                { Cell = item.Point.Cell }
            : TargetOption(item)).ToArray(),
            prompt ?? (spec.ObjectKind == "space" ? "请选择效果目标位置" : "请选择效果目标"),
            always: spec.Kind == "playerChoice" && automaticLabel is null, optional: optional,
            hideOptionCount: privateRange, skipLabel: skipLabel);
        return candidates.FirstOrDefault(item => item.Id == selected);
    }

    // 按规则判断。若临时查有没有暗标记才决定是否停下，对方就能据此推断暗标记。
    private static bool MayIncludePrivateTargets(TargetSpec spec) =>
        spec.ObjectKind is "token" or "damageable" || spec.NearToken is not null
        || spec.NearFigure?.NearToken is not null
        || spec.DeploymentState is "army" or "all" or "open" or "reserve";

    // 战报按公共视角命名，不复用回答席选项中的序号。格子和门的名称只取自地图。
    private string? PublicTargetLabel(EffectTarget target) => target.Kind switch
    {
        "figure" or "hero" when target.Figure is { } figure && StoryVisibility.CanSeeGroup(Board, figure.GroupId, null)
            && StoryVisibility.CanSeeFigure(Board, figure.Id, null) => GroupDisplay.InSentence(rules.Room, Board, figure),
        "space" or "door" => target.Label,
        "deploymentGroup" when StoryVisibility.CanSeeGroup(Board, target.Id, null)
            && Board.Groups.Find(group => group.Id == target.Id) is { } group
            && Board.Figures.Any(figure => figure.GroupId == target.Id && EffectRuntime.InPlay(figure))
            => GroupDisplay.Group(Board, group),
        _ => null
    };

    private TargetSpec? TargetSpecFor(string key) =>
        Read<TargetSpec>(key) ?? Step.TargetOverride ?? (Step.DefaultTarget is null ? Definition.Target : null);

    private EffectTarget[] TargetCandidates(TargetSpec? spec, Func<EffectTarget, bool>? legal = null)
    {
        if (spec is not null)
            return Candidates(spec, limit: false, targetable: true, legal: legal);
        return FindTarget(Step.DefaultTarget) is { } target && target.Figure?.IsIncapacitated != true
            && CanTarget(target) && legal?.Invoke(target) != false ? [target] : [];
    }

    private bool CanTarget(EffectTarget target) => target.Figure is null
        || FigureRules.CanBeTargeted(Board, target.Figure)
        // Mission-authored effects may implement explicit neutral-figure rules such as evacuation.
        || Source.Definition.Source.Kind is "scenario" or "mission" or "storybook";

    internal bool MatchesAttackScope(TargetSpec scope, FigureView[] participants) =>
        Candidates(scope, limit: false).Any(target => target.Figure is not null
            && participants.Any(figure => figure.Id == target.Id));

    internal bool MatchesFigureScope(TargetSpec scope, string figureId) =>
        Candidates(scope, limit: false).Any(target => target.Figure is not null && target.Id == figureId);

    private bool MatchesMapCells(TargetSpec spec, FigureView? figure)
    {
        if (spec.Exterior is null && !spec.OnCommandTile)
            return true;
        if (figure is null || !EffectRuntime.InPlay(figure))
            return false;
        // 大型棋子占据底座覆盖的每一格。未处于室外要求整块底座都在室内。
        var footprint = MovementFootprint.Of(figure);
        if (spec.Exterior is { } exterior && exterior != footprint.Cells().Any(point =>
            Board.Map.InteriorCells?.Any(cell => cell[0] == point.X && cell[1] == point.Y) != true))
            return false;
        return !spec.OnCommandTile || Source.CommandTile is { } tile
            && Board.Map.TileCells?.GetValueOrDefault(tile) is { } cells
            && footprint.Cells().Any(point => cells.Any(cell => cell[0] == point.X && cell[1] == point.Y));
    }

    private EffectTarget[] Candidates(TargetSpec spec, bool limit, EffectTarget? contextTarget = null,
        EffectTarget? spatialAnchor = null, string? excludedCandidateId = null, bool targetable = false,
        Func<EffectTarget, bool>? legal = null)
    {
        if (spec.SurgeDeployment is not null && (!InSurgeDeploymentWindow || Seat != "p1"))
            return [];

        string[]? attacked = null;
        if (spec.AttackedByThisActivation is { } attacker)
        {
            if (Board.Activation?.FigureId is not { } active || Reference(attacker) != active ||
                Board.ActionState.AttackedFigureIds is not { } recorded)
                return [];
            attacked = recorded;
        }

        string? groupId = null;
        if (spec.SameGroupAs is { } groupReference)
        {
            // 击败事件仍可用已离场棋子查组，部署组待选也可直接提供组编号。
            var id = Reference(groupReference);
            groupId = Board.Figures.Find(figure => figure.Id == id)?.GroupId
                ?? Board.Groups.Find(group => group.Id == id)?.Id;
            if (groupId is null || !StoryVisibility.CanSeeGroup(Board, groupId, Seat))
                return [];
        }

        int? maximumCost = null;
        if (spec.MaxDeploymentCostOf is { } costGroupRef)
        {
            var costGroupId = Reference(costGroupRef);
            if (costGroupId is null || !StoryVisibility.CanSeeGroup(Board, costGroupId, Seat)
                || GroupCost(costGroupId) is not { } cost)
                return [];
            maximumCost = cost;
        }

        var maximumFigureCost = spec.MaxFigureCost.ValueKind == JsonValueKind.Undefined
            ? (long?)null : NumberValue(spec.MaxFigureCost, 0);
        var minimumFigureCost = spec.MinFigureCost.ValueKind == JsonValueKind.Undefined
            ? (long?)null : NumberValue(spec.MinFigureCost, 0);
        spec = WithAttachmentRange(rules.Room, Board, Source, spec);

        var needsGeometry = spec.Kind is "adjacent" or "range" || spec.Range.HasValue
            || spec.MinRange.HasValue || spec.LineOfSight.HasValue || spec.Nearest || spec.AcrossWall == true;
        var anchor = needsGeometry ? spatialAnchor ?? SpatialAnchor(spec.Anchor) : null;
        if (needsGeometry && anchor is null)
            return [];
        var sightDestination = spec.LineOfSightTo is null ? null : SpatialAnchor(spec.LineOfSightTo);
        if (spec.LineOfSightTo is not null && sightDestination is not
            ({ Point.FigureId: not null } or { Kind: "space" or "token" or "door" or "damageable" }))
            return [];
        // 一张图有几百格。按格筛附近棋子时，棋子只筛一次，再逐格量距离。
        var nearbyFigures = spec is { ObjectKind: "space", NearFigure: { } around }
            ? Candidates(around with { Kind = "all", Range = null }, limit: false) : null;
        var geometry = needsGeometry || spec.NearToken is not null || nearbyFigures is not null ? Geometry(anchor?.Figure) : null;
        var nearbyTokens = spec.NearToken is { DefIds: { } tokenIds }
            ? SpatialObjects("token").Where(token => token.TokenDefId is { } id && tokenIds.Contains(id)).ToArray()
            : [];
        var region = spec.Kind == "region" ? ControlRegions().FirstOrDefault(item => item.Id == spec.Selector) : null;
        var relation = spec.Relation ?? (spec.Kind is "self" or "ally" or "enemy" ? spec.Kind : "any");
        var excludedId = spec.ExcludeRef is null ? null : Reference(spec.ExcludeRef);
        var includeWithdrawn = spec.IncludeWithdrawn == true;
        var pool = spec.Kind switch
        {
            "playerChoice" when spec.AttackTargetRadius is { } radius => AttackAreaTargets(radius),
            "self" => Single(Source.FigureId ?? state.Window.FigureId),
            "attacker" => Single(Reference("attack.attacker")),
            "target" => Single(Reference("attack.target")),
            "context" when contextTarget is not null => [contextTarget],
            "context" or "playerChoice" when spec.Selector is not null =>
                ContextTargets(spec.Selector, spec.ObjectKind, includeWithdrawn),
            _ => spec.ObjectKind == "deploymentGroup"
                ? DeploymentGroupTargets(spec.DeploymentState ?? "ready")
                : BoardTargets(spec.ObjectKind, includeWithdrawn)
        };
        var occupiedCells = spec.EmptySpaceOnly == true ? OccupiedFigureCells() : null;
        var acrossWall = spec.AcrossWall == true
            ? TableGeometry.CellsAcrossWall(Board, Points(anchor!).Select(point => point.Cell)) : null;
        var terrain = spec.Terrain is null ? null : TableGeometry.Terrain(Board, rules.Room.Package, actor: null);
        var underSight = spec.AttackSightThrough is null ? null : BoardActions.AttackSightCells(rules, state.Window.AttackId,
            pool.Where(item => item.Kind is "token" or "damageable").Select(item => item.Point.Cell).ToArray());
        // 从同一底座枚举范围内的空格只扩散一次。物件、门等有自己的端点规则，仍然逐个量。
        var spaces = spec.ObjectKind == "space" && spec.Range is { } range && anchor is { Figure: not null, Cells: null }
            ? geometry!.CellsByDistance(anchor.Point).TakeWhile(item => item.Distance <= range)
                .ToDictionary(item => item.Cell, item => (int?)item.Distance)
            : null;
        var result = pool.Where(item =>
                MatchesMapCells(spec, item.Figure) &&
                (underSight is null || underSight.Contains(item.Point.Cell) == spec.AttackSightThrough) &&
                (!targetable || CanTarget(item)) &&
                (occupiedCells is null || !occupiedCells.Contains(item.Point.Cell)) &&
                (acrossWall is null || acrossWall.Contains(item.Point.Cell)) &&
                item.Id != excludedId && item.Id != excludedCandidateId &&
                (!spec.RespectCardEffectImmunity || CanReceiveCardEffect(item.Figure)) &&
                (item.Figure?.IsIncapacitated != true || spec.IncludeIncapacitated == true) &&
                (spec.HealthyOnly != true || item.Figure is { IsWounded: false, Defeated: false, IsIncapacitated: false }) &&
                (spec.WoundedOnly != true || item.Figure is { IsWounded: true, Defeated: false, IsIncapacitated: false }) &&
                (spec.Seat is null || spec.Seat == item.Owner) &&
                (attacked is null || item.Figure is { } previous && attacked.Contains(previous.Id)) &&
                (groupId is null || item.Figure is { } figure && figure.GroupId == groupId && state.Window.Participates(figure)) &&
                (spec.ObjectKind is null || spec.ObjectKind == item.Kind ||
                    spec.ObjectKind == "figure" && item.Figure is not null ||
                    spec.ObjectKind == "token" && item.Kind == "damageable" ||
                    spec.ObjectKind == "damageable" && item.Kind is "damageable" or "figure" or "hero" or "door") &&
                (relation switch
                {
                    "self" => item.Id == (Source.FigureId ?? state.Window.FigureId),
                    "ally" => item.Owner == Seat && (spec.IncludeSelf == true || item.Id != (Source.FigureId ?? state.Window.FigureId)),
                    "enemy" => item.Owner == EffectRuntime.Opponent(Seat),
                    _ => true
                }) &&
                (spec.Tags is null || spec.Tags.All(item.Tags.Contains)) &&
                (spec.TagsAny is null || spec.TagsAny.Any(item.Tags.Contains)) &&
                (spec.Faction is null || item.Figure is { } factionFigure
                    && ActionEngine.Unit(rules.Room, factionFigure).Faction == spec.Faction) &&
                (spec.HasGroupAttachment is null || item.Figure is { } member
                    && GroupAttachments.HasAttachment(Board, member.GroupId) == spec.HasGroupAttachment) &&
                (spec.HasDeploymentCard is null || item.Figure is { } deploymentFigure
                    && HasDeploymentCard(deploymentFigure) == spec.HasDeploymentCard) &&
                (spec.UnitUnique is null || item.Figure is { } figureWithUnit
                    && ActionEngine.Unit(rules.Room, figureWithUnit).Unique == spec.UnitUnique) &&
                (spec.UnitRank is null || rules.Room.Package.Units.Any(unit => unit.Id == item.UnitDefId
                    && unit.Rank == spec.UnitRank)) &&
                (spec.SurgeDeployment is null
                    || BoardActions.CanDeployUsingSurges(rules, item.Id,
                        spec.SurgeDeployment is "reinforce" or "reinforceAtPoint", PaidSurges,
                        choosePoint: spec.SurgeDeployment is "deployAtPoint" or "reinforceAtPoint",
                        remainingSurges: surgeDeploymentBudget)) &&
                (spec.AttackReplacement != true || item.Figure is not null && BoardActions.AttackReplacementPositions(
                    rules, state.Window.AttackId, item.Id, spec.AttackReplacementIgnoreRange == true).Length > 0) &&
                (spec.BaseSize is null || item.Figure is { } sizedFigure
                    && sizedFigure.W == spec.BaseSize.W && sizedFigure.H == spec.BaseSize.H) &&
                (spec.TokenDefIds is null || item.TokenDefId is { } tokenDefId && spec.TokenDefIds.Contains(tokenDefId)) &&
                (spec.ControlledBy is not { } side || ControlledBy(item, side)) &&
                (spec.AwayFrom is not { } away || IsAwayFrom(item, away)) &&
                (spec.WithoutMark is not { } markKey || !HasTargetMark(item, markKey)) &&
                (spec.MarkerCount is not { } markerCount || HasMarkerCount(item, markerCount)) &&
                (spec.Carrying is not { } carrying || IsCarrying(item, carrying)) &&
                (spec.CarriedBy is not { } bearer || IsCarriedBy(item, bearer)) &&
                (spec.GroupMarker is not { } groupMarker || HasGroupMarker(item, groupMarker)) &&
                (terrain is null || terrain[item.Point.Cell.Y][item.Point.Cell.X] == spec.Terrain![0]) &&
                (spec.TokenSide is not { } face || OnSide(item, face)) &&
                (spec.NearToken is null || spec.NearToken.None != nearbyTokens.Any(token =>
                    token.Id != item.Id && geometry!.IsWithin(item.Point, token.Point, spec.NearToken.Range!.Value))) &&
                (spec.MinDamage is null || item.Figure is { } damaged && damaged.Damage >= spec.MinDamage) &&
                (spec.MinStrain is null || item.Figure is { } strained && strained.Strain >= spec.MinStrain) &&
                (spec.StrainBelowEndurance != true || item.Figure is { } hero
                    && FigureDamage.Endurance(rules.Room, Board, hero) is { } endurance && hero.Strain < endurance) &&
                (spec.HasConditionCategory is null || item.Figure is { } conditioned
                    && rules.Room.Package.Conditions.Any(definition => definition.Category == spec.HasConditionCategory
                        && conditioned.Conditions.Contains(definition.Id))) &&
                (maximumFigureCost is null && minimumFigureCost is null || item.Figure is { } pricedFigure
                    && EffectRuntime.FigureCost(rules.Room, Board, pricedFigure) is { } figureCost
                    && (maximumFigureCost is null || figureCost <= maximumFigureCost)
                    && (minimumFigureCost is null || figureCost >= minimumFigureCost)) &&
                (maximumCost is null || GroupCost(item.Id) is { } candidateCost && candidateCost <= maximumCost) &&
                (spec.Kind != "region" || region is not null && region.Cells.Any(cell => Covers(item, cell))) &&
                (spec.Kind != "adjacent" || Adjacent(item)) &&
                (spec.TokensOnly != true || item.Figure is null) &&
                (spec.Range is null && spec.MinRange is null || Distance(item) is { } distance
                    && (spec.Range is null || distance <= spec.Range && (spec.Range != 1 || !AcrossLookoutWall(item)))
                    && (spec.MinRange is null || distance >= spec.MinRange)) &&
                (spec.LineOfSight is not { } los ||
                    // 允许选自己只影响能力选人，不改变攻击视线。
                    los && spec.IncludeSelf == true && anchor!.Figure is { } origin &&
                        origin.Id == item.Figure?.Id && StatusDeployment.IsOnMap(origin) ||
                    HasSight(geometry!, anchor!, item, spec.IgnoreFigures == true) == los) &&
                (sightDestination is null || item.Figure is { } observer
                    && (relation == "ally" && spec.IncludeSelf == true && observer.Id == sightDestination.Figure?.Id
                        && StatusDeployment.IsOnMap(observer)
                        || HasSight(Geometry(observer), item, sightDestination, spec.IgnoreFigures == true))) &&
                (spec.AttackableBy is null || item.Figure is not null
                    && spec.AttackableBy.All(reference => CanAttack(Reference(reference), item.Id))) &&
                (spec.NearFigure is not { } nearby || (nearbyFigures is not null
                        ? nearbyFigures.Count(figure => IsWithin(geometry!, item, figure, nearby))
                        : item.Figure is null ? 0
                        : Candidates(nearby, limit: false, spatialAnchor: item, excludedCandidateId: item.Id).Length)
                    >= (nearby.MinCount ?? 1))
                && legal?.Invoke(item) != false)
            .OrderBy(item => item.Id, StringComparer.Ordinal).ToArray();
        if (spec.LowestBy == "damage" && result.Length > 0)
        {
            var minimumDamage = result.Min(item => item.Figure!.Damage);
            result = result.Where(item => item.Figure!.Damage == minimumDamage).ToArray();
        }
        // 先去掉不合法的再比远近，否则最近的格子放不下时会一个都选不到。隔着走不通的不算。
        if (spec.Nearest)
            result = result.Select(item => (Item: item, Distance: Distance(item))).Where(item => item.Distance is not null)
                .GroupBy(item => item.Distance).MinBy(group => group.Key)?.Select(item => item.Item).ToArray() ?? [];
        return limit && spec.Limit is { } maximum ? result.Take(maximum).ToArray() : result;

        bool Adjacent(EffectTarget target)
        {
            if (target.Kind == "door" || anchor!.Kind == "door" || TestTeamDistance(anchor, target) is not null)
                return Distance(target) == 1 && !AcrossLookoutWall(target);
            return Points(anchor).Any(from => Points(target).Any(to => geometry!.IsAdjacent(from, to)));
        }

        int? Distance(EffectTarget target) => spaces is not null && target.Kind == "space"
            ? spaces.GetValueOrDefault(target.Point.Cell)
            : TestTeamDistance(anchor!, target) ??
            (from origin in Points(anchor!)
             from destination in Points(target)
             select geometry!.Distance(origin, destination)).Min()
            // 门在边上，只有与门共边的格才算相邻。和爆破一样，数到共边的格后再数一步到门。
            + (spec.ObjectKind == "damageable" && target.Kind == "door" ? 1 : 0);

        // 瞭望格隔着墙也能数到 1 格，但不算相邻。
        bool AcrossLookoutWall(EffectTarget target) => Board.Map.LookoutCells is not null && target.Kind != "door"
            && TestTeamDistance(anchor!, target) is null
            && !Points(anchor!).Any(from => Points(target).Any(to => geometry!.IsWithin(from, to, 1)));
    }

    // 候选和原因查询必须使用同一个有效范围，附牌只扩展明确指定的友军目标。
    internal static TargetSpec WithAttachmentRange(RoomState room, BoardState board, ActiveEffect source, TargetSpec spec)
    {
        if (spec.UseAttachmentRange && source.Definition.Source.Kind == "unit"
            && board.Figures.Find(f => f.Id == source.FigureId) is { } holder
            && SkirmishAttachments.ForFigure(room, board, holder)?.AllyRange is { } extended
            && extended > (spec.Range ?? 1))
            return spec with { Kind = spec.Kind == "adjacent" ? "range" : spec.Kind, Range = extended };
        return spec;
    }

    private IEnumerable<EffectTarget> AttackAreaTargets(int radius)
    {
        if (SpatialAnchor("attack.targetCell")?.Point.Cell is not { } cell
            || Reference("attack.target") is not { } id || Reference("attack.targetKind") is not { } kind)
            return [];

        // 复用指定占格、阻挡标记和门边的距离算法，再按可见性与可选取性收窄。
        var area = new BoardActions(rules.Room, Board, Seat, default)
            .BlastTargets(new(kind, id), cell, radius, includeCenter: true).ToHashSet();
        return BoardTargets("damageable")
            .Where(item => CanTarget(item) && AsAttackTarget(item) is { } target && area.Contains(target));
    }

    private bool HasDeploymentCard(FigureView figure) =>
        // 旧战役房间也可能用单位耐力识别英雄。
        !FigureDamage.IsHero(rules.Room, Board, figure)
        && Board.Groups.Find(group => group.Id == figure.GroupId) is { HeroId: null, IsCompanion: false }
        && ActionEngine.Unit(rules.Room, figure).HasDeploymentCard != false;

    private bool CanReceiveCardEffect(FigureView? figure) =>
        figure is null || Definition.Source.Kind != "card"
        || !rules.Room.Package.Units.Any(unit => unit.Id == figure.UnitDefId
            && unit.ImmuneToCardEffects?.Contains(Definition.Source.Ref, StringComparer.Ordinal) == true);

    private static bool Covers(EffectTarget item, int[] cell) => item.Figure is { } figure
        ? cell[0] >= figure.X && cell[0] < figure.X + figure.W && cell[1] >= figure.Y && cell[1] < figure.Y + figure.H
        : item.Point.Cell == new Cell(cell[0], cell[1]);

    private IEnumerable<EffectTarget> Single(string? id, string? kind = null, bool includeWithdrawn = false)
    {
        // 显式选择标记物时保留标记物定义和坐标，即使它也可以受到伤害。
        var target = includeWithdrawn ? BoardTargets("hero", includeWithdrawn).FirstOrDefault(item => item.Id == id)
            : kind == "token" && id is not null ? SpatialObject(id) : FindTarget(id);
        if (target is not null)
            yield return target;
    }

    private IEnumerable<EffectTarget> ContextTargets(string? key, string? kind = null, bool includeWithdrawn = false)
    {
        if (kind is null or "hero" or "figure" && key?.StartsWith("mission.role.", StringComparison.Ordinal) == true
            && Board.Story?.HeroRoles.GetValueOrDefault(key["mission.role.".Length..]) is { } role)
            return BoardTargets("hero", includeWithdrawn).Where(item => item.Id == role.FigureId);

        if (kind != "deploymentGroup" && key?.StartsWith("mission.group.", StringComparison.Ordinal) == true
            && Board.Story?.Groups.GetValueOrDefault(key["mission.group.".Length..]) is { } group)
            return BoardTargets(kind == "hero" ? "hero" : "figure", includeWithdrawn)
                .Where(item => item.Figure?.GroupId == group);

        var value = Value(key);
        if (kind == "space" && value.ValueKind != JsonValueKind.Array)
        {
            var target = Single(Reference(key)).FirstOrDefault();
            if (target?.Figure is { X: { } x, Y: { } y })
                return [Space(x, y)];
            return target is { Kind: "space" } ? [target] : [];
        }
        if (kind == "deploymentGroup")
        {
            var ids = value.ValueKind == JsonValueKind.Array
                ? value.EnumerateArray().Select(EffectRuntime.Text).ToHashSet()
                : [Reference(key)];
            return Board.Groups.Where(group => ids.Contains(group.Id)
                    && StoryVisibility.CanSeeGroup(Board, group.Id, Seat))
                .Select(group => DeploymentGroupTarget(group, GroupDisplay.Group(Board, group)));
        }
        if (value.ValueKind != JsonValueKind.Array)
            return Single(Reference(key), kind, includeWithdrawn);
        return value.EnumerateArray().SelectMany(item => Single(EffectRuntime.Text(item), kind, includeWithdrawn))
            .DistinctBy(item => item.Id);
    }

    private EffectTarget? FindTarget(string? id)
    {
        if (id is null)
            return null;
        if (TryCell(id, out var cell) && PackageValidation.IsPlayableCell(Board.Map, cell.X, cell.Y))
            return Space(cell.X, cell.Y);
        var target = BoardTargets("damageable").FirstOrDefault(item => item.Id == id)
            ?? SpatialObject(id);
        if (target is not null)
            return target;
        if (Board.Story?.StartAfterHeroPlacement is not null && state.Trigger.Timing == RuleTiming.MissionEvent
            && BoardTargets("hero").FirstOrDefault(item => item.Id == id) is { } openingHero)
            return openingHero;
        // 仅明置开场常驻牌绑定的持有人可作为自身目标，仍不向其他效果枚举离图棋子。
        if (state.Trigger.Timing == RuleTiming.MissionStart && Definition is { Mode: "passive", Source.Kind: "card" }
            && id == Source.FigureId && Board.Figures.Find(f => f.Id == id && f.X is null && !f.Defeated
                && !f.IsWithdrawn && Board.Story?.HeroGroups.Contains(f.GroupId) == true) is { } holder)
            return new(id, GroupDisplay.InSentence(rules.Room, Board, holder), "hero", holder.Owner, default,
                EffectRuntime.FigureTags(rules.Room, Board, holder), holder, UnitDefId: holder.UnitDefId);
        // 费用还未确认，待部署棋子没有落点。仅改价操作可引用它。
        if (state.Trigger.Timing == RuleTiming.DeployCost && state.Steps.FirstOrDefault()?.Operation.Type == "modifyCost"
            && id == Reference("deploy.figure") && StoryVisibility.CanSeeFigure(Board, id, Seat) && Board.Figures.Find(figure => figure.Id == id) is { } deployment)
            return new(id, GroupDisplay.InSentence(rules.Room, Board, deployment), "figure", deployment.Owner, default, EffectRuntime.FigureTags(rules.Room, Board, deployment), deployment);
        if (state.Trigger.Timing == RuleTiming.FigureDefeated && state.Steps.FirstOrDefault()?.Operation is { Type: "modifyCost" }
            && Arg("duration").ValueKind == JsonValueKind.Object && id == Reference("defeat.figure")
            && Board.Figures.Find(figure => figure.Id == id && StoryVisibility.CanSeeGroup(Board, figure.GroupId, Seat)) is { } defeated)
            return new(id, GroupDisplay.InSentence(rules.Room, Board, defeated), "figure", defeated.Owner, default, EffectRuntime.FigureTags(rules.Room, Board, defeated), defeated);
        foreach (var zone in Board.Zones)
        {
            var card = zone.Cards.Find(item => item.Id == id && CanSeeCard(zone, item));
            if (card is null)
                continue;
            var definition = rules.Room.Package.Cards.FirstOrDefault(item => item.Id == card.DefId);
            return new(id, definition is null ? "牌" : ContentName.Display(definition.Name, definition.NameZh), "card", zone.Owner, default, []);
        }
        return null;
    }

    // 开场事件能在摆位前分配标记。只允许点名本次出场的英雄，不把他们当作地图上的目标。
    private bool OpeningHero(FigureView figure) =>
        state.Trigger.Timing == RuleTiming.MissionEvent && Definition.Source.Kind is "scenario" or "mission"
        && Board.Story is { StartAfterHeroPlacement: { } opening } story
        && !figure.Defeated && !figure.IsWithdrawn && figure.X is null
        && (opening.DeployingHeroes?.Contains(figure.GroupId) ?? story.HeroGroups.Contains(figure.GroupId));

    private IEnumerable<EffectTarget> BoardTargets(string? kind, bool includeWithdrawn = false)
    {
        if (kind == "deploymentGroup")
        {
            foreach (var target in DeploymentGroupTargets("ready"))
                yield return target;
            yield break;
        }

        if (kind == "space")
        {
            for (var y = 0; y < Board.Map.Height; y++)
            for (var x = 0; x < Board.Map.Width; x++)
                if (PackageValidation.IsPlayableCell(Board.Map, x, y))
                    yield return Space(x, y);
            yield break;
        }

        if (kind is "token" or "door")
        {
            foreach (var item in SpatialObjects(kind))
                yield return item;
            yield break;
        }

        foreach (var figure in Board.Figures.Where(item =>
            (state.Window.Participates(item) || kind == "hero" && OpeningHero(item)
                || includeWithdrawn && item.IsWithdrawn && FigureDamage.IsHero(rules.Room, Board, item))
            && StoryVisibility.CanSeeGroup(Board, item.GroupId, Seat)))
        {
            var hero = Board.Story?.HeroGroups.Contains(figure.GroupId) == true ||
                rules.Room.Mode == "campaign" && Board.Story is null && figure.Owner == "p2";
            yield return new(figure.Id, GroupDisplay.InSentence(rules.Room, Board, figure), hero ? "hero" : "figure", figure.Owner,
                figure.IsWithdrawn || figure.X is null ? default : MeasureTarget.ForFigure(figure.Id),
                EffectRuntime.FigureTags(rules.Room, Board, figure), figure, UnitDefId: figure.UnitDefId);
        }
        if (kind != "damageable")
            yield break;
        foreach (var token in Board.Tokens.Where(item => item.Health.HasValue && item.FaceUp &&
            (Board.Story is null || StoryVisibility.CanSeeToken(Board.Story, item.Id, Seat))))
            yield return new(token.Id, token.Label, "damageable", token.Owner, TableGeometry.ObjectSightEndpoint(rules.Room, Board, token), []);
        foreach (var door in DamageableDoors())
            yield return door;
    }

    private IEnumerable<EffectTarget> DeploymentGroupTargets(string stateFilter)
    {
        if (stateFilter is "used" or "spent")
        {
            foreach (var group in UsedDeploymentGroups(includeHeroTokens: stateFilter == "spent"))
                yield return DeploymentGroupTarget(group, GroupDisplay.Group(Board, group));
            yield break;
        }

        if (stateFilter == "army")
        {
            foreach (var group in ArmyGroups())
                yield return DeploymentGroupTarget(group, GroupDisplay.Group(Board, group));
            yield break;
        }

        if (stateFilter == "deployed")
        {
            // 轮末效果可能仍要选已用完激活标记的组。
            var deployed = Board.Figures.Where(figure => EffectRuntime.InPlay(figure)
                    && !FigureDamage.IsHero(rules.Room, Board, figure)).Select(figure => figure.GroupId).ToHashSet();
            foreach (var group in Board.Groups.Where(group => group.Owner is "p1" or "p2"
                         && deployed.Contains(group.Id) && StoryVisibility.CanSeeGroup(Board, group.Id, null)))
                yield return DeploymentGroupTarget(group, GroupDisplay.Group(Board, group));
            yield break;
        }

        if (stateFilter == "readyForExchange")
        {
            // 在询问费用前排除无法配对的组。两组都选好后才消耗激活标记。
            var used = UsedDeploymentGroups().ToArray();
            foreach (var group in ReadyDeploymentGroups())
                if (GroupCost(group.Id) is { } cost && used.Any(other => other.Owner == group.Owner
                    && GroupCost(other.Id) <= cost))
                    yield return DeploymentGroupTarget(group, GroupDisplay.Group(Board, group));
            yield break;
        }

        if (stateFilter is "ready" or "all")
            foreach (var group in ReadyDeploymentGroups())
                yield return DeploymentGroupTarget(group, GroupDisplay.Group(Board, group));

        if (stateFilter is "open" or "all")
        {
            foreach (var group in Board.Groups.Where(group => group.Owner == "p1"))
            {
                if (!StoryVisibility.CanSeeGroup(Board, group.Id, Seat))
                    continue;
                var unit = rules.Room.Package.Units.FirstOrDefault(item => item.Id == group.UnitDefId);
                var figures = Board.Figures.Where(figure => figure.GroupId == group.Id).ToArray();
                if (unit is null || !StatusDeployment.Options(Board, rules.Room.Package, group, unit, figures).Deploy
                    || !DeploymentWindowAllows(unit.Id))
                    continue;
                yield return DeploymentGroupTarget(group, GroupDisplay.Group(Board, group));
            }
        }

        if (stateFilter is "reserve" or "all" && Seat == "p1" && Board.Story is { } story)
        {
            var scenario = rules.Room.Package.Scenarios.FirstOrDefault(item => item.Id == rules.Room.ScenarioId);
            foreach (var definition in scenario?.Script?.Setup?.Groups.Where(group => group.Reserve && group.Seat == "p1") ?? [])
            {
                if (story.Groups.ContainsKey(definition.Ref))
                    continue;
                var unit = rules.Room.Package.Units.FirstOrDefault(item => item.Id == definition.UnitDefId);
                if (unit is null || !DeploymentWindowAllows(unit.Id))
                    continue;
                yield return new(definition.Ref, ContentName.Display(unit.Name, unit.NameZh),
                    "deploymentGroup", "p1", default, UnitTags(unit.Id), UnitDefId: unit.Id);
            }
        }
    }

    private EffectTarget DeploymentGroupTarget(GroupView group, string label) =>
        new(group.Id, label, "deploymentGroup", group.Owner, default, GroupTags(group), UnitDefId: group.UnitDefId);

    private bool DeploymentWindowAllows(string unitDefId)
    {
        if (Board.Story?.DeploymentWindowOpen != true)
            return true;
        var window = Board.Story.DeploymentWindow;
        return window?.Allows(unitDefId) != false
            && (window?.MaxGroups is not { } maximum || window.DeployedGroups < maximum);
    }

    private string[] GroupTags(GroupView group) =>
        SkirmishAttachments.GroupTags(rules.Room, Board, group.Owner, group.Id, UnitTags(group.UnitDefId));

    private string[] UnitTags(string unitDefId) =>
        EffectRuntime.UnitTags(rules.Room.Package, unitDefId);

    private int? GroupCost(string? groupId)
    {
        var unitId = Board.Groups.Find(group => group.Id == groupId)?.UnitDefId;
        return unitId is null ? null : rules.Room.Package.Units.FirstOrDefault(unit => unit.Id == unitId)?.Cost;
    }

    private static EffectTarget Space(int x, int y) => new($"cell:{x}:{y}", CellLabel.For(x, y), "space", null,
        MeasureTarget.At(new(x, y)), []);

    private static bool TryCell(string id, out Cell cell)
    {
        var parts = id.Split(':');
        if (parts.Length == 3 && parts[0] == "cell" && int.TryParse(parts[1], out var x) && int.TryParse(parts[2], out var y))
        {
            cell = new(x, y);
            return true;
        }
        cell = default;
        return false;
    }

    private StoryMapStage? CurrentStage()
    {
        var scenario = rules.Room.Package.Scenarios.FirstOrDefault(item => item.Id == rules.Room.ScenarioId);
        var map = rules.Room.Package.Maps.FirstOrDefault(item => item.Id == scenario?.MapId) ?? Board.Map;
        return scenario?.Script?.FindMapStage(Board.Story?.MapStageId ?? StoryMapStage.Initial, map);
    }

    private bool CanSeeCard(ZoneState zone, CardView card) => card.SecretOwner is not null ? card.SecretOwner == Seat
        : zone.Visibility == "all" || zone.Owner == Seat && zone.Visibility == "owner";
}
