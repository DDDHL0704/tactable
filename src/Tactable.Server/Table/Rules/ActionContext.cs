using System.Text.Json.Serialization;

namespace Tactable.Server.Table;

public sealed record ActionContext(
    string Phase, string? ActiveSeat, string? ActivationId, string? GroupId, string? FigureId,
    int ActionIndex, int ActionsLeft, int MovementPoints, int StrainMoveUses,
    ActionOptionView[] Available, string? WaitingFor, ChoiceView? Choice)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MovementView? PendingMovement { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectiveInteractionView[]? ObjectiveInteractions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int>? TargetDistances { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TurnView[]? Suspended { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TurnView? InsertedActor { get; init; }
    public int BaseActions { get; init; }
    public int StrainMoveRemaining { get; init; }
    public string? DeploymentWindowSeat { get; init; }
    public ActionNoticeView[] Notices { get; init; } = [];
}
