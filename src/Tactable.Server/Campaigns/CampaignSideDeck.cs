using System.Text.Json.Serialization;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Campaigns;

internal sealed record CampaignSideDeck(StorySideCard[] Undrawn, StorySideCard[] Revealed)
{
    public static CampaignSideDeck Build(StorySideDeck config, CampaignHero[] heroes, StoryChosenSideCard[] chosen)
    {
        var random = config.Random.ToArray();
        Random.Shared.Shuffle(random);
        var cards = config.Personal.Where(card => heroes.Any(hero => hero.UnitDefId == card.HeroUnitDefId))
            .Select(card => new StorySideCard(card.CardDefId, card.MissionId))
            .Concat(chosen.Select(card => new StorySideCard(card.CardDefId, card.MissionId)))
            .Concat(random.Take(config.RandomCount)).ToArray();
        Random.Shared.Shuffle(cards);
        return new(cards, []);
    }

    public static Campaign Choose(Campaign campaign, string seat, ChooseSideDeck request)
    {
        if (seat != "p2")
            throw PreparationRules.Forbidden("仅英雄方可以选择支线");
        if (campaign.Story!.Book.Preparation!.SideDeck is not { } config)
            throw PreparationRules.Conflict("本故事书未配置支线牌堆");
        if (campaign.Preparation is not { } prep)
            throw PreparationRules.Conflict("请先完成战役开局设置");
        if (prep.SideDeck is not null)
            throw PreparationRules.Conflict("支线牌堆已建好");

        var ids = request.ChosenCardDefIds;
        var chosen = config.Chosen.Where(card => ids?.Contains(card.CardDefId) == true).ToArray();
        if (ids is null || ids.Length != config.ChooseCount || chosen.Length != ids.Length)
            throw PreparationRules.BadRequest($"请选择 {config.ChooseCount} 张不同的绿色支线牌");
        var allies = chosen.Where(card => card.AllyKey is not null).Select(card => card.AllyKey);
        if (allies.Distinct().Count() != allies.Count())
            throw PreparationRules.BadRequest("不能选奖励同一盟友的支线牌");

        return campaign with { Preparation = prep with { SideDeck = Build(config, campaign.Story.Heroes, chosen) } };
    }

    public static CampaignPreparation AfterSettlement(Campaign campaign, CampaignPreparation prep, CampaignTask task, string seat)
    {
        if (prep.SideDeck is not { } deck)
            return prep;
        var story = campaign.Story!;
        var config = story.Book.Preparation!.SideDeck!;
        var completedSide = deck.Revealed.Any(card => card.MissionId == task.MissionId);
        var start = story.Book.Flow!.Start;
        var first = task.StepId == start && !campaign.Tasks.Any(played => played.Status == "settled" && played.StepId == start);
        if (!first && !completedSide)
            return prep;

        var drawCount = first ? config.DrawAfterFirst
            : story.AgendaCardForMission(task.MissionId!) is null ? config.DrawAfterSide : 0;
        var drawn = deck.Undrawn.Take(drawCount).ToArray();
        foreach (var card in drawn)
        {
            var definition = story.Package.Cards.Single(item => item.Id == card.CardDefId);
            prep.Log.Add(new(task.EndedAt, seat, $"翻开支线「{ContentName.Display(definition.Name, definition.NameZh)}」"));
        }

        return prep with
        {
            SideDeck = new(deck.Undrawn.Skip(drawn.Length).ToArray(),
                [.. deck.Revealed.Where(card => card.MissionId != task.MissionId), .. drawn])
        };
    }
}

internal sealed record SideDeckView(bool Built, StorySideCard[] Revealed, int Remaining, bool NeedsChoice)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryChosenSideCard[]? ChooseOptions { get; init; }

    public static SideDeckView? Create(CampaignPreparation? prep, StorySideDeck? config, string seat)
    {
        if (config is null)
            return null;
        var deck = prep?.SideDeck;
        var needsChoice = deck is null && config.Chosen.Length > config.ChooseCount;
        return new(deck is not null, deck?.Revealed ?? [], deck?.Undrawn.Length ?? 0, needsChoice)
        {
            ChooseOptions = needsChoice && seat == "p2" ? config.Chosen : null
        };
    }
}

internal sealed record ChooseSideDeck(int? Version, string[]? ChosenCardDefIds);
