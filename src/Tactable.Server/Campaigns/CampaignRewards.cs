using System.Text.Json;
using System.Text.Json.Serialization;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;
using Tactable.Server.Storage;

namespace Tactable.Server.Campaigns;

public sealed record RewardPreview(CampaignSides Sides, string[] Notes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CampaignVersion = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CardGrant[]? CardGrants { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ResourceGrant[]? ResourceGrants { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AgendaDrawGrant[]? AgendaDrawGrants { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? OwnerNotes { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RewardCalculation[]? Calculations { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long AgendaDraws { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? OptionalAgendaDraws { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? EarnedVillainUnitDefIds { get; init; }

    internal RewardPreview ForSeat(string? seat) => this with
    {
        CardGrants = CardGrants?.Where(grant => grant.Visibility == "all" || grant.Seat == seat).ToArray(),
        Notes = seat == "p1" && OwnerNotes is not null ? [.. Notes, .. OwnerNotes] : Notes,
        OwnerNotes = null,
        AgendaDrawGrants = AgendaDrawGrants?.Where(grant => grant.Audience is null || grant.Audience == seat)
            .Select(grant => grant with { Audience = null }).ToArray() is { Length: > 0 } draws ? draws : null,
        AgendaDraws = 0,
        OptionalAgendaDraws = null,
        EarnedVillainUnitDefIds = seat == "p1" ? EarnedVillainUnitDefIds : null,
        Calculations = Calculations?.Where(calculation => calculation.Audience is null || calculation.Audience == seat)
            .Select(calculation => calculation with { Audience = null }).ToArray()
    };
}

public sealed record AgendaDrawGrant(string Seat, int Amount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Label,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Optional,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Audience);

public sealed record RewardCalculation(string Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Audience = null);

public sealed record CardGrant(string Id, string CardDefId, int Count, string Seat, string? HeroId,
    bool? ChooseHero, string Visibility)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; init; }

    // 还没选定时列出候选牌，CardDefId 先放第一张。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Options { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MayDefer { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Deferred { get; init; }
}
public sealed record ResourceGrant(string Id, string Resource, int Amount, string Seat, string? HeroId, bool? ChooseHero)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CrateCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Editable { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MayDefer { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Deferred { get; init; }
}

internal sealed record ResourceAmountEdit(string GrantId, [property: JsonRequired] int Amount);
internal sealed record RewardRecipient(string GrantId, string HeroId);

internal static class CampaignRewards
{
    private static string ResourceName(string resource) => resource switch
    {
        "xp" => "经验值", "credits" => "信用点", "influence" => "影响力", _ => resource
    };

    internal const string RewardChoice = "campaign.reward";
    private const string DeferOption = "defer";
    private const string AcceptOption = "accept";
    private const string HeroOptionPrefix = "hero:";
    private const string CardOptionPrefix = "card:";

    internal static (int Multiplier, TrackerView? Tracker) Scale(Reward reward, int heroCount, BoardState board)
    {
        var tracker = reward.Unit == "perTrackerStep" ? board.Trackers.Find(item => item.Id == reward.TrackerId) : null;
        var multiplier = reward.Unit switch
        {
            "perHero" => heroCount,
            "perTrackerStep" => Math.Max(0, tracker is null ? 0 : EffectRuntime.TrackerValue(board, tracker.Id)) / reward.Step!.Value,
            _ => 1
        };
        return (multiplier, tracker);
    }

    public static RewardPreview Apply(Campaign campaign, IEnumerable<(Reward Reward, string Source)> rewards, BoardState board, bool mayDefer)
    {
        var heroes = campaign.Story!.Heroes;
        var values = new Dictionary<string, List<CampaignValue>>
        {
            ["p1"] = [.. campaign.Sides.P1.Values], ["p2"] = [.. campaign.Sides.P2.Values]
        };
        var items = new Dictionary<string, List<CampaignItem>>
        {
            ["p1"] = [.. campaign.Sides.P1.Items], ["p2"] = [.. campaign.Sides.P2.Items]
        };
        var notes = new List<string>();
        var ownerNotes = new List<string>();
        var calculations = new List<RewardCalculation>();
        var cardGrants = campaign.Story.DeferredCards.Select(grant => grant with
        {
            Deferred = false, MayDefer = mayDefer && grant.MayDefer
        }).ToList();
        var resourceGrants = campaign.Story.DeferredResources.Select(grant => grant with
        {
            Deferred = false, MayDefer = mayDefer && grant.MayDefer
        }).ToList();
        var prepared = campaign.Preparation is not null;
        var earnedVillains = new HashSet<string>();
        var agendaDraws = 0L;
        List<int> optionalAgendaDraws = [];
        List<AgendaDrawGrant> agendaDrawGrants = [];
        var fixedBalances = campaign.Sides;
        foreach (var (reward, source) in rewards)
        {
            if (reward.Kind == "agendaDraw" && (!prepared || campaign.Story.Book.Preparation?.Agenda is null))
                continue;
            var name = ContentName.Display(reward.Name, reward.NameZh);
            var privateCard = prepared && reward.CardDefId is { } id
                && campaign.Story.Package.Cards.Single(card => card.Id == id).Preparation?.AgendaKind == "secret";
            string? note = null;
            if (!string.IsNullOrWhiteSpace(reward.TextZh ?? reward.Text) || reward.Kind == "note")
            {
                note = ContentName.Display(reward.Text ?? name, reward.TextZh);
                (privateCard ? ownerNotes : notes).Add(note);
            }
            if (reward.Kind == "note")
                continue;

            if (reward.Kind == "earnedVillain")
            {
                earnedVillains.Add(reward.UnitDefId!);
                calculations.Add(new($"指挥官方 · {source}奖励「{name}」，永久取得单位。", "p1"));
                continue;
            }

            var (multiplier, tracker) = Scale(reward, heroes.Length, board);
            var amount = checked((reward.Amount ?? 0) * multiplier);
            if (amount == 0)
                continue;
            var formula = reward.Unit switch
            {
                "perHero" => $"每名英雄 {reward.Amount} × {multiplier} = {amount}",
                "eachHero" => $"每名英雄各 {amount}",
                "perTrackerStep" => $"{tracker?.Name} {tracker?.Value ?? 0}，每 {reward.Step} 点一份，"
                    + $"每份 {reward.Amount} × {multiplier} = {amount}",
                _ when reward.OptionalAgendaDraw == true => $"下次整备可多抽 {amount} 张",
                _ => $"固定 {amount}"
            };
            var recipient = reward.Seat == "p1" ? "指挥官方" : "英雄方";
            // 老任务只写了资源名。公开的来由只取规则明写的短名，私有计数器不带出。
            var label = prepared && (reward.Resource is not null || reward.Kind == "agendaDraw") && !privateCard && tracker?.Owner is null
                && !string.IsNullOrWhiteSpace(name) && name.Length <= 10
                && name is not ("经验值" or "信用点" or "影响力" or "XP" or "Credits" or "Influence")
                ? name : null;
            var title = label is null || reward.Resource is null ? $"{recipient} · {source}奖励「{name}」"
                : $"{label} · {recipient} · {ResourceName(reward.Resource!)}";
            if (!privateCard || tracker?.Owner is null || tracker.Owner == reward.Seat)
                calculations.Add(new($"{title}，{formula}。",
                    privateCard ? reward.Seat : tracker?.Owner));
            if (reward.Kind == "agendaDraw")
            {
                agendaDrawGrants.Add(new(reward.Seat, amount, label, reward.OptionalAgendaDraw == true, tracker?.Owner));
                if (reward.OptionalAgendaDraw == true)
                    optionalAgendaDraws.Add(amount);
                else
                    agendaDraws += amount;
                continue;
            }
            if (prepared && reward.ChooseCardDefIds is { } choices)
            {
                var left = choices.Where(id => !campaign.OwnedCards.Any(owned => owned.Seat == reward.Seat && owned.CardDefId == id)
                    && !cardGrants.Any(grant => grant.Seat == reward.Seat && grant.CardDefId == id)).ToArray();
                if (left.Length > 0)
                    cardGrants.Add(new(RoomState.NewId(), left[0], amount, reward.Seat, null, null, "all")
                    {
                        Note = note,
                        Options = left.Length > 1 ? left : null
                    });
                continue;
            }
            if (prepared && (reward.CardDefId is not null || reward.Resource is not null))
            {
                var heroIds = reward.Unit == "eachHero" && reward.Seat == "p2"
                    ? heroes.Select(hero => (string?)hero.Id).ToArray() : [reward.HeroId];
                foreach (var heroId in heroIds)
                {
                    var heroRecipient = reward.HeroUnitDefId is { } unitDefId
                        ? heroes.FirstOrDefault(hero => hero.UnitDefId == unitDefId)?.Id
                        : heroId;
                    var pick = reward.ChooseHero == true ? true : (bool?)null;
                    if (reward.CardDefId is { } cardId)
                    {
                        var visibility = campaign.Story.Package.Cards.Single(card => card.Id == cardId)
                            .Preparation?.AgendaKind == "secret" ? "owner" : "all";
                        cardGrants.Add(new(RoomState.NewId(), cardId, amount, reward.Seat, heroRecipient, pick, visibility)
                        {
                            Note = note,
                            MayDefer = mayDefer && reward.MayDefer == true
                        });
                    }
                    else if (reward.Resource is { } resource)
                    {
                        resourceGrants.Add(new(RoomState.NewId(), resource, amount, reward.Seat, heroRecipient, pick)
                        {
                            Label = label,
                            MayDefer = mayDefer && reward.MayDefer == true
                        });
                    }
                }
                continue;
            }
            IEnumerable<string?> groups = reward.Unit == "eachHero"
                ? heroes.Select(hero => (string?)ContentName.Display(hero.Name, hero.NameZh))
                : [reward.Group];
            foreach (var group in groups)
            {
                if (reward.Kind == "item")
                    AddItem(items[reward.Seat], reward, name, group, amount);
                else
                    AddValue(values[reward.Seat], name, group, amount);
            }
        }

        if (prepared && campaign.Story.Book.Preparation?.Supply is { } supply
            && board.Zones.Any(zone => zone.Id == CampaignSupply.ZoneId))
        {
            var amount = checked(board.ClaimedSupplyCrates * supply.CreditsPerCrate);
            calculations.Add(new($"英雄方 · 物资箱 {board.ClaimedSupplyCrates} 个 × 每箱 {supply.CreditsPerCrate} 信用点 = {amount}。"));
            resourceGrants.Add(new("supply-crates", "credits", amount, "p2", null, null)
            {
                Label = "物资箱", Editable = true, CrateCount = board.ClaimedSupplyCrates
            });
        }

        foreach (var grant in resourceGrants.Where(grant => grant.ChooseHero != true && !grant.MayDefer))
            fixedBalances = PreparationRules.AddBalance(campaign, fixedBalances,
                grant.Seat, grant.Resource, grant.HeroId, grant.Amount);

        var sides = new CampaignSides(new(values["p1"].ToArray(), items["p1"].ToArray()),
            new(values["p2"].ToArray(), items["p2"].ToArray()));
        if (prepared)
            sides = PreparationRules.KeepResourceRows(fixedBalances, sides);
        return new(sides, notes.ToArray(), campaign.Version)
        {
            CardGrants = cardGrants.Count == 0 ? null : cardGrants.ToArray(),
            ResourceGrants = resourceGrants.Count == 0 ? null : resourceGrants.ToArray(),
            OwnerNotes = ownerNotes.Count == 0 ? null : ownerNotes.ToArray(),
            Calculations = calculations.Count == 0 ? null : calculations.ToArray(),
            EarnedVillainUnitDefIds = earnedVillains.Count == 0 ? null : [.. earnedVillains],
            AgendaDrawGrants = agendaDrawGrants.Count == 0 ? null : [.. agendaDrawGrants],
            AgendaDraws = agendaDraws,
            OptionalAgendaDraws = optionalAgendaDraws.Count == 0 ? null : [.. optionalAgendaDraws]
        };
    }

    public static void RegisterChoices(RuleHooks hooks) => hooks.RegisterChoice(RewardChoice, ResolveChoice);

    // 手动指定结果时，奖励归哪名英雄在结算页选（recipients 为假）。选哪张牌一律在这里问。
    public static void ContinueChoices(RuleBatchContext context, CampaignResolution resolution, bool recipients)
    {
        var preview = resolution.RewardPreview;
        if (preview.CardGrants?.FirstOrDefault(grant => !grant.Deferred && grant.Options is not null) is { } pick)
        {
            var choices = pick.Options!.Select(id => context.Room.Package.Cards.Single(item => item.Id == id))
                .Select(item => new ChoiceOptionView(CardOptionPrefix + item.Id, ContentName.Display(item.Name, item.NameZh)));
            context.Ask(pick.Seat, RewardChoice, "领取哪张奖励牌？", [.. choices], RewardChoice,
                JsonSerializer.SerializeToElement(pick.Id, Database.Json));
            return;
        }

        if (!recipients)
            return;
        var card = preview.CardGrants?.FirstOrDefault(grant => !grant.Deferred && (grant.ChooseHero == true || grant.MayDefer));
        if (card is not null)
        {
            var definition = context.Room.Package.Cards.Single(item => item.Id == card.CardDefId);
            Ask(card.Id, card.Seat, card.ChooseHero == true, card.MayDefer,
                ContentName.Display(definition.Name, definition.NameZh));
            return;
        }

        var resource = preview.ResourceGrants?.FirstOrDefault(grant => !grant.Deferred && (grant.ChooseHero == true || grant.MayDefer));
        if (resource is not null)
        {
            var label = ResourceName(resource.Resource);
            Ask(resource.Id, resource.Seat, resource.ChooseHero == true, resource.MayDefer, $"{resource.Amount} {label}");
        }

        void Ask(string id, string seat, bool chooseHero, bool mayDefer, string label)
        {
            var options = chooseHero
                ? context.Story!.ActiveCampaign().Story!.Heroes.Select(hero =>
                    new ChoiceOptionView(HeroOptionPrefix + hero.Id, ContentName.Display(hero.Name, hero.NameZh))).ToList()
                : [new(AcceptOption, "现在领取")];
            if (mayDefer)
                options.Add(new(DeferOption, "下次结算再领"));
            context.Ask(seat, RewardChoice, $"确认奖励「{label}」", [.. options], RewardChoice,
                JsonSerializer.SerializeToElement(id, Database.Json));
        }
    }

    private static void ResolveChoice(RuleBatchContext context, string option, JsonElement? data)
    {
        var story = context.Board.Story!;
        var resolution = story.Resolution!;
        var preview = resolution.RewardPreview;
        var grantId = data!.Value.GetString();
        var defer = option == DeferOption;
        var chosen = option.StartsWith(HeroOptionPrefix, StringComparison.Ordinal) ? option[HeroOptionPrefix.Length..] : null;
        var card = option.StartsWith(CardOptionPrefix, StringComparison.Ordinal) ? option[CardOptionPrefix.Length..] : null;

        if (preview.CardGrants?.Any(grant => grant.Id == grantId) == true)
            preview = preview with
            {
                CardGrants = preview.CardGrants.Select(grant => grant.Id != grantId ? grant : defer
                    ? grant with { Deferred = true }
                    : grant with { HeroId = chosen ?? grant.HeroId, CardDefId = card ?? grant.CardDefId, Options = null,
                        ChooseHero = null, MayDefer = false }).ToArray()
            };
        else
        {
            var resource = preview.ResourceGrants!.Single(grant => grant.Id == grantId);
            var updated = defer ? resource with { Deferred = true }
                : resource with { HeroId = chosen ?? resource.HeroId, ChooseHero = null, MayDefer = false };
            var sides = defer ? preview.Sides : PreparationRules.AddBalance(context.Story!.ActiveCampaign(),
                preview.Sides, updated.Seat, updated.Resource, updated.HeroId, updated.Amount);
            preview = preview with
            {
                ResourceGrants = preview.ResourceGrants!.Select(grant => grant.Id == grantId ? updated : grant).ToArray(),
                Sides = sides
            };
        }

        story.Resolution = resolution with { RewardPreview = preview };
        context.Log(RewardChoice, defer ? "延后领取任务奖励" : "已确认任务奖励的接收方式", context.Seat);
    }

    public static RewardPreview EditAmounts(Campaign campaign, RewardPreview preview, ResourceAmountEdit[] edits)
    {
        var grants = preview.ResourceGrants?.ToArray() ?? [];
        var sides = preview.Sides;
        var edited = new HashSet<string>();
        var calculations = preview.Calculations?.ToList() ?? [];
        foreach (var edit in edits)
        {
            if (edit is null || edit.Amount < 0 || !edited.Add(edit.GrantId))
                throw new OperationError("奖励金额无效或重复");
            var index = Array.FindIndex(grants, grant => grant.Editable && grant.Id == edit.GrantId);
            if (index < 0)
                throw new OperationError("找不到可编辑的奖励");
            var grant = grants[index];
            grants[index] = grant with { Amount = edit.Amount };
            if (edit.Amount != grant.Amount)
                calculations.Add(new($"调整「{grant.Label ?? grant.Resource}」奖励，{grant.Amount} → {edit.Amount}。"));
            sides = PreparationRules.AddBalance(campaign, sides, grant.Seat, grant.Resource, grant.HeroId, edit.Amount - grant.Amount);
        }

        return preview with { ResourceGrants = grants, Sides = sides,
            Calculations = calculations.Count == 0 ? null : [.. calculations] };
    }

    public static Campaign Confirm(Campaign campaign, CampaignSettlement settlement, RewardPreview preview,
        List<LogChange>? ledger = null)
    {
        var sides = PreparationRules.KeepResourceRows(campaign.Sides, settlement.Sides);
        return Grant(campaign with { Sides = sides }, preview, settlement.CardRecipients, settlement.ResourceRecipients, ledger);
    }

    // 最后一项后续任务消失后，固定奖励立即到账。需指定英雄的奖励留给所属座位逐项选择。
    internal static Campaign ClaimFinalRewards(Campaign campaign, string? grantId = null, string? heroId = null,
        List<LogChange>? ledger = null)
    {
        var story = campaign.Story!;
        if (story.DeferredCards.Length == 0 && story.DeferredResources.Length == 0)
            return campaign;
        var preview = new RewardPreview(campaign.Sides, [])
        {
            CardGrants = story.DeferredCards.Select(grant => grant.ChooseHero == true && grant.Id != grantId
                ? grant : grant with { Deferred = false, ChooseHero = null,
                    HeroId = grant.ChooseHero == true ? heroId : grant.HeroId }).ToArray(),
            ResourceGrants = story.DeferredResources.Select(grant => grant.ChooseHero == true && grant.Id != grantId
                ? grant : grant with { Deferred = false, ChooseHero = null,
                    HeroId = grant.ChooseHero == true ? heroId : grant.HeroId }).ToArray()
        };
        return Grant(campaign, preview, null, null, ledger);
    }

    internal static (string Id, string Seat, string Label, bool ChooseHero)? FinalReward(Campaign campaign)
    {
        if (campaign is not { ActiveRoomId: null, Story: { Finished: true } story })
            return null;
        if (story.DeferredCards.FirstOrDefault() is { } card)
            return (card.Id, card.Seat, PreparationRules.CardName(story, card.CardDefId), card.ChooseHero == true);
        if (story.DeferredResources.FirstOrDefault() is { } resource)
            return (resource.Id, resource.Seat, $"{resource.Amount} {resource.Label ?? resource.Resource}", resource.ChooseHero == true);
        return null;
    }

    private static Campaign Grant(Campaign campaign, RewardPreview preview, RewardRecipient[]? cardChoices,
        RewardRecipient[]? resourceChoices, List<LogChange>? ledger)
    {
        var cards = (preview.CardGrants ?? []).Where(grant => !grant.Deferred).ToArray();
        var resources = (preview.ResourceGrants ?? []).Where(grant => !grant.Deferred).ToArray();
        var cardRecipients = Recipients(cardChoices, cards.Where(grant => grant.ChooseHero == true).Select(grant => grant.Id));
        var resourceRecipients = Recipients(resourceChoices, resources.Where(grant => grant.ChooseHero == true).Select(grant => grant.Id));
        var story = campaign.Story!;
        var sides = campaign.Sides;
        var owned = campaign.OwnedCards.ToList();
        foreach (var grant in cards)
        {
            var hero = grant.ChooseHero == true ? cardRecipients[grant.Id] : grant.HeroId;
            PreparationRules.RequireHero(story, grant.Seat, hero);
            for (var index = 0; index < grant.Count; index++)
            {
                var card = PreparationRules.NewCard(story, grant.CardDefId, grant.Seat, hero, "reward");
                owned.Add(card);
                ledger?.Add(CampaignCardMoves.Move("reward", "owned", card, ledger.Count + 1));
            }
        }
        foreach (var grant in resources)
        {
            var hero = grant.ChooseHero == true ? resourceRecipients[grant.Id] : grant.HeroId;
            sides = PreparationRules.AddBalance(campaign, sides, grant.Seat, grant.Resource, hero, grant.Amount,
                ledger: ledger, source: grant.Label ?? "任务奖励");
        }
        return campaign with
        {
            Sides = sides,
            OwnedCards = owned.ToArray(),
            Story = story with
            {
                DeferredCards = (preview.CardGrants ?? []).Where(grant => grant.Deferred).ToArray(),
                DeferredResources = (preview.ResourceGrants ?? []).Where(grant => grant.Deferred).ToArray()
            }
        };
    }

    private static Dictionary<string, string> Recipients(RewardRecipient[]? recipients, IEnumerable<string> expected)
    {
        var choices = new Dictionary<string, string>();
        foreach (var recipient in recipients ?? [])
            if (recipient is null || string.IsNullOrWhiteSpace(recipient.HeroId) || string.IsNullOrWhiteSpace(recipient.GrantId)
                || !choices.TryAdd(recipient.GrantId, recipient.HeroId))
                throw PreparationRules.BadRequest("奖励接收者无效或重复");
        if (!choices.Keys.ToHashSet().SetEquals(expected))
            throw PreparationRules.BadRequest("请选择每项奖励的接收英雄");
        return choices;
    }

    private static void AddValue(List<CampaignValue> values, string name, string? group, int amount)
    {
        var index = values.FindIndex(item => item.Resource is null && item.Name == name && item.Group == group);
        if (index < 0)
            values.Add(new(name, amount, group));
        else
            values[index] = values[index] with { Value = values[index].Value + amount };
    }

    private static void AddItem(List<CampaignItem> items, Reward reward, string name, string? group, int amount)
    {
        var index = items.FindIndex(item => item.Name == name && item.Group == group && item.CardDefId == reward.CardDefId);
        var count = Math.Max(0, checked((index < 0 ? 0 : items[index].Count) + amount));
        if (index >= 0)
            items[index] = items[index] with { Count = count };
        else if (count > 0)
            items.Add(new(name, count, reward.CardDefId, group));
    }
}
