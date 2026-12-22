using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

// 没有剧本的桌面怎么遮暗面标记。有剧本时由 StoryVisibility 按剧本的可见范围处理。
internal static class TokenFaces
{
    internal const string HiddenLabel = "暗面标记";

    internal static string PublicLabel(TokenView token) => token.FaceUp ? token.Label : HiddenLabel;

    internal static bool CanSee(RoomState room, BoardState board, TokenView token, string? seat)
    {
        if (board.Story is { } story)
            return StoryVisibility.CanSeeTokenFace(story, token, seat);
        if (token.FaceUp || token.FaceAudience is { } audience && StoryVisibility.Allows(audience, seat))
            return true;
        if (room.Mode == "campaign")
            return seat == "p1";
        // 双面标记和背面也计分的标记两面都公开，朝下只表示状态，不是秘密。
        return IsTwoSided(room, token)
            || SkirmishControl.Rule(room, board) is { BackPoints: not null } rule && rule.TokenDefId == token.DefId;
    }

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
