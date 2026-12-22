namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    internal void ApplyEffectTokenDamage(string id, int amount, string? audience, string? sourceFigureId)
    {
        var (token, door, state) = RequireObject(new("token", id));
        if (token?.AttackRules?.Defense?.AdjacentHeroTest is not null && amount > 0)
            ApplyAreaTargetDamage(new("token", id), amount, audience, sourceFigureId, "效果");
        else
            ChangeDamage(token, door, state, amount);
    }
}
