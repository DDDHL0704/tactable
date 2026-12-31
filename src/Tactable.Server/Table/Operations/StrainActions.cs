using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private string ChangeStrain()
    {
        var figure = VisibleRuleFigure();
        var amount = input.Int("amount");
        if (amount <= 0)
            throw new OperationError("疲劳数量须为正整数");

        var (mode, verb) = input.Text("mode") switch
        {
            "pay" => (StrainMode.Pay, "支付"),
            "suffer" => (StrainMode.Suffer, "承受"),
            "recover" => (StrainMode.Recover, "恢复"),
            _ => throw new OperationError("疲劳模式无效")
        };
        var changed = FigureDamage.AdjustStrain(room, board, rules, figure, mode, amount);
        rules?.NoteFigure(figure, changed);
        return StrainDescription(figure, changed, $"{verb} {amount} 点疲劳");
    }

    private string RestFigure()
    {
        var figure = ActiveRuleFigure("英雄须在自己的激活中花 1 个行动休息");
        if (!FigureDamage.IsHero(room, board, figure))
            throw new OperationError("只能让本方英雄休息");

        var changed = FigureDamage.Rest(room, board, figure, rules?.Story?.RestRecoversDamage ?? true);
        rules?.NoteFigure(figure, changed);
        var description = StrainDescription(figure, changed, "休息（花费 1 个行动）");
        if (ActionEngine.RestCost(room, board) is not { } cost)
            return description;

        // 行动入口已经校验余额。扣款与恢复同批，休息后效果读到扣款后的余额。
        var index = board.Trackers.FindIndex(tracker => tracker.Id == cost.TrackerId);
        var tracker = board.Trackers[index];
        var updated = ModePreset.SetTracker(room, board, index, tracker.Value - cost.Amount, rules, "休息");
        var detail = $"{tracker.Name} {tracker.Value} → {updated.Value}";
        if (StoryVisibility.PaymentAudience(room, tracker) is not { } audience)
            return $"{description}，{detail}";
        rules!.Log("tracker.adjust", $"休息扣费，{detail}。", audience);
        return description;
    }

    private string DiscardFigureCondition()
    {
        var figure = ActiveRuleFigure("须在本方棋子的激活中花 1 个行动弃置状态");
        var conditionId = input.Text("conditionId");
        var changed = FigureConditionHooks.Discard(board, room.Package, figure, conditionId);
        rules?.NoteFigure(figure, changed);
        FigureConditionHooks.NotifyConditionChange(rules, figure, conditionId, applied: false);
        CardAudience = FigureDamage.Audience(board, figure.Id);
        return $"{GroupDisplay.InSentence(room, board, figure)}弃置{FigureConditionHooks.ConditionName(room.Package, conditionId)}";
    }

    private FigureView ActiveRuleFigure(string error)
    {
        var figure = VisibleRuleFigure();
        var activation = CurrentActivation();
        if (figure.Owner != seat || activation.FigureId != figure.Id || activation.ActionsLeft <= 0
            || !ActiveGroupFigures(board, activation).Any(item => item.Id == figure.Id))
            throw new OperationError(error);
        return figure;
    }

    private FigureView VisibleRuleFigure()
    {
        var figureId = input.Text("figureId");
        if (!StoryVisibility.CanSeeFigure(board, figureId, seat))
            throw new OperationError("找不到棋子");
        return FigureDamage.RequireFigure(board, figureId);
    }

    private string StrainDescription(FigureView before, FigureView after, string action)
    {
        var text = $"{GroupDisplay.InSentence(room, board, before)}{action}";
        if (after.Strain != before.Strain)
            text += $"，疲劳 {before.Strain} → {after.Strain}";
        if (after.Damage != before.Damage)
            text += $"，伤害 {before.Damage} → {after.Damage}";
        return text;
    }
}
