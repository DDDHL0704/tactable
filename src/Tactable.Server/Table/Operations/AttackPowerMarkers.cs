using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private const string AttackPowerChoice = "attack.powerMarker";

    private sealed record PowerMarkerPayment(string OptionId, string SourceId, string MarkerId, string ResultId);
    private sealed record PowerMarkerChoiceData(bool Defending, PowerMarkerPayment[] Payments);

    private FigureView? PowerMarkerParticipant(bool defending)
    {
        var position = CurrentAttack.Position!;
        if (defending && (position.Target.Kind != "figure" || position.Target.Id == CurrentAttack.AttackerId))
            return null;
        var id = defending ? position.Target.Id : CurrentAttack.AttackerId;
        return board.Figures.Find(figure => figure.Id == id && IsAttackFigure(figure));
    }

    private void OfferAttackPowerMarker(RuleBatchContext rules, bool defending)
    {
        if (PowerMarkerParticipant(defending) is not { } figure)
        {
            ContinueAfterPowerMarker(rules, defending);
            return;
        }

        var window = PowerMarkerWindow(figure, defending);
        if (!rules.Enqueue(RuleTiming.AttackBeforePowerMarker, PowerMarkerKey(defending),
            JsonSerializer.SerializeToElement(window, Database.Json), OfferPowerMarkerContinuation))
            ShowAttackPowerMarker(rules, window, defending);
    }

    private void ShowAttackPowerMarker(RuleBatchContext rules, RuleTrigger trigger)
    {
        var window = EffectRuntime.ReadWindow(rules, trigger);
        ShowAttackPowerMarker(rules, window, IsDefending(window));
    }

    private void ShowAttackPowerMarker(RuleBatchContext rules, EffectWindow window, bool defending)
    {
        if (FinishIfParticipantLeft(rules, OfferPowerMarkerContinuation, window))
            return;

        var figure = PowerMarkerParticipant(defending)!;
        var donors = TakeAttackOutputs(rules, "allowPowerMarker")
            .SelectMany(output => output.Arguments["figures"].EnumerateArray().SelectMany(figureId =>
                output.Arguments["markerIds"].EnumerateArray().Select(markerId =>
                    (FigureId: figureId.GetString(), MarkerId: markerId.GetString()))))
            .ToLookup(donor => donor.FigureId, donor => donor.MarkerId);
        var conversions = TakeAttackOutputs(rules, "convertPowerMarker")
            .Select(output => (MarkerId: EffectRuntime.Text(output.Arguments["markerId"]),
                ResultId: output.Arguments["as"].GetString()!)).ToArray();

        var options = new List<ChoiceOptionView>();
        var payments = new List<PowerMarkerPayment>();
        foreach (var source in board.Figures)
        {
            var own = source.Id == figure.Id;
            if (!own && (!CanLendPowerMarker(source, figure) || !donors.Contains(source.Id)))
                continue;

            foreach (var marker in InstanceMarkers.Power)
            {
                if (InstanceMarkers.Count(source.Markers, marker.Id) == 0
                    || !own && !donors[source.Id].Contains(marker.Id))
                    continue;

                var results = conversions.Where(conversion => conversion.MarkerId is null || conversion.MarkerId == marker.Id)
                    .Select(conversion => conversion.ResultId).Prepend(marker.Id).Distinct();
                foreach (var resultId in results)
                {
                    var result = InstanceMarkers.Power.Single(item => item.Id == resultId);
                    var optionId = own && resultId == marker.Id ? marker.Id : $"payment:{payments.Count}";
                    var label = own ? $"花{marker.Label}" : $"花掉{GroupDisplay.InSentence(room, board, source, defending ? figure.Owner : seat)}的{marker.Label}";
                    payments.Add(new(optionId, source.Id, marker.Id, resultId));
                    options.Add(new(optionId, $"{label}，+1【{result.ResultLabel}】"));
                }
            }
        }

        if (options.Count == 0)
        {
            ContinueAfterPowerMarker(rules, defending);
            return;
        }
        var role = defending ? "防守" : "攻击";
        options.Add(new(Pass, "跳过"));
        rules.Ask(defending ? figure.Owner : seat, AttackPowerChoice, $"{GroupDisplay.InSentence(room, board, figure, defending ? figure.Owner : seat)}正在{role}，要不要花1枚强化标记？",
            options.ToArray(), AttackPowerChoice, JsonSerializer.SerializeToElement(
                new PowerMarkerChoiceData(defending, payments.ToArray()), Database.Json), figureId: figure.Id);
    }

    private bool CanLendPowerMarker(FigureView source, FigureView participant) =>
        (participant.Id != CurrentAttack.AttackerId || !ControlsHostileAttacker(participant))
        && source.Owner == participant.Owner && CanBeAttacked(source);

    private void ResolveAttackPowerMarker(RuleBatchContext rules, string option, JsonElement data)
    {
        // 旧存档只记录了防守方标记，选项本身就是棋子自己的标记 ID。
        var choice = data.ValueKind == JsonValueKind.Object ? data.Deserialize<PowerMarkerChoiceData>(Database.Json) : null;
        var defending = choice?.Defending ?? data.GetBoolean();
        if (option != Pass)
        {
            var figure = PowerMarkerParticipant(defending) ?? throw new OperationError("棋子已离场");
            var payment = choice is null ? new PowerMarkerPayment(option, figure.Id, option, option)
                : choice.Payments.Single(item => item.OptionId == option);
            if (board.Figures.Find(item => item.Id == payment.SourceId) is not { } source
                || source.Id != figure.Id && !CanLendPowerMarker(source, figure))
                throw new OperationError("不能从这枚棋子花费强化标记");

            var marker = InstanceMarkers.Power.Single(item => item.Id == payment.MarkerId);
            var result = InstanceMarkers.Power.Single(item => item.Id == payment.ResultId);
            var before = InstanceMarkers.Count(source.Markers, marker.Id);
            if (before == 0)
                throw new OperationError("棋子没有这枚强化标记");
            var remaining = InstanceMarkers.Change(source.Markers, marker.Id, marker.Label, -1);
            board.Figures[board.Figures.IndexOf(source)] = source with { Markers = remaining.Length > 0 ? remaining : null };
            var role = PowerMarkerRole(defending);
            var payments = new Dictionary<string, int>(CurrentAttack.PowerMarkerPayments);
            foreach (var key in new[] { $"{role}.{marker.Id}", $"{role}.total", marker.Id, "total" })
                payments[key] = payments.GetValueOrDefault(key) + 1;
            board.Attack = CurrentAttack with { PowerMarkerPayments = payments };
            rules.EffectOutputs.Add(new(CurrentAttack.Id, "modifyRoll",
                EffectRuntime.Fields(("roll", "current"), ("field", result.Field), ("delta", 1)), CurrentAttack.Id, defending ? figure.Owner : seat)
            {
                PublicRollValue = StoryVisibility.CanSeeFigure(board, source.Id, null),
                Source = new(new("marker", marker.Id, marker.Label), FigureDamage.Audience(board, source.Id))
            });
            var payer = GroupDisplay.InSentence(room, board, figure);
            var detail = source.Id == figure.Id ? $"{payer} 花费 1 枚{marker.Label}"
                : $"{payer} 花费{GroupDisplay.InSentence(room, board, source)}的 1 枚{marker.Label}";
            var audience = StoryVisibility.Intersect(AttackAudience(CurrentAttack.AttackerId, CurrentAttack.Position!.Target),
                FigureDamage.Audience(board, source.Id));
            rules.Log(AttackPowerChoice, $"{detail}，{before} → {before - 1}，本次攻击 +1【{result.ResultLabel}】。", audience,
                summary: BattleReport.SpendPower(GroupDisplay.InSentence(room, board, source), marker.Label, before, result.ResultLabel));

            var window = PowerMarkerWindow(figure, defending);
            window.Values!["attack.powerMarker.source"] = JsonSerializer.SerializeToElement(source.Id);
            window.Values["attack.powerMarker.id"] = JsonSerializer.SerializeToElement(marker.Id);
            window.Values["attack.powerMarker.field"] = JsonSerializer.SerializeToElement(result.Field);
            window.Values["attack.powerMarker.count"] = JsonSerializer.SerializeToElement(1);
            var windowData = JsonSerializer.SerializeToElement(window, Database.Json);
            var attackResponse = rules.Enqueue(RuleTiming.AttackPowerMarker, PowerMarkerKey(defending), windowData);
            var discardResponse = EffectRuntime.EnqueueMarkerDiscard(rules, source.Id, source.Owner, marker.Id, 1, audience);
            if (attackResponse || discardResponse)
            {
                rules.EnqueueContinuation(PowerMarkerContinuation, windowData);
                return;
            }
        }
        ContinueAfterPowerMarker(rules, defending);
    }

    private EffectWindow PowerMarkerWindow(FigureView figure, bool defending)
    {
        var window = AttackWindow() with { Seat = defending ? figure.Owner : seat };
        window.Values!["attack.powerMarker.figure"] = JsonSerializer.SerializeToElement(figure.Id);
        window.Values["attack.powerMarker.role"] = JsonSerializer.SerializeToElement(PowerMarkerRole(defending));
        return window;
    }

    private static string PowerMarkerRole(bool defending) => defending ? "defender" : "attacker";

    // 同一效果可分别响应攻击方和防守方，排队时须按参战角色区分。
    private string PowerMarkerKey(bool defending) => $"{CurrentAttack.Id}:{PowerMarkerRole(defending)}";

    private static bool IsDefending(EffectWindow window) =>
        EffectRuntime.Text(window.Values!.GetValueOrDefault("attack.powerMarker.role")) == "defender";

    private void ContinueAfterPowerMarker(RuleBatchContext rules, RuleTrigger trigger) =>
        ContinueAfterPowerMarker(rules, IsDefending(EffectRuntime.ReadWindow(rules, trigger)));

    private void ContinueAfterPowerMarker(RuleBatchContext rules, bool defending)
    {
        if (defending)
            PrepareAttackDice(rules);
        else
            OfferAttackPowerMarker(rules, defending: true);
    }
}
