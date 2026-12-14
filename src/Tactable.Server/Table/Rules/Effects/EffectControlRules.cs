using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static bool ControlBlocked(RoomState room, BoardState board, FigureView figure)
    {
        if (room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.ControlCheck)) != true)
            return false;

        var window = new EffectWindow(figure.Owner, figure.Id, Values: Fields(
            ("control.figure", figure.Id), ("control.figureCost", FigureCost(room, board, figure))));
        var trigger = new RuleTrigger(RuleTiming.ControlCheck, figure.Id,
            JsonSerializer.SerializeToElement(window, Database.Json), figure.Owner);
        var rules = new RuleBatchContext(room, board, figure.Owner, null, ProjectedHooks,
            new("control-check"), preview: true);
        window = ReadWindow(rules, trigger);

        foreach (var source in Discover(rules, trigger))
        {
            var operation = source.Definition.Operations[0];
            var execution = new EffectExecution(rules, new(source, trigger, window));
            var applies = operation.Arguments?.TryGetValue("target", out var value) == true
                ? execution.MatchesFigureScope(value.Deserialize<TargetSpec>(Database.Json)!, figure.Id)
                : source.FigureId == figure.Id;
            if (applies && execution.Matches(source.Definition.Conditions))
                return true;
        }
        return false;
    }
}
