using System.Text.Json.Serialization;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

// 伤害本身可以公开，来路沿用触发当时的受众。
internal readonly record struct DamageCause(string? Reason, string? ConditionId = null, string? Audience = null)
{
    internal LogChange Change(int amount, string? figureId = null, string? source = null,
        string? audience = null, string? tokenId = null, string? doorId = null) =>
        new("damage", figureId, tokenId, doorId, amount, ConditionId, source, Audience: audience)
            { Reason = Reason, SourceAudience = Audience };
}

public sealed partial record LogChange(
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FigureId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TokenId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DoorId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Amount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ConditionId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceFigureId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PathIndex = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Audience = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Order = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CardId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Used { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Revealed { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? FaceAudience { get; init; }

    internal static string TokenFaceAudience(BoardState board, TokenView token)
    {
        bool Visible(string? seat) => board.Story is { } story
            ? StoryVisibility.CanSeeToken(story, token.Id, seat) && StoryVisibility.CanSeeTokenFace(story, token, seat)
            : token.FaceUp;
        return Visible(null) ? "all" : Visible("p1") ? Visible("p2") ? "p2" : "only:p1"
            : Visible("p2") ? "only:p2" : "none";
    }

    // 离场或翻开后不能再从当前桌面还原当时的可见范围。
    internal LogChange Capture(BoardState board, int? pathIndex)
    {
        var target = FigureId is { } figure ? FigureDamage.Audience(board, figure)
            : TokenId is { } token ? board.Story?.Tokens.GetValueOrDefault(token)?.Audience : null;
        return this with
        {
            Audience = StoryVisibility.Intersect(Audience, target),
            FaceAudience = FaceAudience ?? (TokenId is not null && board.Tokens.Find(t => t.Id == TokenId) is { } item
                ? TokenFaceAudience(board, item) : null),
            SourceFigureId = SourceFigureId is { } id && StoryVisibility.CanSeeFigure(board, id, null) ? id : null,
            PathIndex = pathIndex ?? PathIndex
        };
    }

    internal static LogChange[]? ForSeat(LogChange[]? changes, string? seat)
    {
        if (changes is [var single])
            return StoryVisibility.Allows(single.Audience, seat) ? [single.ForViewer(seat)] : null;
        var visible = changes?.Where(item => StoryVisibility.Allows(item.Audience, seat))
            .Select(item => item.ForViewer(seat)).ToArray();
        return visible is { Length: > 0 } ? visible : null;
    }
}
