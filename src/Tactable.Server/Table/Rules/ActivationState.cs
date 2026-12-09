namespace Tactable.Server.Table.Rules;

internal sealed record ActivationState
{
    public int MovementPoints { get; init; }
    public int StrainMoveUses { get; init; }
    public int GrantedActions { get; init; }
    public string[] RestrictedActions { get; init; } = [];
    public bool ActionsSpent { get; init; }
    public bool FinishWhenMovesSpent { get; init; }
    public string? NextFigureId { get; init; }
    public string? EndingSeat { get; init; }
}
