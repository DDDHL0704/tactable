using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    private StoryLog SetGroupOwner(StoryAction action)
    {
        var groupId = state.Groups.GetValueOrDefault(action.GroupRef!);
        var index = board.Groups.FindIndex(group => group.Id == groupId);
        if (index < 0)
            throw new OperationError("找不到要移交控制的剧情部署组");

        var group = board.Groups[index];
        var owner = action.Owner!;
        if (board.Activation is { } active && active.GroupId == group.Id && active.Seat != owner)
            throw new OperationError("请先结束该部署组的激活");

        board.Groups[index] = group with { Owner = owner };
        for (var i = 0; i < board.Figures.Count; i++)
        {
            if (board.Figures[i].GroupId == group.Id)
                board.Figures[i] = board.Figures[i] with { Owner = owner };
        }

        var label = owner == "neutral" ? "中立" : room.Seats[owner].Label;
        return new(action.Type, $"{group.Label} 的控制方改为{label}",
            StoryVisibility.CanSeeGroup(board, group.Id, "p2") ? null : "p1");
    }

    private StoryLog ReplaceFigure(StoryAction action)
    {
        var sourceGroupId = action.SourceGroupRef is { } sourceRef ? state.Groups.GetValueOrDefault(sourceRef) : InteractingGroupId;
        var sourceGroup = board.Groups.Find(group => group.Id == sourceGroupId);
        var source = sourceGroup?.FigureIds is [var sourceId]
            ? board.Figures.Find(figure => figure.Id == sourceId && IsDeployed(figure)) : null;
        if (source is null || sourceGroup!.HeroId is not null)
            throw new OperationError("替换需要一组在场的单棋子剧情单位");

        var definition = script.Setup!.Groups.Single(group => group.Ref == action.GroupRef);
        var destination = board.Groups.Find(group => group.Id == state.Groups.GetValueOrDefault(definition.Ref));
        if (destination?.Id == sourceGroup.Id)
            throw new OperationError("不能用部署组替换自身");

        var active = board.Activation;
        var transfersActivation = active is not null && active.GroupId == sourceGroup.Id;
        if (transfersActivation && active!.Seat != (destination?.Owner ?? definition.Seat))
            throw new OperationError("只能把剩余行动交给同方棋子");

        if (destination is null)
        {
            var unit = room.Package.Units.Single(unit => unit.Id == definition.UnitDefId);
            destination = BoardActions.AddGroup(board, unit, definition.Seat, ContentName.Display(unit.Name, unit.NameZh));
            state.Groups[definition.Ref] = destination.Id;
        }

        var targetIndex = board.Figures.FindIndex(figure => figure.Id == destination.FigureIds.Single());
        var target = board.Figures[targetIndex];
        if (target.Defeated || target.IsWithdrawn || state.EvacuatedFigures.Contains(target.Id))
            throw new OperationError("替换的棋子已离场");

        // 已在场的棋子可以在原位接手激活。新棋子使用被替换棋子的落点。
        var cell = new Cell(target.X ?? source.X!.Value, target.Y ?? source.Y!.Value);
        var occupied = board.Figures.Where(figure => figure.Id != source.Id && figure.Id != target.Id && IsDeployed(figure))
            .SelectMany(figure => Footprint(figure, figure.X!.Value, figure.Y!.Value)).ToHashSet();
        if (Footprint(target, cell.X, cell.Y).Any(point =>
                !PackageValidation.IsPlayableCell(board.Map, point.X, point.Y) || occupied.Contains(point)))
            throw new OperationError("替换的棋子无法放入指定位置");

        var audience = StoryVisibility.CanSeeGroup(board, sourceGroup.Id, "p2") ? null : "p1";
        board.Figures[targetIndex] = target with { X = cell.X, Y = cell.Y };
        state.UnrevealedReserveGroups.Remove(destination.Id);
        state.UnrevealedReserveGroups.Remove(sourceGroup.Id);
        board.Figures.Remove(source);
        GroupAttachments.Return(board, sourceGroup.Id);
        board.Groups.Remove(sourceGroup);

        foreach (var token in board.Tokens.Where(token => board.Interaction.Carriers.GetValueOrDefault(token.Id) == source.Id).ToArray())
            BoardActions.ChangeTokenCarrier(board, token, new(token.Id, cell, target.Id));
        if (interactingFigureId == source.Id)
            interactingFigureId = target.Id;
        if (interacted == source.Id)
            interacted = target.Id;
        if (transfersActivation)
        {
            // 保留激活编号，互动的行动扣减和待选续跑仍引用同次激活。
            board.Activation = active! with { GroupId = destination.Id, FigureId = target.Id, DoneFigureIds = [] };
        }
        return new(action.Type, $"用 {target.Label} 替换 {source.Label}", audience);
    }
}
