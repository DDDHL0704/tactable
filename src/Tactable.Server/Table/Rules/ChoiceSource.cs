using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

// 待选从哪张牌、哪个单位、哪种状态或哪个任务来。Audience 沿用日志的可见范围，空值是双方可见。
internal sealed record ChoiceSource(ChoiceSourceView Shown, string? Audience = null)
{
    internal ChoiceSourceView? For(string? seat) => StoryVisibility.Allows(Audience, seat) ? Shown : null;

    internal static ChoiceSourceView Of(RuleBatchContext rules, ActiveEffect effect)
    {
        var source = effect.Definition.Source;
        return source.Kind switch
        {
            "card" => Card(rules.Room.Package, source.Ref),
            // 同一种单位可能在场好几枚，名称带上编号。
            "unit" => new("unit", source.Ref, rules.Board.Figures.Find(figure => figure.Id == effect.FigureId) is { } figure
                ? GroupDisplay.Figure(rules.Board, figure) : effect.Label),
            "condition" => new("condition", source.Ref, FigureConditionHooks.ConditionName(rules.Room.Package, source.Ref)),
            _ => Mission(rules.Room).Shown
        };
    }

    internal static ChoiceSourceView Card(PackageDef package, string defId) =>
        new("card", defId, package.Cards.FirstOrDefault(card => card.Id == defId) is { } card
            ? ContentName.Display(card.Name, card.NameZh) : defId);

    internal static ChoiceSource Mission(RoomState room) => new(new ChoiceSourceView("mission", room.ScenarioId,
        room.Package.Scenarios.FirstOrDefault(scenario => scenario.Id == room.ScenarioId) is { } scenario
            ? ContentName.Display(scenario.Name, scenario.NameZh) : room.ScenarioId));
}
