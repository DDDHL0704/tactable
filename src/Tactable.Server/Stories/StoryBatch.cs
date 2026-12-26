using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed record StorySignal(string Id, string? FigureId, string? ParentTiming = null);

internal static class StoryBatch
{
    internal const string SignalTiming = "story.signal";

    private static readonly string[] Timings =
    [
        RuleTiming.RoundStart, RuleTiming.ActivationStart, RuleTiming.ActivationEnd, RuleTiming.AfterAction,
        RuleTiming.FigureDefeated, RuleTiming.RoundStatus, RuleTiming.RoundEnd, RuleTiming.DeployWindowClosed,
        RuleTiming.RestAfter
    ];

    public static void Register(RuleHooks hooks)
    {
        foreach (var timing in Timings)
        {
            // 同一个处理器按房间剧本的数组顺序检查，避免为每份内容包修改全局注册表。
            hooks.Register(timing, RuleHookScope.Mission, int.MinValue, $"story:{timing}",
                (context, trigger) =>
                {
                    if (context.Story is not { } story)
                        return;

                    if (trigger.Timing == RuleTiming.AfterAction)
                    {
                        var moveGrant = trigger.Data is { } data && data.TryGetProperty("moveGrant", out var grant)
                            ? grant.Deserialize<MoveActionGrant>(Database.Json) : null;
                        story.RunAfterAction(moveGrant);
                    }
                    else
                        story.RunStoryTiming(trigger.Timing);
                });
        }

        hooks.RegisterContinuation(SignalTiming,
            (context, trigger) => context.Story?.RunSignal(trigger.Data!.Value.Deserialize<StorySignal>(Database.Json)!));

        hooks.RegisterChoice(StoryEngine.ChoiceKind, (context, option, data) =>
            context.Story!.ResumeStoryChoice(option, data!.Value));
        hooks.RegisterChoice(StoryEngine.PlacementChoiceKind, (context, option, data) =>
            context.Story!.ResumePlacement(option, data!.Value));
        hooks.RegisterChoice(StoryEngine.AllyReservationChoice, (context, option, data) =>
            context.Story!.ResumeAllyReservation(option, data!.Value));
        hooks.RegisterChoice(StoryEngine.GroundTokenChoiceKind, (context, option, data) =>
            context.Story!.ResumeGroundToken(option, data!.Value));
        hooks.RegisterChoice(StoryEngine.DoorPushKind, (context, option, data) =>
            context.Story!.ResumeDoorPush(option, data!.Value));
        hooks.RegisterChoice(StoryEngine.CarrierChoiceKind, (context, option, data) =>
            context.Story!.ResumeCarrierChoice(option, data!.Value));
        hooks.RegisterChoice(StoryEngine.HeroRoleChoiceKind, (context, option, data) =>
            context.Story!.ResumeHeroRole(option, data!.Value));
        hooks.RegisterChoice(StoryEngine.FigureAdjustmentChoiceKind, (context, option, data) =>
            context.Story!.ResumeFigureAdjustmentChoice(option, data!.Value));
        hooks.RegisterChoice(StoryEngine.FigureTestTargetChoiceKind, (context, option, data) =>
            context.Story!.ResumeFigureTestTargetChoice(option, data!.Value));
        hooks.RegisterContinuation(StoryEngine.TrackerAdjustmentContinuation,
            (context, trigger) => context.Story!.ResumeTrackerAdjustment(trigger.Data!.Value));
        hooks.RegisterContinuation(StoryEngine.InsertedActionsContinuation,
            (context, trigger) => context.Story!.ResumeAfterInsertedActions(trigger.Data!.Value));
        Campaigns.CampaignRewards.RegisterChoices(hooks);
    }

    public static bool IsStoryTiming(string? timing) => Timings.Contains(timing);
}
