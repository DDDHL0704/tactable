using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed record AttackSightChange(bool IgnoreFigures, int? OriginRange, bool IgnoreSourceFigure,
    bool ForActivation)
{
    internal static AttackSightChange Read(EffectOp operation) => new(
        operation.Arguments!.TryGetValue("ignoreFigures", out var ignore) && ignore.GetBoolean(),
        operation.Arguments.TryGetValue("originRange", out var range) ? range.GetInt32() : null,
        operation.Arguments.TryGetValue("ignoreSourceFigure", out var source) && source.GetBoolean(),
        operation.Arguments.TryGetValue("forActivation", out var duration) && duration.GetBoolean());
}

internal static partial class EffectRuntime
{
    internal static bool HasAttackTargeting(RoomState room) =>
        EffectsAt(room.Package, RuleTiming.AttackTargeting).Length > 0;

    // 先排除场上没有来源的效果，再为每个目标建立含视线、距离的预览窗口。
    // 指令复制和临时授予不要求原牌还在场，交给 Discover 核实。
    internal static bool HasTargetPreview(RoomState room, BoardState board, string timing, string? operation = null)
    {
        foreach (var (effect, _) in EffectsAt(room.Package, timing))
        {
            if (operation is not null && (effect.Operations.Length != 1 || effect.Operations[0].Type != operation))
                continue;
            var source = effect.Source;
            if (source.Kind switch
            {
                "unit" => board.Figures.Any(f => f.UnitDefId == source.Ref && InPlay(f)),
                "condition" => board.Figures.Any(f => InPlay(f) && f.Conditions.Contains(source.Ref)),
                "card" => source.ActivationGrant || source.RoundGrant || source.CommandThisRound
                    || source.CommandFollowUp || source.CommandResponse is not null
                    || board.Zones.Any(zone => zone.Cards.Any(card => card.DefId == source.Ref)),
                _ => true
            })
                return true;
        }
        return false;
    }

    internal static bool HasPassiveAttackTargetRule(RoomState room, BoardState board, BoardGeometry geometry,
        FigureView attacker, string seat, string weaponType, AttackCandidate candidate, AttackWeapon? weapon, string operation, string? sourceEffectId)
    {
        var (rules, trigger, window) = TargetPreview(room, board, geometry, attacker, seat, weaponType, candidate, weapon,
            RuleTiming.AttackTargetCheck, sourceEffectId);
        var candidateFigureId = candidate.Target.Kind == "figure" ? candidate.Target.Id : null;
        return Discover(rules, trigger).Any(effect => effect.Definition.Operations[0].Type == operation
            && (candidate.Target.Kind == "figure" || operation != "attackTargetAdjacentToVisibleSpace"
                || effect.Definition.Operations[0].Arguments?.GetValueOrDefault("includeObjects").ValueKind == JsonValueKind.True)
            && (effect.FigureId == attacker.Id
                || operation == "blockAttackTarget" && effect.FigureId == candidateFigureId)
            && new EffectExecution(rules, new(effect, trigger, window)).Matches(effect.Definition.Conditions));
    }

    internal static bool CanSupplyAttackDice(RoomState room, BoardState board, BoardGeometry geometry,
        FigureView attacker, string seat, string weaponType, AttackCandidate candidate, AttackWeapon? weapon,
        string? sourceEffectId, bool suppressAttacker)
    {
        if (room.Package.Effects is not { Length: > 0 })
            return false;

        var attack = new AttackState("preview", 0, seat, attacker.Id) { SuppressAttackerAbilities = suppressAttacker };
        var preview = board with { Attack = attack };
        foreach (var timing in new[] { RuleTiming.AttackBeforeDeclare, RuleTiming.AttackDeclare, RuleTiming.AttackDicePool })
        {
            var (rules, trigger, window) = TargetPreview(room, preview, geometry, attacker, seat, weaponType,
                candidate, weapon, timing, sourceEffectId);
            foreach (var source in Discover(rules, trigger))
            {
                if (source.Seat != seat && source.Scope != RuleHookScope.Mission
                    || source.Definition.Fallback == "manual" || LimitReached(board, source))
                    continue;
                foreach (var op in source.Definition.Operations)
                {
                    if (!ProvidesDice(op))
                        continue;
                    var execution = new EffectExecution(rules, new(source, trigger, window with { AttackId = attack.Id })
                        { Steps = [new(op, null)] });
                    if (execution.Matches(source.Definition.Conditions) && execution.CanPayPreviewCosts()
                        && execution.HasRequiredAttackCandidate())
                        return true;
                }
            }
        }
        return false;

        bool ProvidesDice(EffectOp operation) => operation.Type switch
        {
            "setAttackDiceChoice" or "replaceAttackDiceFromOpenGroup" => true,
            "addDie" => operation.Arguments!["pool"].ValueEquals("attack"),
            "setDiceFromAttribute" => FigureRules.CurrentFace(ActionEngine.Unit(room, attacker), attacker.IsWounded)
                .Attributes?.GetValueOrDefault(operation.Arguments!["attribute"].GetString()!) is { Length: > 0 },
            _ => false
        };
    }

