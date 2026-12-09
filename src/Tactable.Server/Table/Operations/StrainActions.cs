using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private string ChangeStrain(bool rest = false)
    {
        var index = Index(board.Figures, input.Text("figureId"), figure => figure.Id, "棋子");
        var figure = board.Figures[index];
        if (!StoryVisibility.CanSeeFigure(board, figure.Id, seat))
            throw new OperationError("找不到棋子");

        if (figure.IsWithdrawn)
            throw new OperationError("英雄已退出任务");

        var mode = rest ? "recover" : input.Text("mode");
        var endurance = HeroEndurance(figure);
        if (rest)
        {
            if (endurance is null || figure.Owner != seat)
                throw new OperationError("只能让本方英雄休息");
            var activation = CurrentActivation();
            if (activation.FigureId != figure.Id || activation.ActionsLeft == 0
                || !DeployedActivationFigures(board, activation.GroupId).Any(item => item.Id == figure.Id))
                throw new OperationError("英雄须在自己的激活中花 1 个行动休息");
            board.Activation = activation with { ActionsLeft = activation.ActionsLeft - 1 };
        }

        var amount = rest ? endurance!.Value : input.Int("amount");
        if (!rest && amount <= 0)
            throw new OperationError("疲劳数量须为正整数");

        var damage = figure.Damage;
        var strain = figure.Strain;
        string action;
        switch (mode)
        {
            case "pay":
                if (endurance is null || amount > endurance.Value - strain)
                    throw new OperationError("无法支付疲劳，剩余耐力不足");
                strain += amount;
                action = $"支付 {amount} 点疲劳";
                break;
            case "suffer":
                var accepted = Math.Min(amount, Math.Max(0, (endurance ?? 0) - strain));
                strain += accepted;
                damage = checked(damage + (amount - accepted));
                action = $"承受 {amount} 点疲劳";
                break;
            case "recover":
                if (endurance is null)
                    throw new OperationError("只有战役英雄可以恢复疲劳");
                var removed = Math.Min(strain, amount);
                strain -= removed;
                damage = Math.Max(0, damage - (amount - removed));
                action = rest ? "休息（花费 1 个行动）" : $"恢复 {amount} 点疲劳";
                break;
            default:
                throw new OperationError("疲劳模式无效");
        }

        board.Figures[index] = figure with { Damage = damage, Strain = strain };
        var text = $"{figure.Label} {action}";
        if (strain != figure.Strain)
            text += $"，疲劳 {figure.Strain} → {strain}";
        if (damage != figure.Damage)
            text += $"，伤害 {figure.Damage} → {damage}";
        return text;
    }

    private int? HeroEndurance(FigureView figure)
    {
        if (room.Mode != "campaign" || figure.Owner != "p2"
            || board.Story is { } story && !story.HeroGroups.Contains(figure.GroupId))
            return null;

        var unit = room.Package.Units.Single(unit => unit.Id == figure.UnitDefId);
        return (figure.IsWounded ? unit.Wounded?.Strain : null) ?? unit.Strain;
    }
}
