using System.Text.Json.Serialization;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

public sealed record AttackSteps(DieSource[] AttackSources, AttackBonus[] Modifiers,
    StepAccuracy Accuracy, StepSurge Surge, SpentSurge[] SurgesSpent, StepDamage Damage,
    StepReroll[] Rerolls, StepHealth? Target, StepOther[] Others, StepCondition[] Conditions)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetOutcome { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BlockDice { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetOutcomeAudience { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PreviewDie[]? RemovedAttackDice { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PreviewDie[]? RemovedDefenseDice { get; init; }

    internal AttackSteps For(string? seat) =>
        TargetOutcomeAudience is null && !Others.Any(o => o.Audience is not null) ? this : this with
        {
            TargetOutcome = StoryVisibility.Allows(TargetOutcomeAudience, seat) ? TargetOutcome : null,
            TargetOutcomeAudience = null,
            Others = [.. Others.Where(o => StoryVisibility.Allows(o.Audience, seat))
                .Select(o => o with { Audience = null })]
        };
}
public sealed record DieSource(int DieIndex, string Source);
public sealed record StepAccuracy(int Dice, int Modifiers, int Surge, int Total, int? Need);
public sealed record StepSurge(int Dice, int Modifiers, int Evaded, int Spent, int Left);
public sealed record SpentSurge(string Label, int Cost, int Damage, int Pierce, int Accuracy);
public sealed record StepDamage(int Dice, int Modifiers, int Surge, int Block, int Pierce, int Net);
public sealed record StepReroll(int DieIndex, string Seat, string Source, int FromFace, int ToFace);
public sealed record StepHealth(int Before, int After, int Max, bool Defeated);
public sealed record StepOther([property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FigureId,
    string Label, int Damage, string Reason)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Audience { get; init; }
}
public sealed record StepCondition(string FigureId, string ConditionId, string Change);

internal sealed partial class BoardActions
{
    // 同一攻击可跨多个窗口。把伤害和状态追加到对应骰卡，避免跨攻击串账。
    internal static void NoteAttackChange(BoardState board, string figureId, Func<AttackSteps, AttackSteps> change,
        string? attackId = null, bool secondaryOnly = false)
    {
        attackId ??= board.Attack?.Id;
        if (attackId is null || !StoryVisibility.CanSeeFigure(board, figureId, null))
            return;
        var index = board.Rolls.FindIndex(r => r.Id == attackId && (!secondaryOnly || r.TargetFigureId != figureId));
        if (index >= 0 && board.Rolls[index] is { Steps: { } steps } roll)
            board.Rolls[index] = roll with { Steps = change(steps) };
    }

    // 击败可能在反击后才确认，只回填引发这次击败的骰卡。
    internal static void NoteTargetOutcome(BoardState board, string? attackId, string outcome, string? audience)
    {
        if (attackId is null)
            return;
        var index = board.Rolls.FindIndex(r => r.Id == attackId);
        if (index >= 0 && board.Rolls[index] is { Steps: { } steps } roll)
            board.Rolls[index] = roll with
            {
                Steps = steps with { TargetOutcome = outcome, TargetOutcomeAudience = audience }
            };
    }

    private void NoteObjectDamage(AttackTarget target, TokenView? token, string label, int damage, string reason,
        string? audience, string? attackId)
    {
        if (damage <= 0 || attackId is null)
            return;
        var index = board.Rolls.FindIndex(r => r.Id == attackId && r.Target != target);
        if (index < 0 || board.Rolls[index] is not { Steps: { } steps } roll)
            return;

        // 受伤后标记可能翻面或离场。按受伤时的正面可见范围保存，重连时不再查当前桌面。
        if (token is not null && !TokenFaces.CanSee(room, board, token, null))
        {
            var faces = (TokenFaces.CanSee(room, board, token, "p1"), TokenFaces.CanSee(room, board, token, "p2"));
            audience = StoryVisibility.Intersect(audience, faces switch
            {
                (true, true) => "p2", // 双方可见，旁观者不可见
                (true, false) => StoryVisibility.Only("p1"),
                (false, true) => StoryVisibility.Only("p2"),
                _ => "none"
            });
        }
        var entry = new StepOther(null, label, damage, reason) { Audience = audience };
        board.Rolls[index] = roll with { Steps = steps with { Others = [.. steps.Others, entry] } };
    }

    private AttackBonus[] ResultSources(string attackerId, string? defenderId, AttackPosition position, int fixedBlock,
        bool includeOffenseAccuracy = false)
    {
        var result = new List<AttackBonus>();
        AddConditions(attackerId, ConditionRollRole.Attack);
        AddConditions(defenderId, ConditionRollRole.Defense);
        if (fixedBlock != 0)
            result.Add(new("block", fixedBlock, defenderId is null ? "目标防御" : "任务防御"));
        if (position.Borrowed is { Accuracy: not 0 } borrowed)
            result.Add(new("accuracy", borrowed.Accuracy, "借位攻击"));
        foreach (var stat in board.Effects.Stats.Where(s => s.FigureId == attackerId && s.Stat == "accuracy"))
            result.Add(new("accuracy", stat.Delta, stat.Origin?.AttackLabel(CurrentAttack) ?? stat.SourceLabel ?? "攻击效果"));
        return [.. result];

        void AddConditions(string? id, ConditionRollRole role)
        {
            if (board.Figures.Find(f => f.Id == id) is not { Defeated: false, IsWithdrawn: false } figure)
                return;
            foreach (var condition in figure.Conditions)
            {
                var definition = FigureConditionHooks.Definition(room.Package, condition, null);
                foreach (var m in definition.Modifiers.Where(m => m.Role == role))
                {
                    var accuracy = role == ConditionRollRole.Attack && !includeOffenseAccuracy
                        || m.Accuracy < 0 && AttackScenario?.Script?.IgnoreAccuracyPenalties == true ? 0 : m.Accuracy;
                    result.AddRange(Bonuses(new(Surge: m.Surge, Accuracy: accuracy, Evade: m.Evade),
                        FigureConditionHooks.ConditionName(room.Package, condition)));
                }
            }
        }
    }

    private void NoteReroll(int index, string roller, string source, int before, int after) =>
        board.Attack = CurrentAttack with
        {
            StepRerolls = [.. CurrentAttack.StepRerolls, new(index, roller, source, before, after)]
        };

    private AttackBonus[] Changes(RollModifiers before, RollModifiers after, string source) =>
        Bonuses(new(after.Damage - before.Damage, after.Surge - before.Surge, after.Accuracy - before.Accuracy,
            after.Block - before.Block, after.Evade - before.Evade, EffectivePierce(after) - EffectivePierce(before),
            after.Dodge - before.Dodge), source);

    // 待选沿用当前骰面。正式结算后以规则算出的命中、抵消和伤害为准。
    private AttackSteps DescribeAttack(RollView roll, AttackResolution? resolution = null, SpentSurge[]? purchases = null)
    {
        var prior = roll.Steps;
        // 同一窗口的伤害、状态可能在本地的掷骰快照之后发生。
        if (prior is not null && CurrentAttackRoll.Steps is { } latest)
            prior = prior with
            {
                Others = latest.Others, Conditions = latest.Conditions,
                TargetOutcome = latest.TargetOutcome, TargetOutcomeAudience = latest.TargetOutcomeAudience
            };
        var spent = purchases ?? prior?.SurgesSpent ?? [];
        var m = roll.Modifiers;
        // 追加攻击给的初始修正先于目标选择，等目标确定后再写来源。旧存档已写好的来源保持原样。
        var mods = CurrentAttack.StepModifiers
            .Select(b => b.Source is null ? b with { Source = CurrentAttack.ExtraLabel ?? "追加攻击" } : b)
            .Concat(CurrentAttack.ResultSources).ToArray();
        var totals = Bonuses(new(m.Damage, m.Surge, m.Accuracy, m.Block, m.Evade, EffectivePierce(m), m.Dodge));
        var remaining = totals.Concat(mods.Select(b => b with { Amount = -b.Amount }))
            .GroupBy(b => b.Field).Select(g => new AttackBonus(g.Key, g.Sum(b => b.Amount),
                g.Key == "block" ? "目标防御" : "状态修正")).Where(b => b.Amount != 0);
        var attack = roll.Dice.Where(d => d.Pool == "attack").Select(Face).ToArray();
        var defense = roll.Dice.Where(d => d.Pool == "defense").Select(Face).ToArray();
        var accuracy = attack.Sum(f => f.Accuracy);
        var extra = spent.Sum(s => s.Accuracy);
        var need = resolution?.Outcome?.RequiredAccuracy ?? roll.RequiredAccuracy
            ?? (roll.Measure is { Ranged: true } measure ? (int?)measure.Distance : null);
        if (CurrentAttack.MinimumAccuracy > 0)
            need = Math.Max(need ?? 0, CurrentAttack.MinimumAccuracy);
        var surge = attack.Sum(f => f.Surge);
        var evaded = Math.Min(Math.Max(0, surge + m.Surge), Math.Max(0, defense.Sum(f => f.Evade) + m.Evade));
        var tally = resolution?.Surges ?? new SurgeTally(Math.Max(0, surge + m.Surge), evaded, spent.Sum(s => s.Cost));
        var target = prior?.Target;
        var health = HealthOf(roll.Target!);
        if (prior is null && health is not null)
            target = new(health.Left, health.Left, health.Max, false);
        if (target is not null)
        {
            var defeated = roll.Target!.Kind == "figure"
                ? board.Figures.Find(f => f.Id == roll.Target.Id)?.Defeated != false
                : health is null || health.Left == 0;
            target = target with { After = defeated ? 0 : health?.Left ?? 0, Defeated = defeated };
        }
        var budget = CurrentAttack.ClosedSurges is not null && prior is not null
            ? prior.Surge with { Spent = tally.Spent, Left = prior.Surge.Left + prior.Surge.Spent - tally.Spent }
            : new StepSurge(surge, m.Surge, tally.Evaded, tally.Spent, tally.Remaining);
        return new(CurrentAttack.DieSources, [.. mods, .. remaining],
            new(accuracy, m.Accuracy, extra, resolution?.Outcome?.Accuracy ?? roll.Tally?.Accuracy ?? accuracy + m.Accuracy + extra, need),
            budget,
            spent, new(attack.Sum(f => f.Damage), m.Damage, spent.Sum(s => s.Damage),
                defense.Sum(f => f.Block) + m.Block, EffectivePierce(m) + spent.Sum(s => s.Pierce),
                resolution?.Outcome?.Damage ?? roll.Tally?.NetDamage ?? 0),
            CurrentAttack.StepRerolls, target, prior?.Others ?? [], prior?.Conditions ?? [])
        {
            TargetOutcome = prior?.TargetOutcome,
            TargetOutcomeAudience = prior?.TargetOutcomeAudience,
            RemovedAttackDice = prior?.RemovedAttackDice,
            RemovedDefenseDice = prior?.RemovedDefenseDice
        };
    }
}
