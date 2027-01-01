using System.Text.Json.Serialization;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

public sealed record TurnView(string? ActivationId, string Seat, string GroupId, string? FigureId,
    int ActionsLeft, int MovementPoints, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceLabel = null)
{
    internal static TurnView? Of(ActivationView? active, ActivationState state, string? label = null) =>
        active is null ? null : new(active.Id, active.Seat, active.GroupId, active.FigureId,
            active.ActionsLeft, state.MovementPoints, label);

    internal bool Visible(BoardState board, string? seat) =>
        StoryVisibility.CanSeeGroup(board, GroupId, seat)
        && (FigureId is null || StoryVisibility.CanSeeFigure(board, FigureId, seat));
}

public sealed partial record LogChange
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FromZoneId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ToZoneId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GroupId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RevealId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Destination { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Event { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Subject { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ToResource { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Until { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttackTarget? ToTarget { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TurnView? From { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TurnView? To { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? CardAudience { get; init; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? DestinationAudience { get; init; }

    private LogChange ForViewer(string? seat)
    {
        // 公开项可复用。按席重排只替换本席数组中的记录，不修改原记录。
        if (Audience is null && CardAudience is null && DestinationAudience is null && SourceAudience is null && FaceAudience is null)
            return this;
        return this with
        {
            Audience = null,
            FaceAudience = null,
            CardId = (CardAudience == "players" ? seat is "p1" or "p2" : StoryVisibility.Allows(CardAudience, seat)) ? CardId : null,
            CardAudience = null,
            SourceFigureId = StoryVisibility.Allows(SourceAudience, seat) ? SourceFigureId : null,
            SourceLabel = StoryVisibility.Allows(SourceAudience, seat) ? SourceLabel : null,
            FromZoneId = Kind == "reveal" && !StoryVisibility.Allows(SourceAudience, seat) ? "owned" : FromZoneId,
            Reason = Kind == "damage" && !StoryVisibility.Allows(SourceAudience, seat) ? null : Reason,
            ConditionId = Kind == "damage" && !StoryVisibility.Allows(SourceAudience, seat) ? null : ConditionId,
            SourceAudience = null,
            Destination = StoryVisibility.Allows(DestinationAudience, seat) ? Destination : null,
            DestinationAudience = null
        };
    }

    internal static LogChange Reveal(string? cardId, string? destination, string[]? units = null) =>
        new("reveal") { RevealId = RoomState.NewId(), CardId = cardId, Destination = destination, Revealed = units };
}
