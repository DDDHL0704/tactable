using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal static class StoryBatch
{
    private static readonly string[] Timings =
    [
        RuleTiming.RoundStart, RuleTiming.ActivationStart, RuleTiming.ActivationEnd, RuleTiming.AfterAction,
        RuleTiming.FigureDefeated, RuleTiming.RoundStatus, RuleTiming.RoundEnd
    ];

    public static bool IsStoryTiming(string? timing) => Timings.Contains(timing);
}
