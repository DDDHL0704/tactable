using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record SurgePreview(long ViewOrder, bool Ok, string? Preview = null, AttackTally? Estimate = null,
    bool Possible = false, SurgePreviewOption[]? Options = null, string? PossibleReason = null);

internal sealed record SurgePreviewOption(string Id, bool CanSelect, string? Reason = null,
    string? Preview = null, AttackTally? Estimate = null, bool Possible = false, string? PossibleReason = null);

internal sealed partial class RoomService
{
    public async Task<SurgePreview> QuerySurgePreview(string connectionId, JsonElement request)
    {
        var (room, seat, order) = await Locked(() => TryGetClient(connectionId, out var current, out var client)
            ? (current, current.SeatOf(client.PlayerId), client.Push.ViewOrder)
            : (null, null, 0L));
        var denied = new SurgePreview(order, false);
        if (seat is null || room?.PendingBatch is not { Choice: { HandlerId: BoardActions.SurgeChoice } choice } pending
            || choice.Seat != seat || room.UndoRequest is not null)
            return denied;
        try
        {
            var input = new OperationInput(request);
            if (input.Text("choiceId") != choice.Id || input.TextArray("surgeIds") is not { } ids)
                return denied;
            return BoardActions.PreviewSurges(room, pending, choice, ids, order, ruleHooks.HasExtraAttackHooks) ?? denied;
        }
        catch (OperationError)
        {
            // 不回显猜测的编号、隐藏来源或旧待选中的对象。
            return denied;
        }
    }
}

internal sealed partial class BoardActions
{
    internal static SurgePreview? PreviewSurges(RoomState room, RuleBatch pending, PendingChoice choice,
        string[] ids, long order, bool extraHooks)
    {
        var board = room.Board;
        if (board.Attack is not { Position: not null } attack || attack.Seat != choice.Seat
            || board.Rolls.Find(r => r.Id == attack.Id) is not { Target: not null, Measure.Distance: not null } roll
            || !StoryVisibility.CanSeeRoll(board, roll, choice.Seat)
            || EstimateContext(room, board, pending, roll, choice.Seat) is not { } rules)
            return null;

        var actions = ResumeAttack(rules);
        var (total, scripts) = actions.ValidateSurgeOrder(rules, choice, ids, includeOptions: true);
        var available = total.Options.ToDictionary(o => o.Ability.Id);
        var prefix = new PlannedSurges(roll, attack);
        foreach (var id in ids)
            prefix = Append(prefix, id);
        var group = Forecast(prefix, [.. attack.Purchases, .. ids]);
        var options = choice.Options.Where(o => o.Id != Pass).Select(option =>
        {
            var id = option.Id;
            if (available.TryGetValue(id, out var candidate) && candidate.Reason is { } reason)
                return new SurgePreviewOption(id, false, reason);
            if (candidate is null)
                return new SurgePreviewOption(id, false, "这项电能力已没有合法目标或不能使用");
            var result = Forecast(Append(prefix, id), [.. attack.Purchases, .. ids, id]);
            return new SurgePreviewOption(id, true, null, result.Preview, result.Estimate, result.Reason is not null, result.Reason);
        }).ToArray();
        return new(order, true, group.Preview, group.Estimate, group.Reason is not null, options, group.Reason);

        PlannedSurges Append(PlannedSurges current, string id)
        {
            if (scripts.TryGetValue(id, out var script))
            {
                // 只在预计副本上预留最少补费。真选组后仍由部署结算按实际价格扣除。
                var state = current.Attack;
                var next = current with { Attack = state with
                {
                    SurgeFundedDeploymentSpent = state.SurgeFundedDeploymentSpent + script.Extra
                } };
                return next.AddScript(script.Source.Definition);
            }
            return available[id].Ability.Effects.Cleave > 0 ? current with { Possible = true } : current;
        }

        (string Preview, AttackTally Estimate, string? Reason) Forecast(PlannedSurges plan, string[] purchases)
        {
            // 每个分支只替换骰卡和攻击，不复制整桌。先锁定电预算，再让防守方的减穿透等修正读到本组购买。
            var copy = rules.Board with
            {
                Rolls = [plan.Roll],
                Attack = plan.Attack with { Purchases = purchases, ClosedSurges = total.Surges with { Spent = 0 } },
                Effects = rules.Board.Effects with { Marks = [.. rules.Board.Effects.Marks] }
            };
            var context = new RuleBatchContext(rules.Room with { Board = copy }, copy, choice.Seat, null,
                EstimateHooks, rules.PendingRules.Copy(), preview: true);
            var branch = ResumeAttack(context);
            var projected = branch.EstimateAttack(context, pending, choice.Seat);
            var abilities = branch.SurgeAbilities(roll.Target.Kind == "figure");
            var result = branch.ResolveAttack(projected, abilities, purchases);
            branch.UpdateAttackTally(projected, result, abilities);
            var pierce = plan.Roll.Modifiers.Pierce > 0 || purchases.Any(id => available[id].Ability.Effects.Pierce > 0);
            var outcome = result.Outcome!;
            var conditions = plan.Conditions.Where(c => !c.RequiresDamage || outcome.Damage > 0)
                .Select(c => c.Condition);
            var summary = plan.Conditions.Length == 0 ? result.SummaryZh : AttackResolver.Describe(
                outcome with { Conditions = outcome.Conditions.Union(conditions).ToArray() }, result.Surges);
            var reason = plan.Possible ? "pendingChoice"
                : extraHooks || attack.DamageReplacement is not null ? "response"
                : EffectRuntime.SurgeResponse(context, branch.AttackWindow(), outcome, pierce, purchases.Length > attack.Purchases.Length);
            return (summary, branch.CurrentAttackRoll.Tally!, reason);
        }
    }

