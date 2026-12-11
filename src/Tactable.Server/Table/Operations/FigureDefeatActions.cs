using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    internal static bool CanConfirmDefeat(FigureView figure, PackageDef package) =>
        FigureDamage.CanConfirmDefeat(figure, package);

    private string ConfirmDefeat()
    {
        var figureId = input.Text("figureId");
        var index = Index(board.Figures, figureId, figure => figure.Id, "棋子");
        var figure = board.Figures[index];
        if (!StoryVisibility.CanSeeFigure(board, figure.Id, seat) || !CanConfirmDefeat(figure, room.Package))
            throw new OperationError("这个棋子没有待确认的击败");

        var result = FigureDamage.ResolveDefeat(room, board, figure, board.Story?.HeroGroups.Contains(figure.GroupId) == true);
        if (result.Kind == FigureDefeatKind.Defeated && GroupAttachments.LastDefeated(board, figure.GroupId))
            GroupAttachments.Return(board, figure.GroupId);
        EndLegacyDefeatActivation(result);
        DropAfterManualDefeat(figure);
        return FigureDamage.DescribeDefeat(result);
    }

    private string DefeatFigure(bool defeated)
    {
        var figureId = input.Text("figureId");
        if (!StoryVisibility.CanSeeFigure(board, figureId, seat))
            throw new OperationError("找不到棋子");
        var index = Index(board.Figures, figureId, figure => figure.Id, "棋子");
        var figure = board.Figures[index];
        if (figure.IsWithdrawn && board.Story?.HeroGroups.Contains(figure.GroupId) == true)
            throw new OperationError("英雄已退出任务");
        if (defeated && CanConfirmDefeat(figure, room.Package))
            return ConfirmDefeat();
        FigureDamage.SetDefeated(room, board, figure, defeated);
        if (defeated)
        {
            if (GroupAttachments.LastDefeated(board, figure.GroupId))
                GroupAttachments.Return(board, figure.GroupId);
            DropAfterManualDefeat(figure);
        }
        return defeated ? $"击败 {figure.Label}，移出地图" : $"恢复 {figure.Label} 到备战区";
    }

    private string WoundHero(int index) => ForceHeroDefeat(index, withdraw: false);

    private string WithdrawHero(int index) => ForceHeroDefeat(index, withdraw: true);

    private string ForceHeroDefeat(int index, bool withdraw)
    {
        var figure = board.Figures[index];
        var result = FigureDamage.ForceHeroDefeat(room, board, figure, withdraw);
        EndLegacyDefeatActivation(result);
        DropAfterManualDefeat(figure);
        return FigureDamage.DescribeDefeat(result);
    }

    private void DropAfterManualDefeat(FigureView figure)
    {
        if (rules is null)
            return;
        var ids = CarriedTokens(board, figure.Id);
        if (ids.Length > 0 && OccupiedCells(board, figure) is { Length: > 0 } cells)
            DropOrAsk(rules, figure.Id, figure.Owner, ids, cells);
    }

    // 手动确认和旧 flags 修正沿用原来的激活兼容处理。规则伤害只入队。
    private void EndLegacyDefeatActivation(FigureDefeatResult result)
    {
        if (!result.EndActivation || result.Kind == FigureDefeatKind.Defeated)
            return;
        if (result.Kind == FigureDefeatKind.Wounded)
        {
            var index = GroupIndex(result.Figure.GroupId);
            var group = board.Groups[index];
            UpdateActivations(board, index, group.ActivationTokens, group.ActivationsUsed + 1);
        }
        board.Activation = null;
    }

    internal static void RepairLegacyWithdrawals(BoardState board) => FigureDamage.RepairLegacyWithdrawals(board);
}
