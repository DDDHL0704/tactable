using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private FigureView? FigureTarget() => Target(legal: item => item.Figure is not null)?.Figure;

    private void LogFigureResult(FigureView figure, string detail, string type = "effect.result") =>
        rules.Log(type, $"{EffectLabel}，{GroupDisplay.Figure(Board, figure)} {detail}",
            Stories.StoryVisibility.Intersect(Audience, FigureDamage.Audience(Board, figure.Id)));

    private void Damage()
    {
        if (Target(legal: item => item.Figure is not null || item.Kind == "damageable") is not { } target)
            return;
        var amount = Number("amount");
        if (target.Figure is { } figure)
        {
            var suffered = figure.IsIncapacitated ? 0 : FigureDamage.SufferedDamage(figure, rules.Room.Package, amount);
            FigureDamage.ApplyDamage(rules, figure.Id, amount, Audience);
            LogFigureResult(figure, $"结算 {amount} 点伤害，实际承受 {suffered} 点。");
        }
        else
            new BoardActions(rules.Room, Board, Seat, default).ApplyEffectTokenDamage(target.Id, amount);
        state.Changed = true;
    }

    private void SufferStrain()
    {
        if (FigureTarget() is not { } figure)
            return;
        var amount = Number("amount");
        var changed = FigureDamage.ChangeStrain(rules, figure.Id, StrainMode.Suffer, amount);
        LogFigureResult(figure, $"结算 {amount} 点疲劳，疲劳 {figure.Strain} → {changed.Strain}，伤害 {figure.Damage} → {changed.Damage}。");
        state.Changed = true;
    }

    private void Recover()
    {
        var resource = ArgText("resource");
        var target = Target(legal: item => item.Figure is { } figure &&
            (resource != "strain" || FigureDamage.Endurance(rules.Room, Board, figure) is not null));
        if (target?.Figure is not { } figure)
            return;
        var amount = Number("amount");
        if (resource is "strain" or "both" && FigureDamage.Endurance(rules.Room, Board, figure) is not null)
        {
            // 疲劳恢复入口会把剩余额度转成伤害恢复，这里让 resource 决定恢复哪一项。
            FigureDamage.ChangeStrain(rules, figure.Id, StrainMode.Recover, Math.Min(figure.Strain, amount));
        }
        if (resource is "damage" or "both")
            FigureDamage.RecoverDamage(rules, figure.Id, amount);
        var changed = FigureDamage.RequireFigure(Board, figure.Id);
        LogFigureResult(figure, $"恢复上限 {amount}，疲劳 {figure.Strain} → {changed.Strain}，伤害 {figure.Damage} → {changed.Damage}。");
        state.Changed = true;
    }

    private void SetConditionImmunity()
    {
        if (FigureTarget() is not { } figure)
            return;
        var immune = Board.FigureConditions.ImmuneFigureIds;
        state.Changed |= Read<bool>("enabled") ? immune.Add(figure.Id) : immune.Remove(figure.Id);
    }

    private void ApplyCondition()
    {
        if (FigureTarget() is not { IsIncapacitated: false } figure)
            return;
        var id = ArgText("conditionId")!;
        if (state.Trigger.Timing is RuleTiming.AttackSurgeSpend or RuleTiming.AttackSurgeResolve
            && figure.Id == Reference("attack.target") && Reference("attack.targetKind") == "figure")
        {
            var attackDuration = Read<DurationSpec>("duration");
            Output("attackCondition", ("targetId", figure.Id), ("conditionId", id),
                ("scope", attackDuration?.Type), ("period", attackDuration is null ? null : Period(attackDuration.Type)));
            return;
        }
        var previous = FigureDamage.Conditions(Board, figure);
        var changed = FigureDamage.AddCondition(rules, figure.Id, id);
        if (ReferenceEquals(changed, figure))
            return;
        FigureConditionHooks.NotifyConditionChange(rules, changed, id, applied: true);
        LogFigureResult(figure, $"获得{FigureConditionHooks.ConditionName(rules.Room.Package, id)}。");
        if (Read<DurationSpec>("duration") is { } duration && previous.All(condition => condition.Id != id))
        {
            if (duration.Amount is > 1)
                throw new OperationError("状态只支持持续一个周期");
            var applied = FigureDamage.Conditions(Board, changed).Single(condition => condition.Id == id);
            Board.Effects.TimedConditions.Add(new(figure.Id, applied.InstanceId, duration.Type, Period(duration.Type)));
        }
        state.Changed = true;
    }

    private void RemoveCondition()
    {
        if (FigureTarget() is not { } figure)
            return;
        var id = ArgText("conditionId")!;
        var changed = FigureDamage.RemoveCondition(rules, figure.Id, id);
        if (!ReferenceEquals(changed, figure))
        {
            FigureConditionHooks.NotifyConditionChange(rules, changed, id, applied: false);
            LogFigureResult(figure, $"弃置{FigureConditionHooks.ConditionName(rules.Room.Package, id)}。");
        }
        state.Changed = true;
    }

    private void RemoveAllConditions()
    {
        if (FigureTarget() is not { } figure)
            return;
        var conditions = FigureDamage.Conditions(Board, figure);
        foreach (var condition in conditions)
        {
            FigureDamage.RemoveCondition(rules, figure.Id, condition.Id);
            FigureConditionHooks.NotifyConditionChange(rules, figure, condition.Id, applied: false);
        }
        Board.Effects.TimedConditions.RemoveAll(item => item.FigureId == figure.Id);
        if (conditions.Length > 0)
        {
            LogFigureResult(figure, $"移除全部状态（{conditions.Length} 项）。");
            state.Changed = true;
        }
    }

    private void Defeat()
    {
        if (FigureTarget() is not { } figure)
            return;
        var health = FigureRules.CurrentHealth(figure, FigureDamage.Unit(rules.Room.Package, figure));
        if (health <= 0)
            throw new OperationError("没有生命值的棋子不能被击败");
        FigureDamage.ApplyDamage(rules, figure.Id, Math.Max(1, health - figure.Damage), Audience);
        state.Changed = true;
    }
}

internal static partial class EffectRuntime
{
    private static void ExpireConditions(BoardState board)
    {
        var expired = board.Effects.TimedConditions.Where(item => item.Period != Period(board, item.Scope)).ToArray();
        foreach (var item in expired)
        {
            if (board.Figures.Find(figure => figure.Id == item.FigureId) is { } figure)
            {
                var conditions = FigureDamage.Conditions(board, figure);
                var remaining = conditions.Where(condition => condition.InstanceId != item.InstanceId).ToArray();
                if (remaining.Length != conditions.Length)
                    FigureDamage.SetConditions(board, figure, remaining);
            }
            board.Effects.TimedConditions.Remove(item);
        }
    }
}
