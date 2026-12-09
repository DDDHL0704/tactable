using Tactable.Geometry;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private void FinishAttack(RuleBatchContext rules, AttackResolution resolution, AttackTarget? cleave)
    {
        var state = CurrentAttack;
        var roll = CurrentAttackRoll;
        var target = state.Position!.Target;
        var attacker = board.Figures.Find(figure => figure.Id == state.AttackerId);
        var outcome = resolution.Outcome!;
        var audience = roll.TargetAudience;
        var blast = outcome.Blast is null ? [] : BlastTargets(state.Position).ToArray();

        // 先消费本次掷骰用过的状态，再添加本次攻击造成的新状态。
        if (attacker is not null)
            RemoveAttackConditions(rules, attacker, state.AttackConditionsToRemove, audience);

        var attackerConditions = outcome.Conditions.Where(condition => condition.Target == AttackConditionTarget.Attacker)
            .Select(condition => condition.Id).ToArray();
        var defenderConditions = outcome.Conditions.Where(condition => condition.Target == AttackConditionTarget.Defender)
            .Select(condition => condition.Id).ToArray();
        if (attacker is not null && IsAttackFigure(attacker))
            RecoverFromAttack(rules, attacker.Id, outcome, attackerConditions, audience);
        if (outcome.Damage > 0)
            ApplyAttackDamage(rules, target, outcome.Damage, defenderConditions, "攻击", audience);
        if (outcome.Blast is { } explosion)
            foreach (var adjacent in blast)
                ApplyAttackDamage(rules, adjacent, explosion.DamagePerTarget, [], "爆破", audience);
        if (outcome.Cleave is { } sweep && cleave is not null)
            ApplyAttackDamage(rules, cleave, sweep.DamagePerTarget, [], "顺劈", audience);

        UpdateAttackRoll(roll with { Applied = true, Seed = Convert.ToHexStringLower(state.Seed) });
        rules.Log(RuleTiming.AttackAfter, $"{roll.Label}，{resolution.SummaryZh}", audience);
        rules.Story?.AfterOperation(room.Board, seat);
        rules.Enqueue(RuleTiming.AttackAfter, state.Id, AttackTrigger());
        board.Attack = null;
    }

    private IEnumerable<AttackTarget> BlastTargets(AttackPosition position)
    {
        if (position.Cell is not { } cell)
            yield break;

        var geometry = TableGeometry.For(board, room.Package.Settings?.Geometry);
        var origin = MeasureTarget.At(cell);
        foreach (var figure in board.Figures)
            if ((position.Target.Kind != "figure" || figure.Id != position.Target.Id) && IsAttackFigure(figure)
                && StoryVisibility.CanSeeGroup(board, figure.GroupId, seat)
                && geometry.IsAdjacent(origin, MeasureTarget.ForFigure(figure.Id)))
                yield return new("figure", figure.Id);

        foreach (var token in board.Tokens)
            if ((position.Target.Kind != "token" || token.Id != position.Target.Id) && token.Health.HasValue
                && (board.Story is null || StoryVisibility.CanSeeToken(board.Story, token.Id, seat))
                && geometry.IsAdjacent(origin, MeasureTarget.At(new(token.X, token.Y))))
                yield return new("token", token.Id);
    }

    private void RemoveAttackConditions(RuleBatchContext rules, FigureView figure, string[] conditions, string? audience)
    {
        var removed = figure.Conditions.Intersect(conditions).ToArray();
        if (removed.Length == 0 || figure.Defeated || figure.IsWithdrawn)
            return;
        foreach (var condition in removed)
            FigureDamage.RemoveCondition(rules, figure.Id, condition);
        rules.Log("attack.condition", $"{figure.Label} 弃置 {ConditionNames(removed)}", audience);
    }

    private void RecoverFromAttack(RuleBatchContext rules, string attackerId, AttackOutcome outcome,
        string[] added, string? audience)
    {
        var figure = FigureDamage.RequireFigure(board, attackerId);
        var next = FigureDamage.RecoverDamage(rules, attackerId, outcome.RecoverDamage);
        if (outcome.RecoverStrain > 0 && FigureDamage.Endurance(room, board, figure) is not null)
            next = FigureDamage.ChangeStrain(rules, attackerId, StrainMode.Recover, outcome.RecoverStrain);
        if (next.Damage != figure.Damage || next.Strain != figure.Strain)
            rules.Log("attack.recover", $"{figure.Label} 恢复 {figure.Damage - next.Damage} 点伤害和 {figure.Strain - next.Strain} 点疲劳", audience);
        AddAttackConditions(rules, next, added, audience);
    }

    private void ApplyAttackDamage(RuleBatchContext rules, AttackTarget target, int damage, string[] conditions,
        string source, string? audience)
    {
        audience = StoryVisibility.Intersect(audience, AttackAudience(CurrentAttack.AttackerId, target));
        if (target.Kind != "figure")
        {
            if (target.Kind == "token" && !board.Tokens.Any(token => token.Id == target.Id))
                return;
            var (token, door, state) = RequireObject(target);
            var label = ChangeDamage(token, door, state, damage);
            rules.Log("attack.damage", $"{label} 受到 {damage} 点{source}伤害", audience);
            return;
        }

        if (board.Figures.Find(figure => figure.Id == target.Id) is not { } figure || !IsAttackFigure(figure))
            return;

        rules.Log("attack.damage", $"{figure.Label} 受到 {damage} 点{source}伤害", audience);
        AddAttackConditions(rules, figure, conditions, audience);
        FigureDamage.ApplyDamage(rules, figure.Id, damage, audience);
    }

    private void AddAttackConditions(RuleBatchContext rules, FigureView figure, string[] conditions, string? audience)
    {
        var added = conditions.Except(figure.Conditions).ToArray();
        foreach (var condition in added)
            FigureDamage.AddCondition(rules, figure.Id, condition);
        if (added.Length > 0)
            rules.Log("attack.condition", $"{figure.Label} 获得 {ConditionNames(added)}", audience);
    }
}
