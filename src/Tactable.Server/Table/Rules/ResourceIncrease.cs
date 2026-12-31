using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static class ResourceIncrease
{
    internal const string Continuation = "resource.increase.complete";
    internal const string Reduction = "reduceResourceIncrease";

    private sealed record Increase(string TrackerId, long Amount, string Source,
        string? After, JsonElement? AfterData, string? Label = null, string? Audience = null,
        string? SourceAudience = null);

    internal static bool CanRespond(RuleBatchContext? rules, TrackerView tracker, long delta, string source)
    {
        // 任务结局同批的威胁变更直接入账，此时普通响应已关闭。
        if (rules is null || rules.Story?.IsEnded == true || tracker.Id != ModePreset.Threat || delta <= 0 || tracker.Value >= ModePreset.ThreatLimit
            || rules.Board.Story?.TrackersWithIncreaseBlocked.Contains(tracker.Id) == true
            || rules.Room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.ResourceBeforeIncrease)) != true)
            return false;

        var data = Data(new(tracker.Id, delta, source, null, null));
        return rules.HasHooks(new(RuleTiming.ResourceBeforeIncrease, "", data, rules.Seat));
    }

    internal static void Begin(RuleBatchContext rules, TrackerView tracker, long delta, string source,
        string? after = null, JsonElement? afterData = null, string? label = null, string? audience = null,
        string? sourceAudience = null) =>
        rules.EnqueueNext(RuleTiming.ResourceBeforeIncrease, RoomState.NewId(),
            Data(new(tracker.Id, delta, source, after, afterData, label, audience, sourceAudience)), Continuation);

    private static JsonElement Data(Increase increase) =>
        JsonSerializer.SerializeToElement(new { increase }, Database.Json);

    internal static void ReadWindow(RuleBatchContext rules, RuleTrigger trigger, Dictionary<string, JsonElement> values)
    {
        var increase = Read(trigger);
        if (increase is null)
            return;
        values["resource.id"] = JsonSerializer.SerializeToElement(increase.TrackerId);
        values["resource.source"] = JsonSerializer.SerializeToElement(increase.Source);
        values["resource.increase"] = JsonSerializer.SerializeToElement(Remaining(increase.Amount,
            rules.EffectOutputs.Where(output => output.TriggerKey == trigger.Key)));
    }

    internal static void Complete(RuleBatchContext rules, RuleTrigger trigger)
    {
        var increase = Read(trigger)!;
        var amount = Remaining(increase.Amount, EffectRuntime.TakeOutputs(rules, trigger.Key));
        var board = rules.Board;
        var index = board.Trackers.FindIndex(tracker => tracker.Id == increase.TrackerId);
        var tracker = board.Trackers[index];
        var updated = ModePreset.SetTracker(rules.Room, board, index, tracker.Value + amount, rules,
            increase.Label ?? increase.Source switch
            {
                "status" => "威胁等级", "allyStatus" or "openingAlly" => "盟友", "mission" => "剧情调整",
                "adjust" => "手动修正", _ => null
            }, increase.Audience, increase.SourceAudience);
        var result = ModePreset.ThreatChange(board, tracker.Value, updated.Value, increase.Source == "status" ? "按威胁等级" : "");
        rules.Log("resource.increase", $"原定 {increase.Amount} 点威胁，{result}。", tracker.Owner,
            summary: tracker.Hidden ? null : BattleReport.Resource("威胁", tracker.Value, updated.Value));
        if (increase.After is { } after && rules.Story?.IsEnded != true)
        {
            var data = increase.AfterData;
            if (after == EffectExecution.ResourceContinuation && data is { } saved && !tracker.Hidden
                && updated.Value - tracker.Value != increase.Amount)
            {
                var state = saved.Deserialize<EffectContinuation>(Database.Json)!;
                state.UseActualThreat = true;
                state.Details.Add(result + "。");
                data = JsonSerializer.SerializeToElement(state, Database.Json);
            }
            rules.EnqueueContinuationNext(after, data);
        }
    }

    private static Increase? Read(RuleTrigger trigger) =>
        EffectRuntime.Field(trigger.Data, "increase") is { ValueKind: JsonValueKind.Object } data
            ? data.Deserialize<Increase>(Database.Json) : null;

    private static long Remaining(long amount, IEnumerable<EffectOutput> outputs) =>
        Math.Max(0, amount - outputs.Where(output => output.Type == Reduction)
            .Sum(output => (long)output.Arguments["amount"].GetInt32()));
}
