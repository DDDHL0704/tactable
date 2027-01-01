using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal static class BattleReport
{
    // 只整理本次写入战报的副本。触发顺序、操作流水和演出的 Order 都不动。
    internal static void Summarize(List<LogEntry> log, string? operation, StoryLog[] details)
    {
        var head = log[^1];
        if (operation == "effect.activate" && details.Any(line =>
            line.Type is "effect.execute" or "effect.result" && (line.Audience is null || line.Audience == head.Audience)))
            log[^1] = head with { Summary = "" };

        for (var i = 0; i < details.Length; i++)
        {
            var line = details[i];
            // 不能因为一席看到私有结果就把两席的提示都藏起来。
            if (line.Audience is not null || head.Audience is not null)
                continue;
            if (operation == "activation.end" && line.Type == "activation.figure.end")
            {
                log[^1] = head with { Summary = line.Summary };
                details[i] = line with { Summary = "" };
                break;
            }
            if (operation == "activation.end" && line.Type == "activation.end"
                || operation == "activation.figure" && line.Type == "activation.figure")
            {
                details[i] = line with { Summary = "" };
                break;
            }
            if (operation is "status.deploy" or "status.reinforce" && line.Type == operation
                && line.Summary is { Length: > 0 } && head.Summary is null)
                log[^1] = head with { Summary = "" };

            // 移动、换轮或互动有时要答完待选才写结果。只回看同批，不动旧快照。
            ReportPrompt? prompt = line switch
            {
                { Type: "figure.move", NamedMoverId: { } id } => new("figure.move", id),
                { Kind: "round.start" } => new("round.statusDone"),
                { Type: "interact" or "token.pickup" or "token.claimSupply" } => new("interact"),
                _ => null
            };
            if (prompt is not null)
                for (var j = log.Count - 1; j >= 0 && log[j].BatchId == head.BatchId; j--)
                    if (log[j] is { Audience: null, Undone: false } previous
                        && previous.Prompt == prompt)
                    {
                        log[j] = previous with { Summary = "" };
                        break;
                    }
        }
    }

    // 击败后可能先要选落点，答完才有攻击结论。只在同一批、同一受众的主目标行后插入。
    internal static void OrderAttacks(List<LogEntry> log, int added)
    {
        for (var i = log.Count - added; i < log.Count; i++)
        {
            if (log[i] is not { Kind: "attack.result", RollId: { } id } result)
                continue;
            for (var j = i - 1; j >= 0 && log[j].BatchId == result.BatchId; j--)
            {
                var line = log[j];
                if (line.Kind != "attack.primary" || line.RollId != id || line.Audience != result.Audience)
                    continue;
                if (j + 1 != i)
                {
                    log.RemoveAt(i);
                    log.Insert(j + 1, result);
                }
                break;
            }
        }
    }

    internal static string Cards(string seat, int count, bool draw, bool command, bool top) =>
        seat + (draw ? "抽了" : top ? "从牌堆顶弃了" : "弃了") + $"{count}张" + (command ? "指令牌" : "牌");

    internal static string Readiness(string card, bool exhausted, bool task = false) =>
        (task ? "耗尽" : exhausted ? "横置" : "重置") + card;

    internal static string Agenda(string name, bool shuffle) =>
        shuffle ? $"将议程「{name}」洗回牌堆" : $"弃置议程「{name}」";

    private static string? Duration(string scope) => scope switch
    {
        "activation" => "本次激活", "round" => "本轮", "attack" => "本次攻击",
        "task" => "本次任务", "attachment" => "附属期间", _ => null
    };

    internal static string? Stat(string name, string stat, int? before, int? after, string scope)
    {
        if (Duration(scope) is not { } duration)
            return null;
        if (stat == "mobile")
            return $"{name}{duration}获得机动";
        var label = stat switch
        {
            "speed" => "速度", "health" => "生命上限", "strain" => "耐力",
            "accuracy" => "距离修正", "powerLimit" => "强化标记上限", _ => null
        };
        return label is null || before is null || after is null || before == after
            ? null : $"{name}{duration}{label}{before}→{after}";
    }

    internal static string? Attack(RollView roll, AttackOutcome outcome, bool inserted, string? replacement,
        int suffered, int? life)
    {
        if (roll.Tally is not { } tally)
            return null;
        var label = (inserted ? "追加攻击，" : "") + roll.Label;
        var spent = roll.Modifiers.SurgeSpent;
        var power = spent == 0 ? "" : $"，电{tally.NetSurge + spent}→{tally.NetSurge}";
        if (!outcome.Hit)
            return $"{label}，{Miss(outcome)}{power}";

        // 结算量已经扣过穿透和格挡。伤害替代、剩余生命封顶发生在这之后。
        var raw = Math.Max(0, tally.Damage);
        var blocked = raw - outcome.Damage;
        var result = replacement == "strain" ? $"转为疲劳，实际受{suffered}伤害" : $"实受{suffered}" + Life(life, suffered);
        return $"{label}，命中，伤害{raw}，挡掉{blocked}，{result}{power}";
    }

    internal static string Miss(AttackOutcome outcome) =>
        outcome.MissReason == AttackMissReason.InsufficientAccuracy && outcome.RequiredAccuracy is int need
            ? $"未命中，距离差{(long)need - outcome.Accuracy}" : "未命中";

    internal static string Die(string action, int index, string from, string to) =>
        $"{action}第{index + 1}颗骰，{from}→{to}";

    internal static string Pool(bool attack, int before, int after, string? replacement) =>
        (attack ? "攻击骰" : "防御骰") + (replacement ?? $"{before}→{after}");

    internal static string Conversion(AttackBonus[] changes) =>
        string.Join("，", changes.Select(change => Icon(change.Field) + change.Amount.ToString("+0;-0;0")));

    private static string Icon(string field) => field switch
    {
        "damage" => "伤害", "accuracy" => "距离", "pierce" => "穿透", "block" => "格挡",
        "evade" => "抗电", "surge" => "电", "dodge" => "大防御", _ => "掷骰结果"
    };

    internal static string? Action(string name, int before, string? restriction)
    {
        var kind = restriction switch
        {
            null => "行动", "move" => "移动行动", "attack" => "攻击行动",
            "interact" => "互动行动", "rest" => "休息行动", _ => null
        };
        return kind is null ? null : $"{name}增加1次{kind}，剩余行动{before}→{before + 1}";
    }

    internal static string Resource(string label, int before, int after) =>
        before == after ? $"{label}保持{after}" : $"{label}{before}→{after}";

    internal static string Deployment(string label, bool reinforce, int count, long basis, long paid,
        int? before, int after)
    {
        var price = before is null ? $"花{paid}电，剩余{after}电" : $"威胁{before}→{after}";
        var adjustment = paid == basis ? "" : $"，费用{basis}→{paid}";
        return $"{(reinforce ? "增援" : "部署")}{label}×{count}{adjustment}，{price}";
    }

    internal static string? Discount(string cost, int delta, string duration)
    {
        var until = Duration(duration);
        var kind = cost switch { "deploy" => "部署", "reinforce" => "增援", _ => null };
        return until is null || kind is null ? null : $"{until}{kind}费用{delta:+0;-0;0}";
    }

    internal static string Marker(string holder, string label, int before, int after) =>
        $"{holder}的{Resource(label, before, after)}";

    internal static string Power(string holder, InstanceMarkerView[]? before, InstanceMarkerView[] after)
    {
        var changes = InstanceMarkers.Power.Select(marker => (marker.Label,
            Old: InstanceMarkers.Count(before, marker.Id), New: InstanceMarkers.Count(after, marker.Id)))
            .Where(item => item.Old != item.New)
            .Select(item => Resource(item.Label, item.Old, item.New)).ToArray();
        return holder + (changes.Length == 0 ? "保留原强化标记" : "的" + string.Join("，", changes));
    }

    internal static string SpendPower(string holder, string label, int before, string result) =>
        $"{Marker(holder, label, before, before - 1)}，本次攻击{result}+1";

    internal static string Token(string label, int count, bool moved, string location) =>
        $"{(moved ? "移动" : "放置")}{count}枚{label}{location}";

    // 同批可多次触发同名能力。只认先前可见的同一次结果，滚出窗口后恢复尾句。
    internal static string? ForSeat(LogEntry entry, LogChange[]? changes, MovementView? movement,
        HashSet<(string?, int)> reported)
    {
        if (entry.Summary == "" && entry.ResultOrder is null)
            return "";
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

    internal static string Modifier(string? previous, string scope, string field, int delta) =>
        (previous is null ? $"本次{scope}" : previous + "，") + field + delta.ToString("+0;-0;+0");

    // 使用结算前的棋子和实际增减量，负伤翻面会重置桌面上的伤害。
    internal static string? Figure(string name, FigureView figure, UnitDef unit, LogChange[]? changes, MovementView? movement,
        Func<string, string> conditionName)
    {
        if (movement is { Path.Length: > 1 })
            return Move(name, movement);
        if (changes is null)
            return null;
        var parts = new List<string>();
        var life = Remaining(figure, unit);
        var strain = figure.Strain;
        foreach (var change in changes)
        {
            var amount = change.Amount.GetValueOrDefault();
            switch (change.Kind)
            {
                case "damage" or "heal":
                    var delta = change.Kind == "damage" ? amount : -amount;
                    parts.Add(Damage(life, delta));
                    life = Math.Max(0, life - delta);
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

    internal static int Remaining(FigureView figure, UnitDef unit) =>
        Math.Max(0, FigureRules.CurrentHealth(figure, unit) - figure.Damage);

    private static string Life(int? start, int delta) =>
        start is int before ? $"，生命{before}→{Math.Max(0, before - delta)}" : "";

    internal static string Damage(int start, int delta, string? cause = null) =>
        (delta > 0 ? $"受{delta}{cause}伤害" : $"恢复{-delta}伤害") + Life(start, delta);

    private static string Strain(int start, int delta) => $"疲劳{start}→{start + delta}";

    internal static string? Walk(string name, MovementView move) =>
        Move(name, move) is { } route ? $"{route}，花{move.Cost}移动点{move.ExtraText()}" : null;

    internal static string? Move(string name, MovementView move)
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

    internal static string BuyPoints(string name, int count, int total) =>
        $"{name}支付{count}疲劳，移动点{total - count}→{total}";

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
