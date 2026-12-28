using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

// 没有剧本的桌面怎么遮暗面标记。有剧本时由 StoryVisibility 按剧本的可见范围处理。
internal static class TokenFaces
{
    internal const string HiddenLabel = "暗面标记";

    // 公开文案不能借用翻面那一席私下知道的名字。
    internal static string PublicLabel(RoomState room, BoardState board, TokenView token) =>
        token.FaceUp || room.Mode == "skirmish" && board.Story is null && HasPublicBack(room, board, token)
            ? token.Label : HiddenLabel;

    // 用桌面顺序编号。先排除暗面和该席看不到的标记，不能让序号或生命值透露隐藏信息。
    internal static string ChoiceLabel(BoardState board, string? seat, string id, string label,
        RoomState? twoSidedRoom = null)
    {
        // 有些入口也会显示公开双面标记的背面名称。
        bool Named(TokenView item) => item.FaceUp
            || twoSidedRoom is not null && board.Story is null && HasPublicBack(twoSidedRoom, board, item);

        if (board.Tokens.Find(item => item.Id == id) is not { } token || !Named(token))
            return label;

        var count = 0;
        var ordinal = 0;
        foreach (var other in board.Tokens)
        {
            if (other.X != token.X || other.Y != token.Y || other.Label != token.Label || !Named(other)
                || board.Story is { } story && !StoryVisibility.CanSeeToken(story, other.Id, seat))
                continue;
            count++;
            if (other.Id == id)
                ordinal = count;
        }
        if (count < 2 || ordinal == 0)
            return label;
        return token.Health is { } health
            ? $"{label}（第 {ordinal} 枚，剩余生命 {Math.Max(0, health - (token.Damage ?? 0))}）"
            : $"{label}（第 {ordinal} 枚）";
    }

    internal static bool CanSee(RoomState room, BoardState board, TokenView token, string? seat)
    {
        if (board.Story is { } story)
            return StoryVisibility.CanSeeTokenFace(story, token, seat);
        if (token.FaceUp || token.FaceAudience is { } audience && StoryVisibility.Allows(audience, seat))
            return true;
        if (room.Mode == "campaign")
            return seat == "p1";
        return HasPublicBack(room, board, token);
    }

    // 双面标记和背面也计分的标记两面都公开，朝下只表示状态，不是秘密。
    private static bool HasPublicBack(RoomState room, BoardState board, TokenView token) =>
        IsTwoSided(room, token)
        || SkirmishControl.Rule(room, board) is { BackPoints: not null } rule && rule.TokenDefId == token.DefId;

    internal static bool IsTwoSided(RoomState room, TokenView token) =>
        room.Package.Tokens.Any(definition => definition.Id == token.DefId && definition.TwoSided);

    // 暗放和翻回背面时，只有动手的一方知道正面。翻到正面就清掉记录。
    internal static TokenView Turn(TokenView token, bool faceUp, string? seat) => token with
    {
        FaceUp = faceUp, FaceAudience = faceUp || seat is null ? null : StoryVisibility.Only(seat)
    };

    internal static IEnumerable<TokenView> View(RoomState room, string? seat) => room.Board.Tokens.Select(token =>
        CanSee(room, room.Board, token, seat) ? token : token with
        {
            DefId = null, Label = HiddenLabel, Color = null, Terrain = null,
            // 生命来自正面的定义，数值不同就能认出是哪一种。
            Health = null, Damage = null
        });
}
