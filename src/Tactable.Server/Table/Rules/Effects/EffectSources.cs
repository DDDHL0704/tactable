using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed record ActiveEffect(string Id, RuleHookScope Scope, int Order, EffectDef Definition,
    string Label, string Seat, string? FigureId = null, string? CardId = null, bool Hidden = false);

internal static partial class EffectRuntime
{
    internal const string IdPrefix = "content:";

    internal static IEnumerable<ActiveEffect> Discover(RuleBatchContext rules, RuleTrigger trigger, bool offerActivated = false)
    {
        var board = rules.Board;
        var package = rules.Room.Package;
        var window = ReadWindow(rules, trigger);
        var figures = board.Figures.Where(InPlay).ToLookup(figure => figure.UnitDefId);
        var cards = board.Zones.Where(zone => !zone.Disabled && (zone.Kind == "play" ||
                trigger.Timing == RuleTiming.CardDraw && zone.Kind == "hand"))
            .SelectMany(zone => zone.Cards.Where(card => !card.Disabled && card.DefId is not null &&
                (zone.Kind == "play" || card.Id == window.CardId))
                .Select(card => (Zone: zone, Card: card))).ToLookup(item => item.Card.DefId);
        var definitions = package.Effects ?? [];

        for (var order = 0; order < definitions.Length; order++)
        {
            var effect = definitions[order];
            if (!effect.Timing.Contains(trigger.Timing) ||
                window.EffectId is { } selected && selected != effect.Id && !selected.StartsWith(IdPrefix, StringComparison.Ordinal) ||
                effect.Mode == "activated" && window.EffectId is null && !offerActivated && effect.Fallback != "manual")
                continue;

            foreach (var source in Sources(effect))
                if ((window.EffectId is not { } id || id == effect.Id || id == source.Id)
                    && (effect.Mode != "activated" || source.Seat == window.Seat)
                    && (effect.Mode != "activated" || window.FigureId is null || source.FigureId is null
                        || source.FigureId == window.FigureId))
                    yield return source;

            IEnumerable<ActiveEffect> Sources(EffectDef definition)
            {
                var source = definition.Source;
                switch (source.Kind)
                {
                    case "unit":
                        foreach (var figure in figures[source.Ref])
                            yield return Entry(figure.Id, figure.Label, figure.Owner, figure.Id, hidden:
                                !StoryVisibility.CanSeeGroup(board, figure.GroupId, Opponent(figure.Owner)));
                        break;
                    case "condition":
                        foreach (var figure in board.Figures.Where(figure => InPlay(figure) && figure.Conditions.Contains(source.Ref)))
                            yield return Entry(figure.Id, figure.Label, figure.Owner, figure.Id, hidden:
                                !StoryVisibility.CanSeeGroup(board, figure.GroupId, Opponent(figure.Owner)));
                        break;
                    case "card":
                        foreach (var (zone, card) in cards[source.Ref])
                        {
                            var seat = card.SecretOwner ?? zone.Owner;
                            if (seat is not ("p1" or "p2") || window.CardId is { } selectedCard && window.EffectId is not null && selectedCard != card.Id)
                                continue;
                            var hero = card.HeroId is { } heroId ? board.Groups.Find(group =>
                                (group.HeroId ?? board.Story?.HeroIdsByGroup.GetValueOrDefault(group.Id)) == heroId) : null;
                            var figure = hero is null ? null : board.Figures.Find(item => item.GroupId == hero.Id && InPlay(item));
                            if (hero is not null && figure is null)
                                continue;
                            var def = package.Cards.FirstOrDefault(item => item.Id == card.DefId);
                            yield return Entry(card.Id, def is null ? "场上牌" : ContentName.Display(def.Name, def.NameZh),
                                seat, figure?.Id, card.Id, card.SecretOwner is not null || zone.Visibility != "all" || !card.FaceUp);
                        }
                        break;
                    case "scenario" when source.Ref == rules.Room.ScenarioId:
                    case "mission" when source.Ref == (board.Story?.MissionId ?? rules.Room.MissionId):
                    case "storybook" when source.Ref == board.Story?.StorybookId:
                        yield return Entry(source.Ref, "任务", window.Seat ?? rules.Seat, mission: true);
                        break;
                }
            }

            ActiveEffect Entry(string instance, string label, string seat, string? figureId = null,
                string? cardId = null, bool hidden = false, bool mission = false) =>
                new(IdPrefix + JsonSerializer.Serialize(new[] { package.Id, effect.Id, instance }),
                    mission ? RuleHookScope.Mission : seat == "p1" ? RuleHookScope.P1 : RuleHookScope.P2,
                    order, effect, label, seat, figureId, cardId, hidden);
        }
    }

    internal static bool InPlay(FigureView figure) => !figure.Defeated && !figure.IsWithdrawn
        && figure.X.HasValue && figure.Y.HasValue;

    internal static string Opponent(string seat) => seat == "p1" ? "p2" : "p1";
}
