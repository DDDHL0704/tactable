using System.Text.Json.Serialization;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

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

    // 离场或翻开后不能再从当前桌面还原当时的可见范围。
    internal LogChange Capture(BoardState board, int? pathIndex)
    {
        var target = FigureId is { } figure ? FigureDamage.Audience(board, figure)
            : TokenId is { } token ? board.Story?.Tokens.GetValueOrDefault(token)?.Audience : null;
        return this with
        {
            Audience = StoryVisibility.Intersect(Audience, target),
            SourceFigureId = SourceFigureId is { } id && StoryVisibility.CanSeeFigure(board, id, null) ? id : null,
            PathIndex = pathIndex ?? PathIndex
        };
    }

    private LogChange ForViewer(string? seat) => this with
    {
        Audience = null,
        SourceLabel = StoryVisibility.Allows(SourceAudience, seat) ? SourceLabel : null,
        SourceAudience = null
    };

    internal static LogChange[]? ForSeat(LogChange[]? changes, string? seat)
    {
        var visible = changes?.Where(item => StoryVisibility.Allows(item.Audience, seat))
            .Select(item => item.ForViewer(seat)).ToArray();
        return visible is { Length: > 0 } ? visible : null;
    }
}