    internal static ActiveEffect[] PreviewAttackSightSources(RoomState room, BoardState board, BoardGeometry geometry,
        FigureView attacker, string seat, string weaponType, AttackCandidate candidate, AttackWeapon? weapon, string? sourceEffectId)
    {
        var (rules, trigger, window) = TargetPreview(room, board, geometry, attacker, seat, weaponType, candidate, weapon,
            RuleTiming.AttackTargeting, sourceEffectId);
        return Discover(rules, trigger, offerActivated: true).Where(source => !LimitReached(board, source)
            && new EffectExecution(rules, new(source, trigger, window)).CanPayPreviewCosts()).ToArray();
    }

    internal static int PassiveAttackReach(RoomState room, BoardState board, BoardGeometry geometry,
        FigureView attacker, string seat, AttackTarget target, AttackWeapon? weapon, int reach, string? sourceEffectId)
    {
        var (rules, trigger, window) = TargetPreview(room, board, geometry, attacker, seat, "melee",
            new(target, string.Empty, [], null), weapon, RuleTiming.AttackTargetCheck, sourceEffectId);
        foreach (var effect in Discover(rules, trigger))
        {
            if (effect.FigureId == attacker.Id && effect.Definition.Operations is [{ Type: "extendAttackReach" } operation]
                && new EffectExecution(rules, new(effect, trigger, window)).Matches(effect.Definition.Conditions))
                reach = Math.Max(reach, operation.Arguments!["reach"].GetInt32());
        }
        return reach;
    }

    internal static int? PreviewAttackReach(RoomState room, BoardState board, BoardGeometry geometry,
        FigureView attacker, string seat, string weaponType, AttackCandidate candidate, AttackWeapon? weapon, string? sourceEffectId)
    {
        var (rules, trigger, window) = TargetPreview(room, board, geometry, attacker, seat, weaponType, candidate, weapon,
            RuleTiming.AttackTargeting, sourceEffectId);
        var reaches = Discover(rules, trigger, offerActivated: true)
            .Where(source => source.Definition.Operations is [{ Type: "modifyAttack", Arguments: not null }, ..]
                && !LimitReached(board, source)
                && new EffectExecution(rules, new(source, trigger, window)).CanPayPreviewCosts()
                && new EffectExecution(rules, new(source, trigger, window)).Matches(source.Definition.Conditions))
            .SelectMany(source => source.Definition.Operations[0].Arguments!["options"].EnumerateArray())
            .Where(option => option.TryGetProperty("reach", out var reach)
                && reach.ValueKind == JsonValueKind.Number && reach.TryGetInt32(out _))
            .Select(option => option.GetProperty("reach").GetInt32()).ToArray();
        return reaches.Length == 0 ? null : reaches.Max();
    }

    internal static AttackSight ApplyPassiveAttackSight(RoomState room, BoardState board, BoardGeometry geometry,
        FigureView attacker, string seat, string weaponType, AttackCandidate candidate, AttackWeapon? weapon, AttackSight sight, string? sourceEffectId)
    {
        if (sight.IgnoreFigures)
            return sight;

        var (rules, trigger, window) = TargetPreview(room, board, geometry, attacker, seat, weaponType, candidate, weapon,
            RuleTiming.AttackTargetCheck, sourceEffectId);
        var ignored = new HashSet<string>(sight.IgnoredFigureIds ?? [], StringComparer.Ordinal);
        foreach (var effect in Discover(rules, trigger))
        {
            if (effect.Definition.Operations is not [{ Type: "modifyAttackSight" } operation])
                continue;

            var change = AttackSightChange.Read(operation);
            var scopedCard = effect.Definition.Source is { Kind: "card", GroupAttachment: null, AttackScope: not null };
            var ignoresAll = change.IgnoreFigures
                && (effect.FigureId == attacker.Id || scopedCard && effect.Seat == seat);
            var ignoresSource = change.IgnoreSourceFigure && effect.FigureId is not null && effect.Seat != seat;
            if ((!ignoresAll && !ignoresSource)
                || !new EffectExecution(rules, new(effect, trigger, window)).Matches(effect.Definition.Conditions))
                continue;

            if (ignoresAll)
                return sight with { IgnoreFigures = true };
            if (effect.FigureId is { } source)
                ignored.Add(source);
        }

        return sight with { IgnoredFigureIds = [.. ignored] };
    }

