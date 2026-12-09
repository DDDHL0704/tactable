using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    internal static bool CanConfirmDefeat(FigureView figure, PackageDef package)
    {
        if (figure.Damage == 0 || figure.Defeated || figure.IsWithdrawn)
            return false;
        var unit = package.Units.FirstOrDefault(unit => unit.Id == figure.UnitDefId);
        var health = unit is null ? 0 : EffectiveHealth(figure, unit);
        return health > 0 && figure.Damage >= health;
    }

    private static int EffectiveHealth(FigureView figure, UnitDef unit) =>
        figure.Health ?? (figure.IsWounded ? unit.Wounded?.Health : null) ?? unit.Health;

    private string ConfirmDefeat()
    {
        var index = Index(board.Figures, input.Text("figureId"), figure => figure.Id, "棋子");
        var figure = board.Figures[index];
        if (!StoryVisibility.CanSeeFigure(board, figure.Id, seat) || !CanConfirmDefeat(figure, room.Package))
            throw new OperationError("这个棋子没有待确认的击败");
        if (board.Story?.HeroGroups.Contains(figure.GroupId) == true)
            return figure.IsWounded ? WithdrawHero(index) : WoundHero(index);

        board.Figures[index] = RemoveDefeatedFigure(figure);
        StatusDeployment.RecordDefeatedUniqueGroup(board, room.Package, figure.GroupId);
        return $"击败 {figure.Label}，移出地图";
    }

    private static FigureView RemoveDefeatedFigure(FigureView figure) =>
        figure with { X = null, Y = null, Damage = 0, Conditions = [], Defeated = true };

    private string WoundHero(int index)
    {
        var figure = board.Figures[index];
        var unit = Find(room.Package.Units, figure.UnitDefId, def => def.Id, "单位");
        var healthBonus = checked(EffectiveHealth(figure, unit) - unit.Health);
        var health = checked((unit.Wounded?.Health ?? unit.Health) + healthBonus);
        if (health <= 0)
            throw new OperationError("英雄生命上限必须大于零");
        var endurance = unit.Wounded?.Strain ?? unit.Strain;
        var flags = new Dictionary<string, bool>(figure.Flags) { ["wounded"] = true };
        board.Figures[index] = figure with
        {
            Damage = 0,
            Health = unit.Wounded?.Health is not null || figure.Health is not null ? health : null,
            Strain = endurance is { } limit ? Math.Min(figure.Strain, limit) : figure.Strain,
            Flags = flags
        };

        EndWoundedActivation(figure);
        return $"{figure.Label} 负伤";
    }

    private void EndWoundedActivation(FigureView figure)
    {
        if (board.Activation?.FigureId != figure.Id)
            return;
        var index = GroupIndex(figure.GroupId);
        var group = board.Groups[index];
        UpdateActivations(board, index, group.ActivationTokens, group.ActivationsUsed + 1);
        board.Activation = null;
    }

    private string WithdrawHero(int index)
    {
        var figure = board.Figures[index];
        var flags = new Dictionary<string, bool>(figure.Flags) { ["wounded"] = true, ["withdrawn"] = true };
        board.Figures[index] = RemoveDefeatedFigure(figure) with { Flags = flags };
        DisableWithdrawnHero(board, figure.GroupId);
        return $"{figure.Label} 退出";
    }

    private static void DisableWithdrawnHero(BoardState board, string groupId)
    {
        var index = board.Groups.FindIndex(group => group.Id == groupId);
        if (index >= 0)
            UpdateActivations(board, index, 0, 0);
        CampaignCards.DisableHero(board, groupId);
    }

    internal static void RepairLegacyWithdrawals(BoardState board)
    {
        if (board.Story is not { } story)
            return;
        for (var index = 0; index < board.Figures.Count; index++)
        {
            var figure = board.Figures[index];
            if (figure.IsWithdrawn && story.HeroGroups.Contains(figure.GroupId))
            {
                // 旧房间的退出操作只记录旗标。
                board.Figures[index] = RemoveDefeatedFigure(figure);
                DisableWithdrawnHero(board, figure.GroupId);
            }
        }
    }
}
