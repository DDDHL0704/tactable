namespace Tactable.Server.Table.Rules;

internal sealed record LifecycleCard(CardView Card, string? OwnerSeat, string? HeroId = null,
    bool ExhaustedForTask = false, bool ZoneDisabled = false);

internal static class CardLifecycle
{
    public static string? UnavailableReason(LifecycleCard card, bool allowExhausted = false) => card switch
    {
        { ZoneDisabled: true } or { Card.Disabled: true } => "这张牌已停用",
        { ExhaustedForTask: true } => "这张牌本任务已耗用",
        { Card.Exhausted: true } when !allowExhausted => "这张牌已横置，重置后再用",
        _ => null
    };

    public static LifecycleCard Exhaust(LifecycleCard card, bool forTask = false)
    {
        if (UnavailableReason(card) is { } reason)
            throw new InvalidOperationException(reason);
        return forTask ? card with { ExhaustedForTask = true }
            : card with { Card = card.Card with { Exhausted = true } };
    }

    public static LifecycleCard ReadyAtStatus(LifecycleCard card) =>
        card.OwnerSeat == "p1" ? Ready(card) : card;

    public static LifecycleCard ReadyAtHeroActivation(LifecycleCard card, string heroId) =>
        card.OwnerSeat == "p2" && card.HeroId == heroId ? Ready(card) : card;

    public static LifecycleCard EndTask(LifecycleCard card) => card.ExhaustedForTask
        ? card with { ExhaustedForTask = false, Card = card.Card with { Exhausted = false } }
        : card;

    // 补给牌和停用牌沿用现有复位规则。任务耗用独立记录，回合内复位不会清除它。
    private static LifecycleCard Ready(LifecycleCard card) =>
        !card.ZoneDisabled && card.Card is { Exhausted: true, Supply: not true, Disabled: false }
            ? card with { Card = card.Card with { Exhausted = false } }
            : card;
}
