using System.Text.Json;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static bool DamageRecoveryBlocked(RoomState room, BoardState board, FigureView figure) =>
        HasDamageRule(room, board, figure, RuleTiming.DamageRecoverCheck);

    internal static bool DefeatDeferred(RoomState room, BoardState board, FigureView figure) =>
        HasDamageRule(room, board, figure, RuleTiming.FigureDefeatCheck)
        && !board.Effects.Activations.Any(item => item.Round == board.Round && item.FigureId == figure.Id
            && (item.Completed ?? (item.ActivationId != board.Activation?.Id
                && item.ActivationId != board.ActionState.SuspendedActivation?.Activation?.Id)));

    private static bool HasDamageRule(RoomState room, BoardState board, FigureView figure, string timing)
    {
        if (room.Package.Effects?.Any(effect => effect.Timing.Contains(timing)) != true)
            return false;

        var data = JsonSerializer.SerializeToElement(new EffectWindow(figure.Owner, figure.Id), Database.Json);
        var trigger = new RuleTrigger(timing, figure.Id, data, figure.Owner);
        var rules = new RuleBatchContext(room, board, figure.Owner, null, ProjectedHooks, new(timing), preview: true);
        var window = ReadWindow(rules, trigger);
        return Discover(rules, trigger).Any(source => source.FigureId == figure.Id
            && new EffectExecution(rules, new(source, trigger, window)).Matches(source.Definition.Conditions));
    }
}
