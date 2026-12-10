using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private void SetGroupController()
    {
        var (story, group) = ResolveStoryGroup();
        var seat = ArgText("seat")!;
        if (group.Owner == seat)
            return;
        if (story.HeroGroups.Contains(group.Id))
            throw new OperationError("不能改变英雄部署组的控制方");
        if (!StoryVisibility.CanSeeGroup(Board, group.Id, null))
            throw new OperationError("改变控制方前须先公开部署组");
        if (Board.Activation?.GroupId == group.Id
            || Board.Activation?.FigureId is { } current && group.FigureIds.Contains(current)
            || Board.Attack is { } attack && (group.FigureIds.Contains(attack.AttackerId)
                || attack.Position is { Target.Kind: "figure" } position && group.FigureIds.Contains(position.Target.Id)))
            throw new OperationError("请等部署组的激活或攻击结算完毕再改变控制方");

        var index = Board.Groups.IndexOf(group);
        Board.Groups[index] = group with { Owner = seat };
        foreach (var figure in Board.Figures.Where(figure => figure.GroupId == group.Id).ToArray())
            ReplaceFigure(figure with { Owner = seat });
        state.Changed = true;
    }

    private (StoryState Story, GroupView Group) ResolveStoryGroup()
    {
        var story = Board.Story ?? throw new OperationError("当前房间没有剧本部署组");
        var reference = Reference(ArgText("groupRef"))!;
        var id = story.Groups.GetValueOrDefault(reference) ?? reference;
        var group = Board.Groups.Find(item => item.Id == id)
            ?? throw new OperationError($"找不到剧本部署组「{reference}」");
        return (story, group);
    }
}
