using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class CardLifecycleTests
{
    [Fact]
    public void ResetsCommanderCardsAtStatusAndOnlyTheActivatingHeroesCards()
    {
        LifecycleCard[] cards =
        [
            Card("指挥牌", "p1", exhausted: true),
            Card("英雄一的牌", "p2", exhausted: true, heroId: "英雄一"),
            Card("英雄二的牌", "p2", exhausted: true, heroId: "英雄二")
        ];

        var status = cards.Select(CardLifecycle.ReadyAtStatus).ToArray();
        var activated = status.Select(card => CardLifecycle.ReadyAtHeroActivation(card, "英雄一")).ToArray();

        Assert.True(status[1].Card.Exhausted);
        Assert.False(activated[0].Card.Exhausted);
        Assert.False(activated[1].Card.Exhausted);
        Assert.True(activated[2].Card.Exhausted);
    }

    [Fact]
    public void TaskExhaustionBlocksReuseAndClearsAtTaskEnd()
    {
        var used = CardLifecycle.Exhaust(Card("应急牌", "p2", heroId: "英雄一"), forTask: true);

        Assert.Equal("这张牌本任务已耗用", CardLifecycle.UnavailableReason(used));
        Assert.Equal(used, CardLifecycle.ReadyAtHeroActivation(used, "英雄一"));
        Assert.Throws<InvalidOperationException>(() => CardLifecycle.Exhaust(used, forTask: true));
        var nextTask = CardLifecycle.EndTask(used);
        Assert.False(nextTask.ExhaustedForTask);
        Assert.False(nextTask.Card.Exhausted);
        Assert.Null(CardLifecycle.UnavailableReason(nextTask));
    }

    [Fact]
    public void AvailabilityExplainsDisabledAndExhaustedCards()
    {
        Assert.Equal("这张牌已停用", CardLifecycle.UnavailableReason(Card("停用牌", "p1", disabled: true)));
        Assert.Equal("这张牌已停用", CardLifecycle.UnavailableReason(Card("区域停用牌", "p1") with { ZoneDisabled = true }));
        var exhausted = CardLifecycle.Exhaust(Card("横置牌", "p1"));
        Assert.True(exhausted.Card.Exhausted);
        Assert.Equal("这张牌已横置，重置后再用", CardLifecycle.UnavailableReason(exhausted));
        Assert.Null(CardLifecycle.UnavailableReason(CardLifecycle.ReadyAtStatus(exhausted)));
    }

    [Fact]
    public void ExhaustionRequiresAnAvailableCard()
    {
        var card = Card("已横置牌", "p1", exhausted: true);

        Assert.Throws<InvalidOperationException>(() => CardLifecycle.Exhaust(card));
        Assert.Throws<InvalidOperationException>(() => CardLifecycle.Exhaust(card, forTask: true));
    }

    [Fact]
    public void AutomaticReadySkipsSupplyAndDisabledCards()
    {
        var disabled = Card("停用牌", "p1", exhausted: true, disabled: true);
        var supply = Card("补给牌", "p2", exhausted: true, heroId: "英雄一");
        supply = supply with { Card = supply.Card with { Supply = true } };

        Assert.Equal(disabled, CardLifecycle.ReadyAtStatus(disabled));
        Assert.Equal(supply, CardLifecycle.ReadyAtHeroActivation(supply, "英雄一"));
    }

    private static LifecycleCard Card(
        string id,
        string seat,
        bool exhausted = false,
        bool disabled = false,
        string? heroId = null) =>
        new(new CardView(id, id, true, exhausted) { Disabled = disabled }, seat, heroId);
}
