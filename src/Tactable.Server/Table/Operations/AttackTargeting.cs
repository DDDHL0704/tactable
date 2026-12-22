using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private AttackCandidate PreviewAttackSight(BoardGeometry geometry, FigureView attacker, AttackDef attack,
        AttackCandidate candidate, AttackWeapon? weapon, AttackSight current)
    {
        var cellCount = candidate.Target.Kind switch
        {
            "figure" => AttackCells(board.Figures.Single(figure => figure.Id == candidate.Target.Id)).Count(),
            "token" when board.Tokens.Find(t => t.Id == candidate.Target.Id) is { } token => AttackParts(token).Count(),
            _ => 1
        };
        if (candidate.Positions.Length == cellCount)
            return candidate;

        var sources = EffectRuntime.PreviewAttackSightSources(room, board, geometry, attacker, seat, attack.Type, candidate, weapon,
            attackSourceEffectId);
        if (sources.Length == 0)
            return candidate;

        var positions = candidate.Positions.ToList();
        foreach (var group in sources.GroupBy(source => AttackSightChange.Read(source.Definition.Operations[0])))
        {
            foreach (var sight in SightVariants(geometry, attacker, current, group.Key))
            {
                var revised = AssessGeometry(geometry, attacker, attack, candidate.Target, weapon, sight);
                foreach (var position in revised.Positions)
                    if (positions.All(existing => existing.Cell != position.Cell)
                        && group.Any(source => EffectRuntime.MatchesAttackSightPreview(room, board, geometry, attacker,
                            seat, attack.Type, revised with { Positions = [position] }, weapon, source, attackSourceEffectId)))
                        positions.Add(position);
                if (positions.Count == cellCount)
                    break;
            }
            if (positions.Count == cellCount)
                break;
        }

        return candidate with
        {
            Positions = positions.OrderBy(position => position.Cell?.Y).ThenBy(position => position.Cell?.X).ToArray()
        };
    }

    private AttackCandidate PreviewAttackReach(BoardGeometry geometry, FigureView attacker, AttackDef attack,
        AttackCandidate candidate, AttackWeapon? weapon, AttackSight sight)
    {
        var reach = EffectRuntime.PreviewAttackReach(room, board, geometry, attacker, seat, attack.Type, candidate, weapon,
            attackSourceEffectId);
        if (reach is null || reach <= attack.Reach.GetValueOrDefault(1))
            return candidate;

        var updated = AssessGeometry(geometry, attacker, attack with { Reach = reach }, candidate.Target, weapon, sight);
        return updated.Positions.Length > candidate.Positions.Length ? updated : candidate;
    }

    private IEnumerable<AttackSight> SightVariants(BoardGeometry geometry, FigureView attacker, AttackSight current,
        AttackSightChange change)
    {
        var updated = current with { IgnoreFigures = current.IgnoreFigures || change.IgnoreFigures };
        if (change.OriginRange is not { } range)
        {
            yield return updated;
            yield break;
        }

        foreach (var (cell, _) in geometry.CellsByDistance(MeasureTarget.ForFigure(attacker.Id)).TakeWhile(item => item.Distance <= range))
            yield return updated with { Origin = cell };
    }

    internal static AttackSight[] AttackSightOptions(RuleBatchContext rules, string? attackId, AttackSightChange change)
    {
        if (rules.Board.Attack is not { Position: { } position } state || state.Id != attackId)
            return [];
        if (change.ForActivation && rules.Board.ActionState.IgnoreAttackFigureBlockers)
            return [];

        var actions = ResumeAttack(rules);
        var attacker = rules.Board.Figures.Single(figure => figure.Id == state.AttackerId);
        var geometry = TableGeometry.For(rules.Board, rules.Room.Package, attacker);
        var attack = actions.CurrentAttackDefinition(attacker);
        return actions.SightVariants(geometry, attacker, state.Sight, change)
            .Where(sight => actions.AssessTarget(geometry, attacker, attack, position.Target, weapon: state.Weapon, sight: sight)
                .Positions.Any(option => SameAttackCell(option, position))).ToArray();
    }

    private void FinishAttackTargeting(RuleBatchContext rules)
    {
        var state = CurrentAttack;
        var position = state.Position!;
        var attacker = RequireAttacker(state.AttackerId, continuingAttack: true);
        var geometry = TableGeometry.For(board, room.Package, attacker);
        var confirmed = AssessTarget(geometry, attacker, CurrentAttackDefinition(attacker), position.Target,
                weapon: state.Weapon, sight: state.Sight)
            .Positions.FirstOrDefault(option => SameAttackCell(option, position));
        if (confirmed is null)
        {
            const string reason = "未获得所选目标需要的视线，取消攻击";
            if (rules.HasInterruptedAttack)
                EndAttackWithoutDamage(rules, reason);
            else
            {
                rules.Log(RuleTiming.AttackTargeting, reason, AttackAudience(attacker.Id, position.Target));
                rules.CancelInsertedAttack();
                board.Attack = null;
            }
            return;
        }

        board.Attack = state with { Position = confirmed, ActionCharge = null };
        ActionEngine.CompleteAttackDeclaration(rules, state.ActionCharge);
        if (!OfferAttackRedirect(rules))
            BeginAttackDeclaration(rules);
    }

    internal static AttackModifierOption[] AttackModifierOptions(RuleBatchContext rules, string? attackId,
        EffectOp operation)
    {
        if (rules.Board.Attack is not { Position: { } position } state || state.Id != attackId
            || operation.Arguments?.GetValueOrDefault("options") is not { } optionsJson)
            return [];

        var actions = ResumeAttack(rules);
        var attacker = rules.Board.Figures.Single(figure => figure.Id == state.AttackerId);
        var attack = actions.CurrentAttackDefinition(attacker);
        var options = optionsJson.Deserialize<AttackModifierOption[]>(Database.Json) ?? [];
        if (attack.Type == "ranged")
            return options;

        var geometry = TableGeometry.For(rules.Board, rules.Room.Package, attacker);
        var currentReach = actions.MeleeReachForTarget(geometry, attacker, attack, position.Target, state.Weapon,
            state.SuppressAbilities);
        return options.Where(option =>
        {
            var reach = Math.Max(currentReach, option.Reach ?? currentReach);
            if (reach < position.Distance)
                return false;
            // 相邻目标可用普通近战攻击，改用延伸近战后还需通过视线复核。
            return reach == currentReach || actions.AssessTarget(geometry, attacker, attack with { Reach = reach },
                    position.Target, weapon: state.Weapon, sight: state.Sight,
                    suppressAbilities: state.SuppressAbilities)
                .Positions.Any(candidate => SameAttackCell(candidate, position));
        }).ToArray();
    }

    private static bool SameAttackCell(AttackPosition option, AttackPosition selected) =>
        option.Cell == selected.Cell && option.TargetInstanceId == selected.TargetInstanceId
        && option.Borrowed == selected.Borrowed;
}
