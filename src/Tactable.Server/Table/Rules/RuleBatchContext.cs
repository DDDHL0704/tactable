using System.Text.Json;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal sealed class RuleBatchContext(
    RoomState room, BoardState board, string seat, StoryEngine? story, RuleHooks hooks, RuleBatch batch)
{
    internal const int MaxPerEffectAndTiming = 16;
    private const int MaxHooksPerBatch = 256;
    private readonly List<StoryLog> logs = [];

    public RoomState Room => room;
    public BoardState Board => board;
    public string Seat => seat;
    public StoryEngine? Story => story;
    public IReadOnlyList<StoryLog> Logs => logs;

    public void Enqueue(string timing, string triggerKey, JsonElement? data = null)
    {
        foreach (var effectId in hooks.Effects(timing))
        {
            if (batch.Scheduled.Any(item => item.EffectId == effectId && item.TriggerKey == triggerKey))
                continue;
            if (batch.Scheduled.Count >= MaxHooksPerBatch ||
                batch.Scheduled.Count(item => item.EffectId == effectId && item.Timing == timing) >= MaxPerEffectAndTiming)
                throw new OperationError("规则效果触发次数超过上限");

            batch.Scheduled.Add(new(timing, effectId, triggerKey));
            batch.Queue.Add(new(effectId, new(timing, triggerKey, data?.Clone())));
        }
    }

    public void Ask(string seat, string kind, string prompt, ChoiceOptionView[] options,
        string handlerId, JsonElement? data = null)
    {
        if (batch.Choice is not null)
            throw new OperationError("当前批次已有待选");
        if (seat is not ("p1" or "p2") || options.Length == 0 ||
            options.Select(option => option.Id).Distinct(StringComparer.Ordinal).Count() != options.Length)
            throw new OperationError("规则待选的座位或选项无效");
        hooks.ChoiceHandler(handlerId);
        batch.Choice = new(RoomState.NewId(), seat, kind, prompt, [.. options], handlerId, data?.Clone());
    }

    public void Log(string type, string text, string? audience = null) => logs.Add(new(type, text, audience));

    public void Resolve(string optionId)
    {
        var choice = batch.Choice!;
        batch.Choice = null;
        hooks.ChoiceHandler(choice.HandlerId)(this, optionId, choice.Data);
    }

    public void Drain()
    {
        while (batch.Choice is null && batch.Queue.Count > 0)
        {
            var hook = batch.Queue[0];
            batch.Queue.RemoveAt(0);
            hooks.Run(this, hook);
        }
    }
}