    private sealed record PlannedSurges(RollView Roll, AttackState Attack, bool Possible = false)
    {
        internal (AttackCondition Condition, bool RequiresDamage)[] Conditions { get; init; } = [];

        // 整项必须能确定。碰到选人、掷骰或其他未决步骤，连前面的修正都不猜，只计标价。
        internal PlannedSurges AddScript(EffectDef effect)
        {
            var uncertain = this with { Possible = true };
            var next = this;
            foreach (var op in effect.Operations)
            {
                if (EffectExecution.IsCardReadinessChoice(op))
                    return uncertain;
                var args = op.Arguments;
                switch (op.Type)
                {
                    case "modifyRoll" or "pierce" or "recover" or "changeMarker" or "recordAttackFlag"
                        or "resource" or "exhaust" or "readyCard" or "redrawSourceCommand" or "extraMovement"
                        when args?.GetValueOrDefault("target") is not { ValueKind: JsonValueKind.Object } t
                            || !t.TryGetProperty("kind", out var k) || k.GetString() is not ("playerChoice" or "random"):
                        break;
                    case "removeCondition" when args?.ContainsKey("conditionId") == true:
                        break;
                    case "forceAttackMiss":
                        next = next with { Attack = next.Attack with { ForcedMiss = true } };
                        break;
                    case "addBlast" when args?.GetValueOrDefault("amount") is { ValueKind: JsonValueKind.Number } amount:
                        next = next with { Attack = next.Attack with { AddedBlast = checked(next.Attack.AddedBlast + amount.GetInt32()) } };
                        break;
                    case "applyCondition" when args is not null && args.TryGetValue("target", out var target):
                        // 带范围等附加限制的目标仍交给实际选择窗口。
                        if (target.EnumerateObject().Any(p => p.Name is not ("kind" or "selector" or "objectKind")))
                            return uncertain;
                        var kind = target.GetProperty("kind").GetString();
                        if (kind == "context")
                            kind = target.TryGetProperty("selector", out var selector) ? selector.GetString() : null;
                        var defender = kind is "target" or "attack.target";
                        if (!defender && kind is not ("self" or "attacker" or "attack.attacker"))
                            return uncertain;
                        var id = args["conditionId"].GetString()!;
                        var deferred = args.TryGetValue("requiresAttackDamage", out var needs) ? needs.GetBoolean() : defender;
                        if (defender && Roll.Target!.Kind != "figure" || deferred && Attack.SuppressedKeywords.Contains($"condition.{id}"))
                            break;
                        var condition = new AttackCondition(id, defender ? AttackConditionTarget.Defender : AttackConditionTarget.Attacker);
                        next = next with { Conditions = [.. next.Conditions, (condition, deferred)] };
                        break;
                    default:
                        return uncertain;
                }
            }
            var numeric = effect with { Operations = effect.Operations.Where(o => o.Type is "modifyRoll" or "pierce").ToArray() };
            return PreviewContentSurge(Roll, numeric) is { } roll ? next with { Roll = roll } : uncertain;
        }
    }
}
