using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

// 待选从哪张牌、哪个单位、哪种状态或哪个任务来。Audience 沿用日志的可见范围，空值是双方可见。
internal sealed record ChoiceSource(ChoiceSourceView Shown, string? Audience = null, string? FigureId = null)
{
    internal ChoiceSourceView? For(string? seat) => StoryVisibility.Allows(Audience, seat) ? Shown : null;

    // 骰卡和预览共用公开的来源文字。同种单位可能有多枚，按实例区分参战者和支援者。
    internal string? AttackLabel(AttackState attack)
    {
        var source = For(null);
        if (source?.Ability is not { } ability)
            return source?.Label;
        return FigureId == attack.AttackerId || attack.Position?.Target is { Kind: "figure" } target && FigureId == target.Id
            ? ability : $"{source.Label}「{ability}」";
    }

    internal static ChoiceSourceView Of(RuleBatchContext rules, ActiveEffect effect, string? seat = null)
    {
        var source = effect.Definition.Source;
        return source.Kind switch
        {
            "card" => Card(rules.Room.Package, source.Ref),
            // 待选按答题席可见的在场组区分同名，公开记录只看公开组。
            "unit" => new("unit", source.Ref, rules.Board.Figures.Find(figure => figure.Id == effect.FigureId) is { } figure
                ? GroupDisplay.InSentence(rules.Room, rules.Board, figure, seat) : effect.Label) { Ability = effect.AbilityName },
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
