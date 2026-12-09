namespace Tactable.Server.Table;

internal sealed record InteractionState
{
    public HashSet<string> ExhaustedCardIds { get; init; } = [];
}
