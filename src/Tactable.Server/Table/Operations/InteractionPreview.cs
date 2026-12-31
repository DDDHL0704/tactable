using System.Text.Json;
using System.Text.Json.Serialization;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record InteractionPreview(long ViewOrder, bool CanSubmit, string? Reason,
    InteractionOptionPreview[] Options, string[] Notes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Undecided = null);
internal sealed record InteractionOptionPreview(string Label, string? Result,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CheckPreview? Check,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OptionId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActionLabel = null);
internal sealed record CheckPreview(string Attribute, PreviewDie[] Dice, int? AutomaticSuccesses, int Required,
    int PriorRetained, CheckModifier[] Modifiers, bool Keeps, CheckOdds? Odds);
internal sealed record CheckModifier(int Amount, string? Source);
internal sealed record CheckProbability(int Value, double P);
internal sealed record CheckOdds(double Pass, double SuccessMean, CheckProbability[] Successes)
{
    internal static CheckOdds Calculate(IEnumerable<DieFace[]> dice, InteractionTestView test)
    {
        // 先合并相同的骰面成功数，所有骰子合并后才扣难度和加入保留值。
        Dictionary<int, double> counts = new() { [0] = 1 };
        foreach (var faces in dice)
        {
            Dictionary<int, double> next = [];
            foreach (var (rolled, probability) in counts)
                foreach (var face in faces)
                {
                    var value = rolled + face.Surge;
                    next[value] = next.GetValueOrDefault(value) + probability / faces.Length;
                }
            counts = next;
        }
        var totals = counts.GroupBy(pair => InteractionEngine.TotalSuccesses(pair.Key, test.AutomaticSuccesses ?? 0,
                test.Penalty, test.PriorRetained ?? 0, test.SuccessModifier ?? 0))
            .OrderBy(group => group.Key).Select(group => new CheckProbability(group.Key, group.Sum(pair => pair.Value))).ToArray();
        return new(totals.Where(item => item.Value >= test.Required).Sum(item => item.P),
            totals.Sum(item => item.Value * item.P), totals);
    }
}

internal sealed class CheckPreviewRun(string seat)
{
    internal string Seat => seat;
    internal bool Finished { get; set; }
    internal List<string?> Sources { get; } = [];
    internal List<CheckModifier> Modifiers { get; } = [];
}

internal sealed partial class RoomService
{
    public async Task<InteractionPreview> QueryInteractionPreview(string connectionId, JsonElement request)
    {
        var (room, seat, order) = await Locked(() =>
        {
            if (!TryGetClient(connectionId, out var current, out var client))
                throw Error("请先加入房间");
            return (current, current.SeatOf(client.PlayerId) ?? throw Error("请先入座"), client.Push.ViewOrder);
        });
        try
        {
            if (room.PendingBatch is not null || room.Board.SkirmishResult is not null
                || room.Board.Story?.ResultId is not null || room.CampaignTaskStatus == RoomState.SettledTask)
                throw new OperationError("当前不能进行互动");
            RuleBatchContext Copy(RuleBatch batch) =>
                CreateRules(room, CopyBoard(room.Board), seat, room.Seq + 1, batch, preview: true);
            var input = new OperationInput(request);
            var context = Copy(new("interaction-options"));
            return new BoardActions(room, context.Board, seat, input, context).PreviewInteraction(order, Copy);
        }
        catch (OperationError error)
        {
            return new(order, false, error.Message, [], []);
        }
    }
}

internal sealed partial class BoardActions
{
    internal InteractionPreview PreviewInteraction(long order, Func<RuleBatch, RuleBatchContext> copy)
    {
        var figure = RequireInteractingFigure(input.Text("figureId"));
        var target = AttackTarget.Read(input);
        if (!InteractionTargets().Contains(target))
            throw new OperationError("找不到互动目标");
        const string operation = "interact";
        SkirmishOpening.RequireRosterAction(board, seat, operation, input);
        var pay = PaysInteractionOnSelection(operation);
        ActionEngine.BeginAction(InteractionBatch, operation, input, pay);
        var options = SelectableInteractions(figure, InteractionOptions(figure, [target], strict: true).ToArray(), 1, pay);
        // 先用提交时的候选生成编号。暗面的可能检定展开后不再对应真实选项。
        var choices = options.Select(InteractionOptionView).ToArray();
        var hidden = target.Kind == "token" && !SeesFace(target.Id);
        bool? undecided = null;
        if (hidden)
        {
            // 同一处混有未公开的操作时，连有几项都不能透露。
            if (options.Any(o => MissionInteractions.PublicInteraction(room, board, o.Rule.MissionInteractionId) is null))
                return new(order, true, null, [new("互动", null, null)], []);
            var expanded = options.SelectMany(PublicChecks).ToArray();
            if (expanded.Length > options.Length) undecided = true;
            options = expanded;
        }
        HashSet<string> notes = [];
        List<InteractionOptionPreview> previews = [];
        foreach (var candidate in options)
        {
            CheckPreview? check = null;
            if (candidate.Rule.Check is { } definition)
            {
                // 每项独立走检定窗口，不能让上一项消耗的状态影响下一项。
                var batch = new RuleBatch("interaction-preview");
                var context = copy(batch);
                var actions = new BoardActions(room, context.Board, seat, input, context);
                check = actions.PreviewCheck(context, batch, figure.Id, candidate, definition, notes);
            }
            var result = hidden ? null : candidate.Rule.ResultActionId switch
            {
                OpenDoor => "打开门",
                ClaimSupply => "领取物资箱",
                PickUp => "拾取标记",
                _ => null
            };
            var optionId = undecided is null && choices.Length > 1 ? choices[previews.Count].Id : null;
            var actionLabel = check is not null && candidate.Rule.ActionLabel is { } name
                ? InteractionChoiceLabel(candidate with { Label = name }) : null;
            previews.Add(new(InteractionChoiceLabel(candidate), result, check, optionId, actionLabel));
        }
        return new(order, true, null, previews.ToArray(), notes.ToArray(), undecided);
    }

