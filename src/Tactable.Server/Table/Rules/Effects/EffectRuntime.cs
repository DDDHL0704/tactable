using System.Text.Json;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

// 窗口数据随队列和待选存档。对象引用使用桌面的实例 ID。
internal sealed record EffectWindow(
    string? Seat = null, string? FigureId = null, string? CardId = null,
    string? AttackId = null, string? EffectId = null,
    Dictionary<string, JsonElement>? Values = null, string? DrawEvent = null, string? PurchasedEffectId = null);

internal sealed record EffectRoute(string StorybookId, string? Next, string[]? Forced);

internal static partial class EffectRuntime
{
    public static EffectOutput[] TakeOutputs(RuleBatchContext rules, string triggerKey)
    {
        var outputs = rules.EffectOutputs;
        var matching = outputs.Where(item => item.TriggerKey == triggerKey).ToArray();
        outputs.RemoveAll(item => item.TriggerKey == triggerKey);
        return matching;
    }

    public static EffectRoute? Route(BoardState board) => board.Effects.Route;

    // 调用方使用同一批次内稳定的事件编号，交给正常的规则队列续跑。
    public static void Enqueue(RuleBatchContext rules, string timing, string triggerKey, EffectWindow? window = null) =>
        rules.Enqueue(timing, triggerKey, window is null ? null : JsonSerializer.SerializeToElement(window, Database.Json));
}

internal sealed record FigureActivationLimits(int Actions = 2, string[]? AllowedKinds = null,
    Dictionary<string, int>? Limits = null);

internal sealed record EffectNotice(string Seat, string Id, string Text);

internal sealed record EffectUse(string EffectId, int Round, string? Activation);
internal sealed record EffectMark(string EffectId, string Key, string Scope, string Period);
internal sealed record EffectStat(string FigureId, string Stat, int Delta, string Scope, string Period);
internal sealed record TimedEffectCondition(string FigureId, string InstanceId, string Scope, string Period);
internal sealed record EffectChoiceMemory(string EffectId, string Seat, string Key, string Value,
    string Timing, int Round, string? ActivationId, string? AttackId);
internal sealed record EffectOutput(string TriggerKey, string Type, Dictionary<string, JsonElement> Arguments,
    string? AttackId = null, string? Seat = null);

internal sealed record EffectRoomState
{
    public List<EffectNotice> Notices { get; init; } = [];
    public List<EffectUse> Uses { get; init; } = [];
    public List<EffectMark> Marks { get; init; } = [];
    public List<EffectChoiceMemory> Choices { get; init; } = [];
    public Dictionary<string, FigureActivationLimits> ActivationLimits { get; init; } = [];
    public List<EffectStat> Stats { get; init; } = [];
    public List<TimedEffectCondition> TimedConditions { get; init; } = [];
    public Dictionary<string, CardOrigin> CardOrigins { get; init; } = [];
    public EffectRoute? Route { get; set; }
}

internal sealed record CardOrigin(string ZoneId, int Index, string? SecretOwner);
