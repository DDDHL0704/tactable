using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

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

        GroupAttachments.SetOwner(board, group, owner, batch);

        var label = owner == "neutral" ? "中立" : room.Seats[owner].Label;
        return new(action.Type, $"{group.Label} 的控制方改为{label}",
            StoryVisibility.CanSeeGroup(board, group.Id, "p2") ? null : "p1");
    }

    // 换部署牌：棋子留在原地，伤害、状态、激活标记和组编号都不变，只改对应的单位定义。
    private StoryLog ChangeGroupUnit(StoryAction action)
    {
        var groupId = state.Groups.GetValueOrDefault(action.GroupRef!);
        var index = board.Groups.FindIndex(group => group.Id == groupId);
        if (index < 0 || !board.Figures.Any(figure => figure.GroupId == groupId && IsDeployed(figure)))
            return new(action.Type, "该组没有在场棋子，不换部署牌", "p1");

        var group = board.Groups[index];
        var unit = room.Package.Units.Single(unit => unit.Id == action.UnitDefId);
        var label = ContentName.Display(unit.Name, unit.NameZh);
        for (var i = 0; i < board.Figures.Count; i++)
        {
            var figure = board.Figures[i];
            if (figure.GroupId != groupId)
                continue;

            // 剧本加的生命跟着留下，效果加的生命按新单位重算。
            int? health = figure.Health is { } current && !figure.EffectHealthInherited
                ? current - figure.EffectHealthDelta + unit.Health
                    - FigureRules.CurrentFace(ActionEngine.Unit(room, figure), figure.IsWounded).Health
                : null;
            board.Figures[i] = figure with
            {
                UnitDefId = unit.Id, Label = $"{label} {Array.IndexOf(group.FigureIds, figure.Id) + 1}",
                Health = health, EffectHealthDelta = 0, EffectHealthInherited = false
            };
            EffectRuntime.RefreshHealth(room, board, figure.Id);
        }
        board.Groups[index] = group with { UnitDefId = unit.Id, Label = label };
        return new(action.Type, $"{group.Label} 换成 {label} 的部署牌",
            StoryVisibility.CanSeeGroup(board, group.Id, "p2") ? null : "p1");
    }

    private StoryLog? ReplaceFigure(StoryAction action, string? timing, Cell? selected = null, bool turn = false)
    {
        if (action.DefId is { } tokenDefinition)
            return ReplaceFigureWithToken(action, tokenDefinition);

        var sourceToken = action.SourceTokenRef is { } tokenRef ? ObjectToken(tokenRef) : null;
        var sourceGroupId = action.SourceTokenRef is null
            ? action.SourceGroupRef is { } sourceRef ? state.Groups.GetValueOrDefault(sourceRef) : InteractingGroupId
            : null;
        var sourceGroup = board.Groups.Find(group => group.Id == sourceGroupId);
        var source = sourceGroup?.FigureIds is [var sourceId]
            ? board.Figures.Find(figure => figure.Id == sourceId && IsDeployed(figure)) : null;
        if (sourceToken is null && (source is null || sourceGroup!.HeroId is not null))
            throw new OperationError("替换需要在场的单棋子剧情单位或标记物");
        if (sourceToken is not null && sourceGroup is not null)
            throw new OperationError("替换来源只能指定单位或标记物");

        var definition = script.Setup!.Groups.Single(group => group.Ref == action.GroupRef);
        var destination = board.Groups.Find(group => group.Id == state.Groups.GetValueOrDefault(definition.Ref));
        if (sourceGroup is not null && destination?.Id == sourceGroup.Id)
            throw new OperationError("不能用部署组替换自身");

        var active = board.Activation;
        var transfersActivation = sourceGroup is not null && active is not null && active.GroupId == sourceGroup.Id;
        var targetOwner = action.Owner ?? destination?.Owner ?? definition.Seat;
        if (transfersActivation && active!.Seat != targetOwner)
            throw new OperationError("只能把剩余行动交给同方棋子");

        // 替换也可能首次创建预留组，要一起登记剧情属性并刷新生命。
        destination ??= GetOrCreateStoryGroup(definition);

        var targetIndex = board.Figures.FindIndex(figure => figure.Id == destination.FigureIds.Single());
        var target = board.Figures[targetIndex];
        if (turn)
            target = target with { W = target.H, H = target.W };
        if (target.Defeated || target.IsWithdrawn || state.EvacuatedFigures.Contains(target.Id))
            throw new OperationError("替换的棋子已离场");

        // 已在场的棋子可以在原位接手激活。新棋子使用被替换棋子的落点。
        var cell = new Cell(target.X ?? source?.X ?? sourceToken!.X, target.Y ?? source?.Y ?? sourceToken!.Y);
        var occupied = board.Figures.Where(figure => figure.Id != source?.Id && figure.Id != target.Id && IsDeployed(figure))
            .SelectMany(figure => Footprint(figure, figure.X!.Value, figure.Y!.Value)).ToHashSet();
        // 被替换的中立标记会离场，不能挡住接替它的棋子。
        var landing = sourceToken is null ? board : board with { Tokens = [.. board.Tokens.Where(token => token.Id != sourceToken.Id)] };
        if (TableGeometry.NeutralCells(landing, room.Package) is { } neutral)
            occupied.UnionWith(neutral.Select(cell => (cell.X, cell.Y)));
        if (selected is not null || target.X is null && target.W != target.H || Footprint(target, cell.X, cell.Y).Any(point =>
                !PackageValidation.IsPlayableCell(board.Map, point.X, point.Y) || occupied.Contains(point)))
        {
            // 落点站着别的棋子时改放最近的空格。规则参考手册第 19 页，一样近的由控制这枚棋子的玩家选。
            if (selected is null)
            {
                var others = landing with { Figures = [.. board.Figures.Where(figure => figure.Id != source?.Id)] };
                var nearest = StoryPlacement.NearestDeploymentCells(room, others, target with { Owner = targetOwner }, [cell], [], 0);
                if (nearest.Length == 0)
                    throw new OperationError("替换的棋子无法放入指定位置");
                if (nearest.Length > 1)
                {
                    var label = GroupDisplay.InSentence(room, board, target);
                    AskPlacement(targetOwner == "p2" ? "p2" : "p1", $"{label}落在最近的哪格？", [], [], nearest.Select(fit => fit.Cell).ToArray(), timing,
                        figurePlacement: new(target.Id, label, 1, 1, []), poses: nearest.Select(fit => fit.Option(target.W)).ToArray(),
                        hideOptionCount: !StoryVisibility.CanSeeGroup(board, target.GroupId, null)
                            || sourceToken is not null && !StoryVisibility.CanSeeToken(state, sourceToken.Id, null));
                    return null;
                }
                target = nearest[0].Orient(target);
                selected = nearest[0].Cell;
            }
            cell = selected.Value;
        }

        var audience = sourceToken is not null ? state.Tokens[sourceToken.Id].Audience
            : StoryVisibility.CanSeeGroup(board, sourceGroup!.Id, "p2") ? null : "p1";
        board.Figures[targetIndex] = target with { X = cell.X, Y = cell.Y };
        if (target.Owner != targetOwner)
        {
            board.Groups[board.Groups.FindIndex(group => group.Id == destination.Id)] = destination with { Owner = targetOwner };
            board.Figures[targetIndex] = board.Figures[targetIndex] with { Owner = targetOwner };
        }
        state.UnrevealedReserveGroups.Remove(destination.Id);
        if (sourceToken is not null)
            RemoveStoryToken(sourceToken, "removed", null);
        else
        {
            state.UnrevealedReserveGroups.Remove(sourceGroup!.Id);
            board.Figures.Remove(source!);
            GroupAttachments.Return(board, sourceGroup.Id, batch);
            board.Groups.Remove(sourceGroup);
        }

        if (source is not null)
        foreach (var token in board.Tokens.Where(token => board.Interaction.Carriers.GetValueOrDefault(token.Id) == source.Id).ToArray())
            BoardActions.ChangeTokenCarrier(board, token, new(token.Id, cell, target.Id));
        if (source is not null && interactingFigureId == source.Id)
            interactingFigureId = target.Id;
        if (source is not null && interacted == source.Id)
            interacted = target.Id;
        if (transfersActivation)
        {
            // 保留激活编号，互动的行动扣减和待选续跑仍引用同次激活。
            board.Activation = active! with { GroupId = destination.Id, FigureId = target.Id, DoneFigureIds = [] };
        }
        return new(action.Type, sourceToken is null
            ? $"用 {target.Label} 替换 {source!.Label}" : $"用 {target.Label} 替换标记物", audience);
    }

    private StoryLog ReplaceFigureWithToken(StoryAction action, string definitionId)
    {
        var sourceRef = action.SourceGroupRef ?? action.GroupRef;
        var sourceGroupId = sourceRef is { } reference ? state.Groups.GetValueOrDefault(reference) : InteractingGroupId;
        var sourceGroup = board.Groups.Find(group => group.Id == sourceGroupId);
        var sourceId = sourceGroup?.FigureIds is [var figureId] ? figureId : null;
        var currentSource = sourceId is null ? null : board.Figures.Find(figure => figure.Id == sourceId);
        var source = currentSource is { } figure && IsDeployed(figure) ? figure
            : currentSource is { Defeated: true } defeated
                ? previousFigures?.FirstOrDefault(figure => figure.Id == defeated.Id && IsDeployed(figure))
                : null;
        if (source is null || sourceGroup!.HeroId is not null)
            throw new OperationError("替换需要一组在场或刚被击败的单棋子剧情单位");

        var token = board.Tokens.Find(item => state.Tokens.GetValueOrDefault(item.Id)?.Ref == action.Ref);
        if (token is not null)
            throw new OperationError("目标标记物已在桌上");
        var audience = action.Audience ?? (StoryVisibility.CanSeeGroup(board, sourceGroup.Id, "p2") ? null : "p1");
        PlaceToken(action.Ref, definitionId, source.X!.Value, source.Y!.Value, action.FaceUp ?? true, audience, default);
        BoardActions.DropCarriedTokens(board, currentSource!);
        board.Figures.Remove(currentSource!);
        state.UnrevealedReserveGroups.Remove(sourceGroup.Id);
        GroupAttachments.Return(board, sourceGroup.Id, batch);
        board.Groups.Remove(sourceGroup);
        return new(action.Type, "用标记物替换剧情棋子", audience);
    }
}
