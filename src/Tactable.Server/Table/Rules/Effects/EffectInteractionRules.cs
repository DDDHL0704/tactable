using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static bool HasBeforeInteraction(RoomState room) =>
        room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.InteractBefore)) == true;

    internal static bool MissionRespondsToInteraction(RoomState room, BoardState board) =>
        SkirmishControl.Scenario(room, board) is { } scenario && room.Package.Effects?.Any(effect =>
            effect.Source.Kind == "scenario" && effect.Source.Ref == scenario.Id
            && (effect.Timing.Contains(RuleTiming.InteractAfter) || effect.Timing.Contains(RuleTiming.InteractBefore))) == true;

    internal static bool CanRespondBeforeInteraction(RoomState room, BoardState board, EffectWindow window)
    {
        if (!HasBeforeInteraction(room))
            return false;
        var seat = window.Seat!;
        var trigger = new RuleTrigger(RuleTiming.InteractBefore, "interact-preview",
            JsonSerializer.SerializeToElement(window, Database.Json), seat);
        var rules = new RuleBatchContext(room, board, seat, null, ProjectedHooks,
            new("interact-preview"), preview: true);
        window = ReadWindow(rules, trigger);
        var audience = EventAudience(window);
        return Discover(rules, trigger, offerActivated: true).Any(source =>
        {
            var execution = new EffectExecution(rules, new(source, trigger, window));
            return source.Definition.Fallback != "manual" && source.Definition.Cost?.Type != "surge"
                && (audience is not ("p1" or "p2") || audience == source.Seat)
                && StoryVisibility.Allows(audience, source.Seat) && !LimitReached(board, source)
                && execution.Matches(source.Definition.Conditions)
                && execution.CanPayPreviewCosts();
        });
    }

    internal static string? InteractionBlocked(RoomState room, BoardState board, FigureView actor, string? targetKind = null,
        string? targetId = null, bool asHero = false, bool allowCrate = true)
    {
        if (!asHero && board.Groups.Find(g => g.Id == actor.GroupId)?.IsCompanion == true
            && !(allowCrate && targetKind is null && CanCarrySupplyCrates(room, board, actor)))
            return "同伴不能进行普通互动";
        return InteractionChecks(room, board, actor, "blockInteraction", targetKind, targetId).Any()
            ? "该棋子当前不能互动" : null;
    }

    internal static bool CanCarrySupplyCrates(RoomState room, BoardState board, FigureView actor) =>
        board.Story is not null && actor.Owner == "p2"
        && board.Groups.Find(group => group.Id == actor.GroupId)?.CompanionOfFigureId is not null
        && room.Package.Units.Any(unit => unit.Id == actor.UnitDefId && unit.CanCarrySupplyCrates);

    internal static bool CanUseHeroInteraction(RoomState room, BoardState board, FigureView actor, string attribute) =>
        InteractionChecks(room, board, actor, "allowHeroInteraction").Any(operation =>
            operation.Arguments!["attributes"].EnumerateArray().Any(value => value.GetString() == attribute));

    private static IEnumerable<EffectOp> InteractionChecks(RoomState room, BoardState board, FigureView actor,
        string operationType, string? targetKind = null, string? targetId = null)
    {
        if (room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.InteractCheck)
                && effect.Operations[0].Type == operationType) != true)
            yield break;

        var window = new EffectWindow(actor.Owner, actor.Id, Values: Fields(
            ("interact.figure", actor.Id), ("interact.figureCost", FigureCost(room, board, actor)),
            ("interact.targetKind", targetKind), ("interact.target", targetId)));
        var trigger = new RuleTrigger(RuleTiming.InteractCheck, actor.Id,
            JsonSerializer.SerializeToElement(window, Database.Json), actor.Owner);
        var rules = new RuleBatchContext(room, board, actor.Owner, null, ProjectedHooks,
            new("interact-check"), preview: true);
        window = ReadWindow(rules, trigger);

        // 候选投影和提交共用只读判定。默认只限制来源棋子，也可限制目标筛选命中的发起者。
        foreach (var source in Discover(rules, trigger))
        {
            var operation = source.Definition.Operations[0];
            if (operation.Type != operationType)
                continue;
            var execution = new EffectExecution(rules, new(source, trigger, window));
            var applies = operation.Arguments?.TryGetValue("target", out var value) == true
                ? execution.MatchesFigureScope(value.Deserialize<TargetSpec>(Database.Json)!, actor.Id)
                : source.FigureId == actor.Id || source.Definition.Source.Kind == "scenario";
            if (applies && execution.Matches(source.Definition.Conditions))
                yield return operation;
        }
    }

    internal static int? FigureCost(RoomState room, BoardState board, FigureView figure)
    {
        if (board.Groups.Find(group => group.Id == figure.GroupId)?.IsCompanion == true)
            return 0;
        var unit = room.Package.Units.FirstOrDefault(unit => unit.Id == figure.UnitDefId);
        return unit is { Figures: 1 } ? unit.Cost : unit?.ReinforceCost;
    }
}
