namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    internal void ApplyEffectTokenDamage(string id, int amount)
    {
        var (token, door, state) = RequireObject(new("token", id));
        ChangeDamage(token, door, state, amount);
    }
}
