using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private int GroupIndex(string groupId) => Index(board.Groups, groupId, group => group.Id, "部署组");

    private int OwnGroupIndex(string groupId)
    {
        var index = GroupIndex(groupId);
        if (board.Groups[index].Owner != seat)
            throw new OperationError("只能操作本方部署组");
        return index;
    }

    internal static GroupView UpdateActivations(BoardState board, int index, int tokens, int used)
    {
        var group = board.Groups[index].WithActivations(tokens, Math.Clamp(used, 0, tokens));
        board.Groups[index] = group;
        if (group.Activated && board.Activation?.GroupId == group.Id)
            board.Activation = null;
        return group;
    }

    private string SetActivated()
    {
        var index = GroupIndex(input.Text("groupId"));
        var group = board.Groups[index];
        var delta = input.Bool("activated") ? 1 : -1;
        return UpdateActivations(board, index, group.ActivationTokens, group.ActivationsUsed + delta).ActivationCount;
    }

    private string SetActivationTokens()
    {
        var index = OwnGroupIndex(input.Text("groupId"));
        var tokens = input.Int("tokens");
        if (tokens is < 1 or > 3)
            throw new OperationError("激活标记必须为 1～3 个");
        var group = UpdateActivations(board, index, tokens, board.Groups[index].ActivationsUsed);
        return $"设置 {group.Label} 的激活标记为 {tokens} 个，已用 {group.ActivationsUsed} 个";
    }

    private string StartActivation()
    {
        var group = board.Groups[OwnGroupIndex(input.Text("groupId"))];
        if (!StoryVisibility.CanSeeGroup(board, group.Id, null))
            throw new OperationError("请先公开部署组");
        if (board.Activation is not null)
            throw new OperationError("已有部署组正在激活");
        if (group.Activated)
            throw new OperationError("这个部署组已用完激活标记");
        board.Activation = new(group.Id, seat, 2);
        return $"开始激活 {group.Label}，剩余 2 个行动";
    }

    private ActivationView CurrentActivation()
    {
        var activation = board.Activation ?? throw new OperationError("当前没有激活中的部署组");
        if (activation.Seat != seat)
            throw new OperationError("只能操作本方当前激活");
        return activation;
    }

    private string SetActions()
    {
        var activation = CurrentActivation();
        var actionsLeft = input.Int("actionsLeft");
        if (actionsLeft is < 0 or > 2)
            throw new OperationError("剩余行动必须为 0～2");
        board.Activation = activation with { ActionsLeft = actionsLeft };
        return $"调整 {board.Groups[GroupIndex(activation.GroupId)].Label} 的剩余行动为 {actionsLeft}";
    }

    private string EndActivation()
    {
        var index = GroupIndex(CurrentActivation().GroupId);
        var group = board.Groups[index];
        var updated = UpdateActivations(board, index, group.ActivationTokens, group.ActivationsUsed + 1);
        board.Activation = null;
        return $"结束激活，{updated.ActivationCount}";
    }
}
