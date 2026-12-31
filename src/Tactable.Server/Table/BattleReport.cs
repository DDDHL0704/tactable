using Tactable.Server.Content;

namespace Tactable.Server.Table;

internal static class BattleReport
{
    // 同批可多次触发同名能力。只认先前可见的同一次结果，滚出窗口后恢复尾句。
    internal static string? ForSeat(LogEntry entry, LogChange[]? changes, MovementView? movement,
        HashSet<(string?, int)> reported)
    {
        if (entry.Changes?.Length != changes?.Length || entry.Movement is not null && movement is null)
            return null;
        if (entry.ResultOrder is not { } order)
            return entry.Summary;
        var key = (entry.BatchId, order);
        if (entry.Summary == "")
            return reported.Contains(key) ? "" : null;
        if (entry.Summary is not null)
            reported.Add(key);
        return entry.Summary;
    }

    internal static bool Generic(string? text, string? name) => !string.IsNullOrEmpty(name)
        && (text == $"结算【{name}】效果" || text == $"结算【{name}】" || text == $"结算「{name}」");

    internal static string? Modifier(EffectDef effect, List<string> details) =>
        effect.Source.GroupAttachment != "attached" && details.Count > 0 && effect.Operations.Length == details.Count
        && effect.Operations.All(step => step.Type is "modifyRoll" or "pierce")
        && details.All(detail => detail.StartsWith("本次", StringComparison.Ordinal))
            ? details[0].TrimEnd('。') : null;

    // 使用结算前的棋子和实际增减量，负伤翻面会重置桌面上的伤害。
    internal static string? Figure(string name, FigureView figure, LogChange[]? changes, MovementView? movement,
        Func<string, string> conditionName)
    {
        if (movement is { Path.Length: > 1 })
            return Move(name, movement);
        if (changes is null)
            return null;
        var parts = new List<string>();
        var damage = figure.Damage;
        var strain = figure.Strain;
        foreach (var change in changes)
        {
            var amount = change.Amount.GetValueOrDefault();
            switch (change.Kind)
            {
                case "damage" or "heal":
                    var delta = change.Kind == "damage" ? amount : -amount;
                    parts.Add(Damage(damage, delta));
                    damage += delta;
                    break;
                case "strain":
                    parts.Add(Strain(strain, amount));
                    strain += amount;
                    break;
                case "condition.add" or "condition.remove" when change.ConditionId is { } id:
                    parts.Add((change.Kind == "condition.add" ? "获得" : "弃置") + conditionName(id));
                    break;
            }
        }
        return parts.Count > 0 ? name + string.Join("，", parts) : null;
    }

    private static string Damage(int start, int delta) =>
        (delta > 0 ? $"受{delta}伤害" : $"恢复{-delta}伤害") + $"，{start}→{start + delta}";

    private static string Strain(int start, int delta) => $"疲劳{start}→{start + delta}";

    private static string? Move(string name, MovementView move)
    {
        if (move.Path[^1] is not { X: int x, Y: int y })
            return null;
        if (move.Mode == "place")
            return $"{name}放到第{y + 1}行第{x + 1}列";
        if (move.Path[0] is not { X: int fromX, Y: int fromY })
            return null;
        var verb = move.Mode == "push" ? "被推到" : "移到";
        return $"{name}从第{fromY + 1}行第{fromX + 1}列{verb}第{y + 1}行第{x + 1}列";
    }

    internal static string Points(string name, int before, int points, bool stored) =>
        $"{name}{(stored ? "储存的" : "")}移动点{before}→{before + points}";

    internal static string Check(string name, string attribute, InteractionTestView test)
    {
        var basis = test.AutomaticSuccesses is { } count ? $"基础{count}" : $"掷出{test.Rolled}";
        var bonus = test.SuccessModifier.GetValueOrDefault();
        var modifier = bonus == 0 ? "" : $"，修正{bonus:+0;-0}";
        var penalty = test.Penalty == 0 ? "" : $"，扣{test.Penalty}";
        var outcome = test.Passed ? "成功" : test.Retained > 0 ? $"保留{test.Retained}点" : "失败";
        return $"{name}{attribute}检定，{basis}{modifier}{penalty}，累计{test.Total}/{test.Required}，{outcome}";
    }
}
