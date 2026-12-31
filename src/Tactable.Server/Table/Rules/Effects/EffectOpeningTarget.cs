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

    internal static (string[]? Ids, string? Reason) OpeningTargets(
        RuleBatchContext rules, ActiveEffect source, RuleTrigger trigger)
    {
        var def = source.Definition;
        if (ActionCost(def.Cost) == 0 || def.Operations is not [{ Type: "choose" or "recover" or "exhaust" }, ..])
            return default;
        var state = new EffectContinuation(source, trigger, EffectRuntime.ReadWindow(rules, trigger))
        {
            Steps = [.. def.Operations.Select(op => new EffectStep(op, null))]
        };
        var execution = new EffectExecution(rules, state);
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
