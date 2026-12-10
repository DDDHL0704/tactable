using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;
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
        var blast = outcome.Blast is null ? [] : BlastTargets(state.Position.Target, state.Position.Cell, 1).ToArray();

        // 旧批次的专注已在掷骰时弃置，空快照只处理当前的隐匿。
        var conditions = state.AttackConditions ?? new(new(ConditionRollRole.Attack), []);
        FigureConditionHooks.ResolveRoll(rules, state.AttackerId, conditions, audience);

        var attackerConditions = outcome.Conditions.Where(condition => condition.Target == AttackConditionTarget.Attacker)
            .Select(condition => condition.Id).ToArray();
        var defenderConditions = outcome.Conditions.Where(condition => condition.Target == AttackConditionTarget.Defender)
            .Select(condition => condition.Id).ToArray();
        if (attacker is not null && IsAttackFigure(attacker))
            RecoverFromAttack(rules, attacker.Id, outcome, attackerConditions, audience);
        var damageSuffered = 0;
        if (outcome.Damage > 0)
        {
            ApplyDeferredAttackConditions(rules, target, audience);
            damageSuffered = ApplyAttackDamage(rules, target, outcome.Damage, defenderConditions, "攻击", audience);
            ApplyEffectAreaDamage(rules, outcome.Accuracy, audience);
        }
        if (outcome.Blast is { } explosion)
            foreach (var adjacent in blast)
                ApplyAttackDamage(rules, adjacent, explosion.DamagePerTarget, [], "爆破", audience);
        if (outcome.Cleave is { } sweep && cleave is not null)
            ApplyAttackDamage(rules, cleave, sweep.DamagePerTarget, [], "顺劈", audience);

        UpdateAttackRoll(roll with { Applied = true, Seed = Convert.ToHexStringLower(state.Seed) });
        rules.Log(RuleTiming.AttackAfter, $"{roll.Label}，{resolution.SummaryZh}", audience);
        rules.Story?.AfterOperation(room.Board, seat);
        var window = AttackWindow();
        window.Values!.Add("attack.damageSuffered", JsonSerializer.SerializeToElement(damageSuffered));
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, state.Id, window);
        board.Attack = null;
    }

    private IEnumerable<AttackTarget> BlastTargets(AttackTarget center, Cell? cell, int radius)
    {
        if (cell is null)
            yield break;

        var centerTokenId = center.Kind == "token" ? center.Id : null;
        var geometry = TableGeometry.For(board, room.Package, ignoredTokenId: centerTokenId);
        var origin = MeasureTarget.At(cell.Value);
        foreach (var figure in board.Figures)
            if ((center.Kind != "figure" || figure.Id != center.Id) && CanBeAttacked(figure)
                && StoryVisibility.CanSeeGroup(board, figure.GroupId, seat)
                && (centerTokenId is not null && Occupies(figure, cell.Value)
                    || InRange(geometry, MeasureTarget.ForFigure(figure.Id))))
                yield return new("figure", figure.Id);

        foreach (var token in board.Tokens)
        {
            if (token.Id == centerTokenId || !token.Health.HasValue
                || board.Story is not null && !StoryVisibility.CanSeeToken(board.Story, token.Id, seat))
                continue;
            var tokenCell = new Cell(token.X, token.Y);
            var targetGeometry = TableGeometry.TokenTerrain(board, room.Package, token) == "#"
                ? TableGeometry.For(board, room.Package, ignoredTokenId: centerTokenId, ignoredTargetTokenId: token.Id)
                : geometry;
            if (center.Kind == "figure" && tokenCell == cell.Value || InRange(targetGeometry, MeasureTarget.At(tokenCell)))
                yield return new("token", token.Id);
        }

        var doors = DoorObjects.Groups(room, board);
        foreach (var (id, state) in board.DoorObjects)
            if (state.Health.HasValue && DoorObjects.Find(board, doors, id) is { } door
                && !DoorObjects.IsOpen(board, door) && DoorObjects.Cells(board, door).Any(InDoorRange))
                yield return new("door", id);

        bool InRange(BoardGeometry targetGeometry, MeasureTarget target) =>
            targetGeometry.Distance(origin, target) is { } distance && distance <= radius && (radius > 1 || distance > 0);

        // 门在边上。数到与门共边的格后，再数一步到门。
        bool InDoorRange(Cell doorCell) => doorCell == cell.Value || radius > 1
            && geometry.Distance(origin, MeasureTarget.At(doorCell)) is { } distance && distance < radius;
    }

    private void ApplyEffectAreaDamage(RuleBatchContext rules, int accuracy, string? audience)
    {
        var position = CurrentAttack.Position!;
        var cleaveTargets = CleaveCandidates(accuracy).Select(candidate => candidate.Target).ToHashSet();
        foreach (var output in TakeAttackOutputs(rules, "blast", "cleave"))
        {
            var args = output.Arguments;
            var id = args["targetId"].GetString()!;
            var damage = args["amount"].GetInt32();
            if (damage == 0)
                continue;
            if (output.Type == "cleave")
            {
                var target = new AttackTarget("figure", id);
                if (cleaveTargets.Contains(target))
                    ApplyAttackDamage(rules, target, damage, [], "顺劈", audience);
                continue;
            }

            var (center, cell) = id == position.Target.Id ? (position.Target, position.Cell)
                : board.Figures.Find(figure => figure.Id == id) is { X: { } x, Y: { } y } ? (new AttackTarget("figure", id), new Cell(x, y))
                : (new AttackTarget("token", id), args.TryGetValue("targetCell", out var rawCell) ? rawCell.Deserialize<Cell>(Database.Json) : (Cell?)null);
            foreach (var target in BlastTargets(center, cell, args["radius"].GetInt32()).ToArray())
                ApplyAttackDamage(rules, target, damage, [], "爆破", audience);
        }
    }

    private void ApplyDeferredAttackConditions(RuleBatchContext rules, AttackTarget target, string? audience)
    {
        if (target.Kind != "figure" || board.Figures.Find(figure => figure.Id == target.Id) is not { } figure)
            return;
        foreach (var output in TakeAttackOutputs(rules, "attackCondition"))
        {
            var args = output.Arguments;
            if (args["targetId"].GetString() != target.Id)
                continue;
            var id = args["conditionId"].GetString()!;
            var before = FigureDamage.Conditions(board, figure);
            var after = FigureDamage.AddCondition(rules, figure.Id, id);
            if (after.Conditions.Contains(id) && before.All(item => item.Id != id))
            {
                if (args["scope"].GetString() is { } scope && args["period"].GetString() is { } period)
                {
                    var added = FigureDamage.Conditions(board, after).Single(item => item.Id == id);
                    board.Effects.TimedConditions.Add(new(figure.Id, added.InstanceId, scope, period));
                }
                rules.Log("attack.condition", $"{figure.Label} 获得 {ConditionNames([id])}", audience);
            }
            figure = after;
        }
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

    private int ApplyAttackDamage(RuleBatchContext rules, AttackTarget target, int damage, string[] conditions,
        string source, string? audience)
    {
        audience = StoryVisibility.Intersect(audience, AttackAudience(CurrentAttack.AttackerId, target));
        if (target.Kind != "figure")
        {
            if (target.Kind == "token" && !board.Tokens.Any(token => token.Id == target.Id))
                return 0;
            var (token, door, state) = RequireObject(target);
            var label = ChangeDamage(token, door, state, damage);
            rules.Log("attack.damage", $"{label} 受到 {damage} 点{source}伤害", audience);
            return damage;
        }

        if (board.Figures.Find(figure => figure.Id == target.Id) is not { } figure || !CanBeAttacked(figure))
            return 0;

        var suffered = FigureDamage.SufferedDamage(figure, room.Package, damage);
        if (suffered == 0)
            return 0;

        rules.Log("attack.damage", $"{figure.Label} 受到 {suffered} 点{source}伤害", audience);
        AddAttackConditions(rules, figure, conditions, audience);
        FigureDamage.ApplyDamage(rules, figure.Id, suffered, audience);
        return suffered;
    }

    private void AddAttackConditions(RuleBatchContext rules, FigureView figure, string[] conditions, string? audience)
    {
        if (figure.IsIncapacitated)
            return;
        foreach (var condition in conditions.Except(figure.Conditions))
            FigureDamage.AddCondition(rules, figure.Id, condition);
        var current = board.Figures.Find(item => item.Id == figure.Id)!;
        var added = current.Conditions.Except(figure.Conditions).ToArray();
        if (added.Length > 0)
            rules.Log("attack.condition", $"{figure.Label} 获得 {ConditionNames(added)}", audience);
    }
}
