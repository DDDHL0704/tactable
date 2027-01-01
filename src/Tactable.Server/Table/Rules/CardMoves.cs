using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal sealed partial class RuleBatchContext
{
    // 在换区时固定两端的可见范围。后来翻开牌或部署小组不能追溯公开旧记录。
    internal void MoveCard(ZoneState? from, ZoneState? to, CardView before, CardView? after,
        string? audience = null, string? action = null, string? position = null)
    {
        if (to is not null && batch.ShownCards?.ContainsKey(before.Id) == true)
        {
            FinishInstance(before.Id, to, position, audience);
            return;
        }
        if (before.Supply == true && batch.PendingSupplies.Any(p => p.InstanceId == before.Id))
            return;
        if (from == to && action is null)
        {
            if (before.FaceUp == after?.FaceUp)
                return;
            action = before.FaceUp ? "flipDown" : "flipUp";
        }
        if (CardChange(Board, from, to, before, after, audience, action) is not { } change)
            return;
        // 自动转交没有公开的续答行，不能把公开的去向挂到仅两席可见的发动摘要上。
        if (from != to && before.HeroId != after?.HeroId && from?.Visibility == "all" && to?.Visibility == "all" && change.Audience is null)
            Log("card.move", "转交了1张牌。", changes: [change]);
        else
            Note(change);
    }

    internal static LogChange? CardChange(BoardState board, ZoneState? from, ZoneState? to,
        CardView before, CardView? after, string? audience, string? action)
    {
        if (board.SkirmishReadySeats is not null)
            return null;
        var groupId = after?.AttachedToGroupId ?? before.AttachedToGroupId;
        if (groupId is not null && !StoryVisibility.CanSeeGroup(board, groupId, null))
            return null;
        // 公开区之间的转交是公开事实，能力提示仍沿用各自的受众。
        if (from != to && from?.Visibility == "all" && to?.Visibility == "all")
            audience = null;
        // 牌堆和手牌的背面都可数。秘密实例仍按下方 SecretOwner 收窄，牌面另行过滤。
        if (from is { Kind: "deck", Owner: not null } && to is { Kind: "hand" } && from.Owner == to.Owner
            && !before.SupplyAttachment && after?.SupplyAttachment != true)
            audience = null;
        if (before.SecretOwner is { } oldOwner)
            audience = StoryVisibility.Intersect(audience, StoryVisibility.Only(oldOwner));
        if (after?.SecretOwner is { } newOwner)
            audience = StoryVisibility.Intersect(audience, StoryVisibility.Only(newOwner));

        // 牌背可数不等于牌面可见。与 ZoneState.View 使用相同的正面判据。
        bool Visible(string? seat) => from?.ShowsFace(before, seat) == true
            || (after is not null && to?.ShowsFace(after, seat) == true);
        var faces = Visible(null) ? null : Visible("p1") && Visible("p2") ? "players"
            : Visible("p1") ? "only:p1" : Visible("p2") ? "only:p2" : "none";
        return new("cardMove", Amount: 1, Audience: audience)
        {
            FromZoneId = from?.Id ?? "owned", ToZoneId = to?.Id ?? "removed",
            Event = action, GroupId = groupId, CardId = before.DefId, CardAudience = faces
        };
    }

    internal void ShuffleCards(ZoneState zone, string? audience)
    {
        if (Board.SkirmishReadySeats is not null || zone.Cards.Any(c => c.SecretOwner is not null || c.SupplyAttachment))
            return;
        Note(new("cardMove", Audience: audience) { FromZoneId = zone.Id, ToZoneId = zone.Id, Event = "shuffle" });
    }
}
