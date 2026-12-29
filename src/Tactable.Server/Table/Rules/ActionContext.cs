namespace Tactable.Server.Table;

public sealed record ActionContext(
    string Phase, string? ActiveSeat, string? ActivationId, string? GroupId, string? FigureId,
    int ActionIndex, int ActionsLeft, int MovementPoints, int StrainMoveUses,
    ActionOptionView[] Available, string? WaitingFor, ChoiceView? Choice)
{
    public int BaseActions { get; init; }
    public int StrainMoveRemaining { get; init; }
    public string? DeploymentWindowSeat { get; init; }
    public ActionNoticeView[] Notices { get; init; } = [];
}
