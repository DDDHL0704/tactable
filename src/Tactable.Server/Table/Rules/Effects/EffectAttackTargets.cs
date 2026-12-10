using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static bool BlocksAttackTarget(RoomState room, BoardState board, BoardGeometry geometry,
        FigureView attacker, string weaponType, AttackCandidate candidate, AttackWeapon? weapon)
    {
        if (room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.AttackTargetCheck)
            && (effect.Source.Kind == "unit" && effect.Source.Ref == attacker.UnitDefId
                || effect.Source.Kind == "condition" && attacker.Conditions.Contains(effect.Source.Ref))) != true)
            return false;

        var target = candidate.Target;
        // 棋子间的相邻关系按全体占格算，选中较远的占格也不能绕过限制。
        var distance = target.Kind == "figure"
            ? geometry.Distance(MeasureTarget.ForFigure(attacker.Id), MeasureTarget.ForFigure(target.Id))
            : candidate.Positions.Min(position => position.Distance);
        var window = new EffectWindow(attacker.Owner, attacker.Id, Values: Fields(
            ("attack.attacker", attacker.Id), ("attack.target", target.Id), ("attack.targetKind", target.Kind),
            ("attack.seat", attacker.Owner), ("attack.weaponType", weaponType), ("attack.distance", distance),
            ("attack.weaponCardId", weapon?.CardId), ("attack.weaponOwnedCardId", weapon?.OwnedCardId)));
        var trigger = new RuleTrigger(RuleTiming.AttackTargetCheck, target.Id,
            JsonSerializer.SerializeToElement(window, Database.Json), attacker.Owner);
        var rules = new RuleBatchContext(room, board, attacker.Owner, null, ProjectedHooks,
            new("attack-target"), preview: true);
        window = ReadWindow(rules, trigger);
        return Discover(rules, trigger).Any(effect => effect.FigureId == attacker.Id
            && new EffectExecution(rules, new(effect, trigger, window)).Matches(effect.Definition.Conditions));
    }
}
