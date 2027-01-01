using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    private StoryLog AttachTokenToGroup(StoryAction action)
    {
        var (token, _) = FindCarriedToken(action.Refs!, null);
        var groupId = state.Groups.GetValueOrDefault(action.GroupRef!);
        var target = board.Figures.Find(figure => figure.Id == interacted && figure.GroupId == groupId && IsDeployed(figure));
        if (token is null || target is null)
            return new(action.Type, "当前无法交付标记", "p1");

        // 挂到部署牌后，标记离开地图，但在结算前不算弃置。
        TakeTokenOffMap(token);
        state.TokenGroupAttachments.Add(token.Id, target.GroupId);
        return new(action.Type, $"交付标记到 {target.Label} 的部署牌", state.Tokens[token.Id].Audience);
    }

    private StoryLog SettleGroupTokens(StoryAction action)
    {
        var groupId = state.Groups.GetValueOrDefault(action.GroupRef!);
        var group = board.Groups.Find(item => item.Id == groupId);
        var targetId = group?.FigureIds.ElementAtOrDefault((action.Index ?? 1) - 1);
        var target = board.Figures.Find(figure => figure.Id == targetId && IsDeployed(figure));
        var ids = state.TokenGroupAttachments.Where(item => item.Value == groupId
            && state.Tokens[item.Key].Ref is { } reference && action.Refs!.Contains(reference))
            .Select(item => item.Key).ToArray();
        string? audience = targetId is not null && !StoryVisibility.CanSeeFigure(board, targetId, "p2") ? "p1" : null;
        foreach (var id in ids)
        {
            state.TokenGroupAttachments.Remove(id);
            RecordRemoval(id, action.Reason ?? "removed", null);
            audience = StoryVisibility.Intersect(audience, state.Tokens[id].Audience);
        }

        var damage = ids.Length * action.Damage!.Value;
        if (target is not null && damage > 0 && batch is not null)
            FigureDamage.ApplyDamage(batch, target.Id, damage, audience, cause: new("rule"));
        return new(action.Type, $"结算部署牌上的 {ids.Length} 枚标记", audience);
    }
}