    internal static bool MatchesAttackSightPreview(RoomState room, BoardState board, BoardGeometry geometry,
        FigureView attacker, string seat, string weaponType, AttackCandidate candidate, AttackWeapon? weapon, ActiveEffect source, string? sourceEffectId)
    {
        if (source.Definition.Conditions is null && source.Definition.Source.AttackScope is null)
            return true;

        var (rules, trigger, window) = TargetPreview(room, board, geometry, attacker, seat, weaponType, candidate, weapon,
            RuleTiming.AttackTargeting, sourceEffectId);
        return Discover(rules, trigger, offerActivated: true).Any(effect => effect.Id == source.Id)
            && new EffectExecution(rules, new(source, trigger, window)).Matches(source.Definition.Conditions);
    }

    private static (RuleBatchContext Rules, RuleTrigger Trigger, EffectWindow Window) TargetPreview(RoomState room,
        BoardState board, BoardGeometry geometry, FigureView attacker, string seat, string weaponType, AttackCandidate candidate,
        AttackWeapon? weapon, string timing, string? sourceEffectId)
    {
        var position = candidate.Positions.Length == 1 ? candidate.Positions[0] : null;
        var targetFigure = candidate.Target.Kind == "figure"
            ? board.Figures.Find(figure => figure.Id == candidate.Target.Id) : null;
        var actions = new BoardActions(room, board, seat, default);
        var targetHasMelee = targetFigure is not null && actions.HasAttackType(targetFigure, "melee");
        var targetHasRanged = targetFigure is not null && actions.HasAttackType(targetFigure, "ranged");
        bool? targetCanSeeAttacker = targetFigure is null ? null
            : CanFigureSee(room, board, targetFigure, attacker);
        var distance = position?.Distance ?? (targetFigure is not null
            ? geometry.Distance(MeasureTarget.ForFigure(attacker.Id), MeasureTarget.ForFigure(targetFigure.Id))
            : candidate.Positions.Length == 0 ? null : candidate.Positions.Min(item => item.Distance));
        var window = new EffectWindow(seat, attacker.Id, Values: Fields(
            ("attack.attacker", attacker.Id), ("attack.attacker.owner", attacker.Owner),
            ("attack.attacker.seat", seat), ("attack.target", candidate.Target.Id),
            ("attack.targetKind", candidate.Target.Kind), ("attack.target.owner", targetFigure?.Owner),
            ("attack.targetCell", position?.Cell), ("attack.seat", seat),
            ("attack.controlled", seat != attacker.Owner),
            (StartingSightRef, StartingSight(board, targetFigure?.Id, attacker.Id)),
            ("attack.targetCanSeeAttacker", targetCanSeeAttacker),
            ("attack.targetHasMelee", targetHasMelee), ("attack.targetHasRanged", targetHasRanged),
            ("attack.weaponType", weaponType), ("attack.distance", distance),
            ("attack.sourceEffect", sourceEffectId),
            ("attack.printedWeaponType", weapon?.Profile.Attack.Type),
            ("attack.unitAttackType", actions.UnitAttackType(attacker)),
            ("attack.weapon.traits", weapon?.Profile.Traits),
            ("attack.weapon.baseReach", weapon?.BaseMeleeReach),
            ("attack.weaponCardId", weapon?.CardId), ("attack.weaponOwnedCardId", weapon?.OwnedCardId)));
        var trigger = new RuleTrigger(timing, candidate.Target.Id,
            JsonSerializer.SerializeToElement(window, Database.Json), seat);
        var rules = new RuleBatchContext(room, board, seat, null, ProjectedHooks,
            new("attack-target"), preview: true);
        return (rules, trigger, ReadWindow(rules, trigger));
    }
}
