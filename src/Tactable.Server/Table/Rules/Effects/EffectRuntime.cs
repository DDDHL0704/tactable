using System.Text.Json;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

// 窗口数据随队列和待选存档。对象引用使用桌面的实例 ID。
internal sealed record EffectWindow(
    string? Seat = null, string? FigureId = null, string? CardId = null,
    string? AttackId = null, string? EffectId = null,
    Dictionary<string, JsonElement>? Values = null);

internal sealed record EffectRoute(string StorybookId, string? Next, string[]? Forced);

internal static partial class EffectRuntime
{
    // 调用方使用同一批次内稳定的事件编号，交给正常的规则队列续跑。
    public static void Enqueue(RuleBatchContext rules, string timing, string triggerKey, EffectWindow? window = null) =>
        rules.Enqueue(timing, triggerKey, window is null ? null : JsonSerializer.SerializeToElement(window, Database.Json));
}
