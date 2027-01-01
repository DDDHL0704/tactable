using System.Text.Json.Serialization;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Campaigns;

internal sealed record CampaignThreatDeck(StoryThreatCard[] Undrawn, StoryThreatCard[] Revealed);

internal sealed record CampaignSideDeck(StorySideCard[] Undrawn, StorySideCard[] Revealed)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CampaignThreatDeck? Threat { get; init; }

    [JsonIgnore]
    public IEnumerable<string> RevealedMissionIds => Revealed.Select(card => card.MissionId)
        .Concat((Threat?.Revealed ?? []).Select(card => card.MissionId));

    public static CampaignSideDeck Build(StorySideDeck config, CampaignHero[] heroes, StoryChosenSideCard[] chosen)
    {
        var random = config.Random.ToArray();
        ReplayRandom.Shuffle(random);
        var cards = config.Personal.Where(card => heroes.Any(hero => hero.UnitDefId == card.HeroUnitDefId))
            .Select(card => new StorySideCard(card.CardDefId, card.MissionId))
            .Concat(chosen.Select(card => new StorySideCard(card.CardDefId, card.MissionId)))
            .Concat(random.Take(config.RandomCount)).ToArray();
        ReplayRandom.Shuffle(cards);
        if (config.Threat is not { } rules)
            return new(cards, []);
        var threat = rules.Cards.ToArray();
        ReplayRandom.Shuffle(threat);
        return new(cards, []) { Threat = new(threat, []) };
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

    public static Campaign AfterSettlement(Campaign campaign, CampaignTask task, string? seat, bool agendaSide)
    {
        if (campaign.Preparation is not { SideDeck: { } deck } prep)
            return campaign;
        var story = campaign.Story!;
        var config = story.Book.Preparation!.SideDeck!;
        var start = story.Book.Flow!.Start;
        var first = task.StepId == start && !campaign.Tasks.Any(played => played.Status == "settled" && played.StepId == start);
        string Name(string cardDefId)
        {
            var definition = story.Package.Cards.Single(card => card.Id == cardDefId);
            return ContentName.Display(definition.Name, definition.NameZh);
        }

        if (first || deck.Revealed.Any(card => card.MissionId == task.MissionId))
        {
            var drawn = deck.Undrawn.Take(first ? config.DrawAfterFirst : agendaSide ? 0 : config.DrawAfterSide).ToArray();
            foreach (var card in deck.Revealed.Where(card => card.MissionId == task.MissionId))
                prep.Log.Add(new(task.EndedAt, seat!, $"完成支线「{Name(card.CardDefId)}」")
                {
                    Changes = [CampaignCardMoves.Move("revealed", "removed", card.CardDefId)]
                });
            foreach (var card in drawn)
                prep.Log.Add(new(task.EndedAt, seat!, $"翻开支线「{Name(card.CardDefId)}」")
                {
                    Changes = [CampaignCardMoves.Move("sideDeck", "revealed", card.CardDefId)]
                });
            deck = deck with
            {
                Undrawn = deck.Undrawn[drawn.Length..],
                Revealed = [.. deck.Revealed.Where(card => card.MissionId != task.MissionId), .. drawn]
            };
        }

        var owned = campaign.OwnedCards.ToList();
        if (deck.Threat is { } threat && config.Threat is { } rules)
        {
            // 威胁任务打完就离场，它带来的奖励牌一起收走。任务自己的结算可能已经收过。
            foreach (var card in threat.Revealed.Where(card => card.MissionId == task.MissionId))
            {
                var changes = new List<Table.LogChange> { CampaignCardMoves.Move("revealed", "removed", card.CardDefId) };
                var text = $"威胁任务「{Name(card.CardDefId)}」结束";
                if (owned.Find(item => item.Seat == "p1" && item.CardDefId == card.RewardCardDefId) is { } reward)
                {
                    owned.Remove(reward);
                    changes.Add(CampaignCardMoves.Move("owned", "removed", reward, 2));
                    if (reward.Visibility == "all")
                        text += $"，收回「{Name(card.RewardCardDefId)}」";
                }
                prep.Log.Add(new(task.EndedAt, seat!, text) { Changes = [.. changes] });
            }
            // 威胁任务打完不补牌，只在首关和指定的几场之后翻。
            var drawn = threat.Undrawn.Take((first ? rules.DrawAfterFirst : 0)
                + (rules.DrawAfterMissions ?? []).GetValueOrDefault(task.MissionId ?? "")).ToArray();
            foreach (var card in drawn)
            {
                var reward = PreparationRules.NewCard(story, card.RewardCardDefId, "p1", null, "reward");
                owned.Add(reward);
                var text = $"翻开威胁任务「{Name(card.CardDefId)}」";
                if (reward.Visibility == "all")
                    text += $"，指挥官方领取「{Name(card.RewardCardDefId)}」";
                prep.Log.Add(new(task.EndedAt, seat!, text)
                {
                    Changes = [CampaignCardMoves.Move("threatDeck", "revealed", card.CardDefId),
                        CampaignCardMoves.Move("reward", "owned", reward, 2)]
                });
            }
            deck = deck with
            {
                Threat = new(threat.Undrawn[drawn.Length..],
                    [.. threat.Revealed.Where(card => card.MissionId != task.MissionId), .. drawn])
            };
        }
        return campaign with { OwnedCards = [.. owned], Preparation = prep with { SideDeck = deck } };
    }
}

internal sealed record ThreatDeckView(StoryThreatCard[] Revealed, int Remaining);

internal sealed record SideDeckView(bool Built, StorySideCard[] Revealed, int Remaining, bool NeedsChoice)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryChosenSideCard[]? ChooseOptions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ThreatDeckView? Threat { get; init; }

    public static SideDeckView? Create(CampaignPreparation? prep, StorySideDeck? config, string seat)
    {
        if (config is null)
            return null;
        var deck = prep?.SideDeck;
        var needsChoice = deck is null && config.Chosen.Length > config.ChooseCount;
        return new(deck is not null, deck?.Revealed ?? [], deck?.Undrawn.Length ?? 0, needsChoice)
        {
            ChooseOptions = needsChoice && seat == "p2" ? config.Chosen : null,
            Threat = config.Threat is null ? null : new(deck?.Threat?.Revealed ?? [], deck?.Threat?.Undrawn.Length ?? 0)
        };
    }
}

internal sealed record ChooseSideDeck(int? Version, string[]? ChosenCardDefIds);
