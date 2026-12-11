using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static bool AllowsAttackTargetAdjacentToVisibleSpace(RoomState room, BoardState board,
        FigureView attacker, string weaponType, AttackCandidate candidate, AttackWeapon? weapon)
    {
        if (candidate.Target.Kind != "figure" || weaponType != "ranged")
            return false;

        var trigger = TargetTrigger(room, board, attacker, weaponType, candidate, weapon, out var rules, out var window);
        return Discover(rules, trigger).Any(effect => effect.FigureId == attacker.Id
            && new EffectExecution(rules, new(effect, trigger, window)).Matches(effect.Definition.Conditions)
            && effect.Definition.Operations.Any(operation => operation.Type == "attackTargetAdjacentToVisibleSpace"));
    }

    internal static bool BlocksAttackTarget(RoomState room, BoardState board, FigureView attacker,
        string weaponType, AttackCandidate candidate, AttackWeapon? weapon)
    {
        var trigger = TargetTrigger(room, board, attacker, weaponType, candidate, weapon, out var rules, out var window);
        return Discover(rules, trigger).Any(effect => effect.FigureId == attacker.Id
            && effect.Definition.Operations.Any(operation => operation.Type == "blockAttackTarget")
            && new EffectExecution(rules, new(effect, trigger, window)).Matches(effect.Definition.Conditions));
    }

    private static RuleTrigger TargetTrigger(RoomState room, BoardState board, FigureView attacker,
        string weaponType, AttackCandidate candidate, AttackWeapon? weapon, out RuleBatchContext rules,
        out EffectWindow window)
    {
        var distance = candidate.Target.Kind == "figure"
            ? TableGeometry.For(board, room.Package, attacker).Distance(
                MeasureTarget.ForFigure(attacker.Id), MeasureTarget.ForFigure(candidate.Target.Id))
            : candidate.Positions.Length == 0 ? null : candidate.Positions.Min(position => position.Distance);
        window = new EffectWindow(attacker.Owner, attacker.Id, Values: Fields(
            ("attack.attacker", attacker.Id), ("attack.target", candidate.Target.Id),
            ("attack.targetKind", candidate.Target.Kind), ("attack.seat", attacker.Owner),
            ("attack.weaponType", weaponType), ("attack.distance", distance),
            ("attack.weaponCardId", weapon?.CardId), ("attack.weaponOwnedCardId", weapon?.OwnedCardId)));
        var trigger = new RuleTrigger(RuleTiming.AttackTargetCheck, candidate.Target.Id,
            JsonSerializer.SerializeToElement(window, Database.Json), attacker.Owner);
        rules = new RuleBatchContext(room, board, attacker.Owner, null, ProjectedHooks,
            new("attack-target"), preview: true);
        window = ReadWindow(rules, trigger);
        return trigger;
    }
}
