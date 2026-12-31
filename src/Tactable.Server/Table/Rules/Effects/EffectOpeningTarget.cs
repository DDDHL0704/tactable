using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    // 只提前列出由发动者作答的首个必选友方，不揭示付费后才出现的选项。
    private bool HasOpeningTarget => state.StepsRun == 0 && !Definition.Source.SecretAgenda
        && state.Trigger.Timing == RuleTiming.EffectActivate && ActionCost(Definition.Cost) > 0
        && Definition.Cost?.Optional != true && Definition.Choices is not { Length: > 0 }
        && state.Steps is [{ Operation.Type: "choose" }, ..] && Arg("required").ValueKind == JsonValueKind.True
        && Arg("source").ValueKind == JsonValueKind.Object && ArgText("chooseSeat") is null && ArgText("remember") is null
        && Read<TargetSpec>("source") is { ObjectKind: "figure", IncludeSelf: true, Relation: "ally" };

    private EffectOp? SharedTargetChoice()
    {
        if (state.Trigger.Timing != RuleTiming.EffectActivate || ActionCost(Definition.Cost) == 0
            || state.Steps is not [{ Operation.Type: "choose" }, var following, ..]
            || Arg("required").ValueKind != JsonValueKind.True || ArgText("chooseSeat") is not null
            || Arg("source").ValueKind != JsonValueKind.Object)
            return null;
        // 有的能力先判断是否存在共同目标，再进入必选分支。
        var next = following.Operation;
        if (next.Type == "if")
        {
            if (next.Arguments is not { } guard || guard.ContainsKey("else")
                || guard["condition"].Deserialize<ConditionExpr>(Database.Json)?.Type != "hasTargets"
                || guard["then"].Deserialize<EffectOp[]>(Database.Json) is not [var first, ..])
                return null;
            next = first;
        }
        return next.Type == "choose" && next.Arguments is { } args
            && args.GetValueOrDefault("required").ValueKind == JsonValueKind.True
            && args.GetValueOrDefault("source") is { ValueKind: JsonValueKind.Object } source
            && source.Deserialize<TargetSpec>(Database.Json)?.AttackableBy is { } attackers
            && attackers.Contains("source.figure") && attackers.Contains("choice." + ArgText("choiceId")) ? next : null;
    }

    internal static (string[]? Ids, string? Reason) OpeningTargets(
        RuleBatchContext rules, ActiveEffect source, RuleTrigger trigger)
    {
        var def = source.Definition;
        if (ActionCost(def.Cost) == 0 || def.Operations is not [{ Type: "choose" or "recover" or "exhaust" or "extraAttack" }, ..])
            return default;
        var state = new EffectContinuation(source, trigger, EffectRuntime.ReadWindow(rules, trigger))
        {
            Steps = [.. def.Operations.Select(op => new EffectStep(op, null))]
        };
        var execution = new EffectExecution(rules, state);
        // 只要求首击现在能打。后续攻击时目标可能已离场。
        if (def.Operations is [{ Type: "extraAttack" }, { Type: "extraAttack" }, ..]
            && !execution.HasRequiredCandidate(state with { Steps = [state.Steps[0]] }, requireAttack: true))
            return (null, "第一次攻击没有能攻击的目标");
        if (execution.SharedTargetChoice() is not null
            && !execution.ChooseTargetOptions(execution.Read<TargetSpec>("source")!, _ => true, source.Seat).Any())
            return (null, "没有能和友方一起攻击的共同目标");
        if (execution.HasOpeningTarget)
        {
            var target = execution.Read<TargetSpec>("source")!;
            var ids = execution.ChooseTargetOptions(target, _ => true, source.Seat).Select(o => o.Id).ToArray();
            return (ids, ids.Length > 0 ? null : execution.RecoveryOnly() ? "没有能恢复伤害的目标" : "范围内没有可选的友方棋子");
        }

        // 横置自身再维修自身也不能空付。恢复之外还有其他收益时，满血仍可以使用。
        if (def.Operations is [{ Type: "recover" }] or [{ Type: "exhaust" }, { Type: "recover" }]
            && def.Operations[^1].Arguments is { } args
            && EffectRuntime.Text(args.GetValueOrDefault("resource")) == "damage"
            && args.GetValueOrDefault("target").ValueKind == JsonValueKind.Object
            && args["target"].Deserialize<TargetSpec>(Database.Json)?.Kind == "self"
            && rules.Board.Figures.Find(f => f.Id == source.FigureId) is { } self && !execution.CanRepair(self))
            return (null, self.Damage == 0 ? "自己没有可恢复的伤害" : "自己现在不能恢复伤害");
        return default;
    }

    // 恢复量取决于检定，或还能改选弃状态时，只提示当前局面，不替玩家放弃。
    internal static bool NothingToRecover(RuleBatchContext rules, ActiveEffect source, RuleTrigger trigger)
    {
        var ops = source.Definition.Operations;
        if (ops is not [.., { Type: "recover" or "test" or "if" }]
            || ops.SkipLast(1).Any(op => op.Type != "choose"))
            return false;

        static EffectOp? Single(EffectOp op, string key) =>
            op.Arguments?.GetValueOrDefault(key) is { ValueKind: JsonValueKind.Array } branch
                && branch.Deserialize<EffectOp[]>(Database.Json) is [var only] ? only : null;

        var last = ops[^1];
        var recover = last.Type switch
        {
            "test" when !last.Arguments!.ContainsKey("onFailure") => Single(last, "onSuccess"),
            "if" => Single(last, "then"),
            _ => last
        };
        if (recover is not { Type: "recover", Arguments: { } args }
            || args.GetValueOrDefault("target") is not { ValueKind: JsonValueKind.Object } target)
            return false;
        var targetSpec = target.Deserialize<TargetSpec>(Database.Json)!;
        var remove = Single(last, "else");
        if (last.Type == "if" && (remove is not { Type: "removeCondition", Arguments: { } other }
            || other.GetValueOrDefault("target") is not { ValueKind: JsonValueKind.Object } removal
            || removal.Deserialize<TargetSpec>(Database.Json) != targetSpec))
            return false;

        var state = new EffectContinuation(source, trigger, EffectRuntime.ReadWindow(rules, trigger))
        {
            Steps = [.. ops.Select(op => new EffectStep(op, null))]
        };
        var execution = new EffectExecution(rules, state);
        var figures = rules.Board.Figures.Where(f => Stories.StoryVisibility.CanSeeFigure(rules.Board, f.Id, source.Seat));
        if (targetSpec.Kind == "self")
            figures = figures.Where(f => f.Id == source.FigureId);
        else if (ops[0].Type == "choose" && execution.Arg("source").ValueKind == JsonValueKind.Object
            && targetSpec.Selector == "choice." + execution.ArgText("choiceId"))
        {
            var choices = execution.ChooseTargetOptions(execution.Read<TargetSpec>("source")!, _ => true, source.Seat);
            figures = figures.Where(f => choices.Any(option => option.Id == f.Id));
        }
        else
            return false;
        var resource = EffectRuntime.Text(args.GetValueOrDefault("resource"));
        var category = remove is null ? null : EffectRuntime.Text(remove.Arguments!.GetValueOrDefault("category"));
        return resource is "damage" or "strain" or "strainThenDamage" && !figures.Any(f =>
            resource != "strain" && execution.CanRepair(f) || resource != "damage" && f.Strain > 0
            || remove is not null && execution.RemovableConditions(f, category).Length > 0);
    }

    private bool CanRepair(FigureView figure) => figure.Damage > 0
        && FigureDamage.AllowsDamageRecovery(rules.Room, Board, figure, Definition.Source.Kind == "card" ? Definition.Source.Ref : null);

    private bool RecoveryOnly()
    {
        if (state.Steps is not [{ Operation.Type: "choose" }, var following])
            return false;
        var next = following.Operation;
        // 任务可以替换恢复量，兑现的仍须是同一名对象的伤害恢复。
        bool Recovers(EffectOp op) => op.Type == "recover" && op.Arguments is { } args
            && EffectRuntime.Text(args.GetValueOrDefault("resource")) == "damage"
            && args.GetValueOrDefault("target").ValueKind == JsonValueKind.Object
            && args["target"].Deserialize<TargetSpec>(Database.Json) is { Kind: "context", Selector: var selector }
            && selector == "choice." + ArgText("choiceId");
        return Recovers(next) || next.Type == "if" && next.Arguments is { } branches
            && branches.TryGetValue("then", out var yes) && branches.TryGetValue("else", out var no)
            && yes.Deserialize<EffectOp[]>(Database.Json) is [var a] && Recovers(a)
            && no.Deserialize<EffectOp[]>(Database.Json) is [var b] && Recovers(b);
    }
}