    private IEnumerable<InteractionCandidate> PublicChecks(InteractionCandidate candidate)
    {
        var rule = MissionInteractions.PublicInteraction(room, board, candidate.Rule.MissionInteractionId)!;
        if (rule.Check?.ByTokenDef is not { } cases)
        {
            yield return candidate;
            yield break;
        }

        // 检定由正面决定。只按公开属性和难度排序，不标出实际分支。
        foreach (var test in cases.Values.Distinct().OrderBy(t => t.Attribute, StringComparer.Ordinal)
                     .ThenBy(t => t.RequiredSuccesses))
        {
            var check = candidate.Rule.Check! with { Attribute = test.Attribute, RequiredSuccesses = test.RequiredSuccesses };
            yield return candidate with
            {
                Rule = candidate.Rule with { Check = check },
                Label = $"{candidate.Label}（可能检定：{AttributeNames.Display(test.Attribute)}）"
            };
        }
    }

    private CheckPreview PreviewCheck(RuleBatchContext context, RuleBatch batch, string figureId,
        InteractionCandidate candidate, AttributeCheck check, HashSet<string> notes)
    {
        var figure = RequireInteractingFigure(figureId);
        var run = context.PreviewCheck = new(seat);
        if (check.ThreatResponse is { } response && board.Trackers.Any(t => t.Id == ModePreset.Threat && t.Value >= response.Cost))
            notes.Add($"指挥官方可花费 {response.Cost} 威胁减少 {response.Penalty} 个成功，概率未计入。");
        if (check.StrainBonus is { } bonus && FigureDamage.Endurance(room, board, figure) is { } endurance
            && bonus.Cost <= endurance - figure.Strain)
            notes.Add($"可承受 {bonus.Cost} 点疲劳增加 {bonus.Successes} 个成功，概率未计入。");
        if (check.Penalty != 0)
            run.Modifiers.Add(new(-check.Penalty, "检定难度"));
        if (check.AdjacentBonus != 0)
            run.Modifiers.Add(new(check.AdjacentBonus, "相邻加成"));

        const string id = "interaction-preview";
        RollInteractionCheck(context, figure, new(figure.Id, candidate.Target, candidate.Rule.Id, RollId: id),
            candidate with { PaidSuccesses = check.AdjacentBonus }, check, null);
        for (var step = 0; !run.Finished && step < 64 && batch.Choice is { } choice; step++)
        {
            if (choice.Kind == CheckStrainRerollChoice)
                notes.Add($"可承受 {check.StrainReroll} 点疲劳重掷，概率未计入。");
            var option = choice.Kind == "effect.order" ? choice.Options[0].Id
                : choice.Options.FirstOrDefault(o => o.Id is Pass or EffectRuntime.Skip or "skip")?.Id;
            if (option is null)
                break;
            context.Resolve(option);
            context.Drain();
        }
        var roll = board.Rolls.Single(item => item.Id == id);
        var test = roll.Test!;
        var dice = roll.Dice.Select((die, i) => new PreviewDie(die.DieId, run.Sources.ElementAtOrDefault(i))).ToArray();
        var odds = run.Finished && !roll.Dice.Any(die => die.Rerolled || die.ResultRemoved)
            ? CheckOdds.Calculate(roll.Dice.Select(die => Definition(die.DieId).Faces), test) : null;
        return new(roll.Label!, dice, test.AutomaticSuccesses, test.Required, test.PriorRetained ?? 0,
            run.Modifiers.ToArray(), check.RetainSuccesses, odds);
    }
}
