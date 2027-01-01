namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    internal void ApplyEffectTokenDamage(string id, int amount, string? audience, string? sourceFigureId, string? attackId, DamageCause cause)
    {
        var target = new AttackTarget("token", id);
        var (token, door, state) = RequireObject(target);
        // 效果造成的伤害也要结算失能或摧毁，并把摧毁原因交给剧情。
        if (amount > 0)
            ApplyAreaTargetDamage(target, amount, audience, sourceFigureId, "effect", attackId, cause);
        else
            ChangeDamage(token, door, state, amount);
    }
}
