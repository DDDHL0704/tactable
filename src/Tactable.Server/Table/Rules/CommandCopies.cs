using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static partial class CommandPlay
{
    private const string PhysicalChoice = "command.physical";
    private sealed record PhysicalRequest(string Seat, string? FigureId, string DefId, EffectContinuation? Response);

    // 同名响应只询问一次。确认使用后再决定消耗原牌还是可用的复制牌。
    private static void SelectPhysical(RuleBatchContext rules, string seat, string id, string? figureId,
        string? defId, EffectContinuation? response)
    {
        var hand = Zone(rules, seat, "hand");
        var def = rules.Room.Package.Cards.Single(d => d.Id == (defId ?? HandCard(rules, hand, id)?.DefId));
        var candidates = WithCopies(rules, PlayableCards(rules, hand))
            .Where(c => c.DefId == def.Id && CanRespond(rules, hand, c, def, seat, figureId))
            .DistinctBy(c => c.CommandOriginalDefId).ToArray();
        if (candidates.Length > 1)
        {
            rules.Ask(seat, "effect", "实际打出手里哪张牌？",
                candidates.Select(c => new ChoiceOptionView(c.Id, PlayLabel(rules, c, def)) { CardId = c.Id }).ToArray(), PhysicalChoice,
                JsonSerializer.SerializeToElement(new PhysicalRequest(seat, figureId, def.Id, response), Database.Json),
                resumeSeat: rules.Seat,
                source: new(ChoiceSource.Card(rules.Room.Package, def.Id), StoryVisibility.Only(seat)));
            return;
        }
        Reveal(rules, new(seat, [new(id, figureId, def.Id)]), response, phase: response is null);
    }

    private static void ResolvePhysical(RuleBatchContext rules, string option, JsonElement? data)
    {
        var (seat, figureId, defId, response) = data!.Value.Deserialize<PhysicalRequest>(Database.Json)!;
        if (response is not null)
        {
            var source = response.Source;
            response = response with { Source = source with { CardId = option,
                Id = EffectRuntime.InstanceId(rules.Room.Package.Id, source.Definition.Id, option) } };
        }
        Reveal(rules, new(seat, [new(option, figureId, defId)]), response, phase: response is null);
    }

    private const string CopyChoice = "command.copy";
    private sealed record CopyRequest(Batch Batch, int Index);

    // 只借用牌定义，弃牌堆中的实例不移动。同名模板在两个弃牌堆中也只出现一次。
    private static IEnumerable<CardDef> Templates(RuleBatchContext rules, string tag)
    {
        var package = rules.Room.Package;
        var ids = rules.Board.Zones.Where(z => z.Id is "p1-discard" or "p2-discard"
                && z is { Kind: "discard", Disabled: false, Visibility: "all" })
            .SelectMany(z => z.Cards).Where(c => c.FaceUp && !c.Disabled && c.SecretOwner is null)
            .Select(c => c.DefId).ToHashSet();
        return package.Cards.Where(c => ids.Contains(c.Id) && c is
            {
                Deck: "command", CommandCopyTag: null, CommandCancel: null, CommandCancelNext: false,
                CommandStayInPlay: false, CommandAttachToUserGroup: false, CommandUser.Tags: { } tags
            } && tags.Contains(tag)).DistinctBy(c => c.Name);
    }

    internal static IEnumerable<CardView> WithCopies(RuleBatchContext rules, IEnumerable<CardView> cards)
    {
        foreach (var card in cards)
        {
            yield return card;
            if (!card.Disabled && rules.Room.Mode == "skirmish"
                && rules.Room.Package.Cards.FirstOrDefault(d => d.Id == card.DefId)?.CommandCopyTag is { } tag)
                foreach (var template in Templates(rules, tag))
                    yield return card with { DefId = template.Id, CommandOriginalDefId = card.DefId };
        }
    }

    private static bool EligibleForCard(RuleBatchContext rules, string seat, string? figureId, CardView card, CardDef def)
    {
        if (card.CommandOriginalDefId is not { } original)
            return Eligible(rules, seat, figureId, def.CommandUser);
        // 仅忽略被复制牌的阵营，实体牌的阵营和使用者限制仍然有效。
        return Eligible(rules, seat, figureId, rules.Room.Package.Cards.Single(c => c.Id == original).CommandUser)
            && Eligible(rules, seat, figureId, def.CommandUser! with { Faction = null });
    }

    internal static string PlayLabel(RuleBatchContext rules, CardView card, CardDef def)
    {
        var label = ContentName.Display(def.Name, def.NameZh);
        if (card.CommandOriginalDefId is not { } original)
            return label;
        var source = rules.Room.Package.Cards.Single(c => c.Id == original);
        return $"{ContentName.Display(source.Name, source.NameZh)}（复制「{label}」）";
    }

    private const string NoCopy = "弃牌堆中没有当前可主动打出的复制目标";

    private static (int Index, ChoiceOptionView[] Options)? NextCopy(RuleBatchContext rules, Batch batch)
    {
        var hand = Zone(rules, batch.Seat, "hand");
        var package = rules.Room.Package;
        var names = batch.Plays.Select(p => p.CopyDefId ?? HandCard(rules, hand, p.CardId)!.DefId)
            .Select(id => package.Cards.Single(c => c.Id == id).Name).ToHashSet();
        for (var i = 0; i < batch.Plays.Length; i++)
        {
            var play = batch.Plays[i];
            var card = HandCard(rules, hand, play.CardId)!;
            if (play.CopyDefId is not null || package.Cards.Single(c => c.Id == card.DefId).CommandCopyTag is not { } tag)
                continue;
            var options = Templates(rules, tag).Where(d => d.CommandWindow is null && !names.Contains(d.Name)
                && Eligible(rules, batch.Seat, play.FigureId, d.CommandUser! with { Faction = null })
                && package.Effects?.Any(e => e.Source.Kind == "card" && e.Source.Ref == d.Id
                    && e.Timing.Contains(RuleTiming.CommandCardPlay) && e.Fallback is null) == true
                && CommandPlayError(rules, batch.Seat, play, d) is null)
                .Select(d => new ChoiceOptionView(d.Id, ContentName.Display(d.Name, d.NameZh))
                    { Source = ChoiceSource.Card(package, d.Id) }).ToArray();
            return (i, options);
        }
        return null;
    }

    private static void SelectCopies(RuleBatchContext rules, Batch batch)
    {
        if (NextCopy(rules, batch) is { } next)
        {
            var (i, options) = next;
            if (options.Length == 0)
                throw new OperationError(NoCopy);
            rules.Ask(batch.Seat, "effect", "复制哪张指令牌？", options, CopyChoice,
                JsonSerializer.SerializeToElement(new CopyRequest(batch, i), Database.Json), resumeSeat: rules.Seat, hideOptionCount: true);
            return;
        }
        Reveal(rules, batch);
    }

    private static void ResolveCopy(RuleBatchContext rules, string option, JsonElement? data)
    {
        var (batch, index) = data!.Value.Deserialize<CopyRequest>(Database.Json)!;
        batch.Plays[index] = batch.Plays[index] with { CopyDefId = option };
        SelectCopies(rules, batch);
    }
}
