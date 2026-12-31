using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed record RerollWindow(string Seat, string AttackId, int[] Indices, string? Resume, bool WithinWindow,
    int[]? Replacements = null);

internal sealed partial class BoardActions
{
    private const string AfterRerollResponse = "dice.afterRerollResponse";

    private static bool OfferRerollResponse(RuleBatchContext context, RollView roll, string roller, int[] indices,
        string? resume = null, bool withinWindow = false, int[]? replacements = null)
    {
        if (context.Room.Mode != "skirmish" || indices.Length == 0
            || context.Board.Attack is { SuppressAbilities: true } attack && attack.Id == roll.Id
            || !StoryVisibility.CanSeeRoll(context.Board, roll, roller == "p1" ? "p2" : "p1"))
            return false;
        // 同一效果选齐后一次公开，不能从此前其他效果重掷的骰中选。
        var data = new RerollWindow(roller, roll.Id, indices, resume, withinWindow, replacements);
        return context.EnqueueResponseNext(RuleTiming.DiceReroll, $"{roll.Id}:{indices[0]}",
            JsonSerializer.SerializeToElement(data, Database.Json), resume is null ? null : AfterRerollResponse);
    }

    private static void ResumeAfterRerollResponse(RuleBatchContext context, RuleTrigger trigger)
    {
        var data = trigger.Data!.Value.Deserialize<RerollWindow>(Database.Json)!;
        if (context.Board.Attack?.Id != data.AttackId)
            return;
        var actions = ResumeAttack(context);
        if (data.Resume == RerollChoice)
            actions.OfferReroll(context);
        else
            actions.ContinueEffectReroll(context, data.Resume!, data.WithinWindow);
    }

    internal ChoiceOptionView[] RerolledResultOptions(RerollWindow data)
    {
        var roll = board.Rolls.Single(item => item.Id == data.AttackId);
        return data.Indices.Where(i => roll.Dice[i] is { Rerolled: true, ResultRemoved: false })
            .Select(i => Option(i, $"第 {i + 1} 颗，{DiceText([roll.Dice[i]], showResult: true)}") with { DieIndex = i }).ToArray();
    }

    internal ChoiceOptionView[] ReplacementDice(RerollWindow data, string figureId)
    {
        if (data.Replacements is null || board.Attack?.Id != data.AttackId || data.Seat != seat)
            return [];
        var roll = CurrentAttackRoll;
        return data.Replacements.Where(i => roll.Dice[i] is { Rerolled: true, ResultRemoved: false }
                && (roll.Dice[i].Pool == "attack"
                    ? !CurrentAttack.SuppressAttackerAbilities && CurrentAttack.AttackerId == figureId
                    : roll.TargetFigureId == figureId)
                && ReplacementFaces(i).Length > 0)
            .Select(i => Option(i, $"第 {i + 1} 颗，{DiceText([roll.Dice[i]], showResult: true)}") with { DieIndex = i }).ToArray();
    }

    internal ChoiceOptionView[] ReplacementFaces(int index)
    {
        var die = CurrentAttackRoll.Dice[index];
        var faces = Definition(die.DieId).Faces;
        // 不同面可能有完全相同的结果。只列出与当前结果不同的选项。
        return Enumerable.Range(0, faces.Length).Where(i => faces[i] != faces[die.Face])
            .DistinctBy(i => faces[i])
            .Select(i => Option(i, DiceText([die with { Face = i }], showResult: true)) with { DieId = die.DieId, Face = i }).ToArray();
    }

    internal void RemoveRerolledResult(RuleBatchContext context, string rollId, int index)
    {
        var position = board.Rolls.FindIndex(item => item.Id == rollId);
        var roll = board.Rolls[position];
        var dice = roll.Dice.ToArray();
        dice[index] = dice[index] with { ResultRemoved = true };
        var updated = roll with { Dice = dice };
        if (roll.Tally is not null)
            updated = WithTally(updated);
        if (board.Attack?.Id == rollId)
            UpdateAttackRoll(updated);
        else
            board.Rolls[position] = updated;
        context.Log("effect.removeRerolledResult", $"移除第 {index + 1} 颗重掷骰的结果", roll.TargetAudience);
    }
}
