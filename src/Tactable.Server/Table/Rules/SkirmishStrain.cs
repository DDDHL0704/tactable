using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

// 规则参考手册第 23 页。遭遇战棋子受疲劳改为受等量伤害，控制方可以先从指令牌堆顶弃牌抵消。
// 效果和流血共用选项、提示和弃牌，只有暂停后的续跑方式不同。
internal static class SkirmishStrain
{
    private const string Handler = "skirmish.preventStrain";
    private sealed record Pending(string FigureId, int Amount, string? ConditionId = null);

    internal static void Register(RuleHooks hooks) => hooks.RegisterChoice(Handler, Resolve);

    // 对方有双倍弃牌的升级牌时，两张抵消一点。
    private static int CardsPerPoint(RuleBatchContext rules, FigureView figure) =>
        SkirmishRoster.HasUpgrade(rules, EffectRuntime.Opponent(figure.Owner), u => u.DoubleEnemyStrainDiscard) ? 2 : 1;

    private static ZoneState? Zone(RuleBatchContext rules, FigureView figure, string kind) =>
        rules.Board.Zones.Find(zone => zone.Id == $"{figure.Owner}-{kind}" && !zone.Disabled);

    // 只展示张数。不能查看牌堆顶的牌，也不能跳过不符合条件的牌。选项编号是弃牌张数，没有可弃的牌时为空。
    internal static ChoiceOptionView[] Options(RuleBatchContext rules, FigureView figure, int amount)
    {
        if (amount == 0 || Zone(rules, figure, "deck") is not { } deck || Zone(rules, figure, "discard") is null)
            return [];

        var commandCards = rules.Room.Package.Cards.Where(card => card.Deck == "command")
            .Select(card => card.Id).ToHashSet();
        var cost = CardsPerPoint(rules, figure);
        var usable = deck.Cards.Take((int)Math.Min(deck.Cards.Count, (long)amount * cost))
            .TakeWhile(card => !card.Disabled && card.DefId is { } defId && commandCards.Contains(defId)).Count();
        return Enumerable.Range(1, usable / cost)
            .Select(points => new ChoiceOptionView((points * cost).ToString(), $"弃{points * cost}张抵{points}点")).ToArray();
    }

    internal static string Prompt(RuleBatchContext rules, FigureView figure, int amount) =>
        $"{GroupDisplay.InSentence(rules.Room, rules.Board, figure, figure.Owner)}受{amount}疲劳，要不要弃牌堆顶的指令牌抵消？";

    // 按已确认的选项弃牌，返回抵消的点数。
    internal static int Discard(RuleBatchContext rules, FigureView figure, int count)
    {
        var deck = Zone(rules, figure, "deck")!;
        var discard = Zone(rules, figure, "discard")!;
        for (var index = 0; index < count; index++)
        {
            var card = deck.Cards[index];
            rules.Board.Effects.CardOrigins.TryAdd(card.Id, new(deck.Id, index, card.SecretOwner));
            var moved = card with { FaceUp = true, SecretOwner = null, AttachedToGroupId = null };
            discard.Cards.Add(moved);
            rules.MoveCard(deck, discard, card, moved);
            EffectRuntime.EnqueueDiscard(rules, figure.Owner, moved, deck.Id);
        }
        deck.Cards.RemoveRange(0, count);
        return count / CardsPerPoint(rules, figure);
    }

    // 流血在行动后的钩子里结算，没有效果进度可存，由待选自己带上棋子和点数。
    internal static void Suffer(RuleBatchContext rules, FigureView figure, int amount, ChoiceSource? source)
    {
        // 待选可能跨重启。只保存触发时就能公开的来源，旧待选不补猜。
        var conditionId = source?.For(null) is { Kind: "condition" } condition ? condition.Id : null;
        var options = rules.Room.Mode == "skirmish" ? Options(rules, figure, amount) : [];
        if (options.Length == 0)
        {
            FigureDamage.ChangeStrain(rules, figure.Id, StrainMode.Suffer, amount, out _, conditionId: conditionId);
            return;
        }
        rules.Ask(figure.Owner, "effect", Prompt(rules, figure, amount), [.. options, new(EffectRuntime.Skip, "跳过")],
            Handler, JsonSerializer.SerializeToElement(new Pending(figure.Id, amount, conditionId), Database.Json),
            source: source, figureId: figure.Id);
    }

    private static void Resolve(RuleBatchContext rules, string option, JsonElement? data)
    {
        var pending = data!.Value.Deserialize<Pending>(Database.Json)!;
        var figure = FigureDamage.RequireFigure(rules.Board, pending.FigureId);
        var prevented = 0;
        if (option != EffectRuntime.Skip)
        {
            var count = int.Parse(option);
            prevented = Discard(rules, figure, count);
            rules.Log("figure.strain", $"{GroupDisplay.InSentence(rules.Room, rules.Board, figure)}从牌堆顶弃置 {count} 张指令牌，抵消 {prevented} 点疲劳",
                FigureDamage.Audience(rules.Board, figure.Id));
        }
        FigureDamage.ChangeStrain(rules, figure.Id, StrainMode.Suffer, pending.Amount - prevented,
            out _, conditionId: pending.ConditionId);
    }
}
