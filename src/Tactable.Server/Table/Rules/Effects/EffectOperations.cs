using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private static readonly Dictionary<string, Action<EffectExecution>> Operations = new(StringComparer.Ordinal)
    {
        ["if"] = effect => effect.Branch(),
        ["sequence"] = effect => effect.Insert(effect.Read<EffectOp[]>("operations")!),
        ["choose"] = effect => effect.Choose(),
        ["forEachTarget"] = effect => effect.ForEach(),
        ["markOnce"] = effect => effect.Mark(),
        ["resource"] = effect => effect.Resource(),
        ["modifyStat"] = effect => effect.ModifyStat(),
        ["move"] = effect => effect.Move(),
        ["extraMovement"] = effect => effect.ExtraMovement(),
        ["extraAction"] = effect => effect.ExtraAction(),
        ["extraActivation"] = effect => effect.ExtraActivation(),
        ["deploy"] = effect => effect.Deploy(),
        ["returnGroup"] = effect => effect.ReturnGroup(),
        ["exhaust"] = effect => effect.ExhaustCard(),
        ["discard"] = effect => effect.DiscardCard(),
        ["draw"] = effect => effect.Draw(),
        ["reveal"] = effect => effect.Reveal(),
        ["returnCard"] = effect => effect.ReturnCard(),
        ["roll"] = effect => effect.Roll(),
        ["test"] = effect => effect.Test(),
        ["missionRoute"] = effect => effect.Route(),
        ["modifyCost"] = effect => effect.ModifyCost(),
        ["replaceDefeat"] = effect => effect.ReplaceDefeat(),
        ["damage"] = effect => effect.DamageOrCondition(),
        ["strain"] = effect => effect.DamageOrCondition(),
        ["recover"] = effect => effect.DamageOrCondition(),
        ["applyCondition"] = effect => effect.DamageOrCondition(),
        ["removeCondition"] = effect => effect.DamageOrCondition(),
        ["defeat"] = effect => effect.DamageOrCondition(),
        ["cleave"] = effect => effect.DamageOrCondition(),
        ["blast"] = effect => effect.DamageOrCondition(),
        ["addDie"] = effect => effect.AttackOutput(),
        ["removeDie"] = effect => effect.AttackOutput(),
        ["rerollDie"] = effect => effect.AttackOutput(),
        ["replaceDie"] = effect => effect.AttackOutput(),
        ["modifyRoll"] = effect => effect.AttackOutput(),
        ["pierce"] = effect => effect.AttackOutput(),
        ["extraAttack"] = effect => effect.ExtraAttack()
    };

    private void Branch() => Insert(Read<EffectOp[]>(Matches(Read<ConditionExpr>("condition")) ? "then" : "else") ?? []);

    private void Choose()
    {
        var value = Arg("source");
        var options = value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Select(item => new ChoiceOptionView(item.GetString()!, item.GetString()!)).ToArray()
            : Candidates(value.Deserialize<TargetSpec>(Database.Json)!, limit: true)
                .Select(item => new ChoiceOptionView(item.Id, item.Label)).ToArray();
        var choice = Pick("choose", options, ArgText("prompt")!, always: true, optional: !Arg("required").GetBoolean());
        if (choice is not null)
        {
            state.Values["choice." + ArgText("choiceId")] = JsonSerializer.SerializeToElement(choice);
            state.Changed = true;
        }
    }

    private void ForEach()
    {
        var targets = Candidates(Read<TargetSpec>("target")!, limit: true);
        if (targets.Length > Number("limit", 1))
            throw new OperationError("效果的遍历目标超过上限");
        var operations = Read<EffectOp[]>("operations")!;
        state.Steps.InsertRange(1, targets.SelectMany(target => operations.Select(operation => new EffectStep(operation, target.Id))));
    }

    private void Mark()
    {
        var scope = ArgText("scope")!;
        var period = Period(scope);
        var key = ArgText("key")!;
        var marks = Board.Effects.Marks;
        if (marks.Count(item => item.EffectId == Source.Id && item.Key == key && item.Scope == scope && item.Period == period) >= Number("limit", 1))
        {
            state.Steps.RemoveRange(1, state.Steps.Count - 1);
            return;
        }
        marks.Add(new(Source.Id, key, scope, period));
        state.Changed = true;
    }

    private void Resource()
    {
        var owner = ArgText("target") switch
        {
            "owner" => Seat,
            "p1" or "p2" => ArgText("target"),
            _ => Target()?.Owner
        };
        if (owner is null)
            return;
        var id = ArgText("resourceId");
        var index = Board.Trackers.FindIndex(item => item.Id == id && (item.Owner is null || item.Owner == owner));
        if (index == -1)
            throw new OperationError($"找不到效果使用的资源「{id}」");
        var tracker = Board.Trackers[index];
        Board.Trackers[index] = ModePreset.WithTrackerValue(tracker, (long)tracker.Value + Number("delta", int.MinValue));
        state.Changed = true;
    }

    private void ModifyCost()
    {
        if (Target() is not { } target)
            return;
        var limit = Number("limit");
        Output("modifyCost", ("costKind", ArgText("costKind")), ("targetId", target.Id),
            ("delta", Math.Clamp(Number("delta", int.MinValue), -limit, limit)));
    }

    private void Route()
    {
        var id = ArgText("storybookId")!;
        if (Board.Story?.StorybookId != id)
            throw new OperationError("效果路由与当前故事书不符");
        var previous = Board.Effects.Route;
        Board.Effects.Route = new(id, ArgText("next") ?? previous?.Next, Read<string[]>("forced") ?? previous?.Forced);
        state.Changed = true;
    }

    private void ReplaceDefeat()
    {
        Output("replaceDefeat", ("targetId", Reference("defeat.figure")));
        Insert(Read<EffectOp[]>("operations")!);
    }

    private void AttackOutput()
    {
        if (state.Window.AttackId is null)
            throw new OperationError("此效果需要攻击窗口");
        var operation = Step.Operation;
        var arguments = new Dictionary<string, JsonElement>(operation.Arguments ?? []);
        foreach (var key in new[] { "amount", "count", "delta" })
            if (arguments.ContainsKey(key))
                arguments[key] = JsonSerializer.SerializeToElement(Number(key, key == "delta" ? int.MinValue : key == "count" ? 1 : 0));
        RecordOutput(operation.Type, arguments);
    }

    private void ExtraAttack()
    {
        if (Target("attacker") is not { Figure: { } attacker })
            return;
        var target = Arg("target").ValueKind == JsonValueKind.Undefined ? null : Target();
        if (!rules.IsPaused && (target is not null || Arg("target").ValueKind == JsonValueKind.Undefined))
            Output("extraAttack", ("attackerId", attacker.Id), ("targetId", target?.Id), ("weapon", ArgText("weapon")));
    }

    private void DamageOrCondition()
    {
        if (Target() is not { } target)
            return;
        // TD 的统一伤害入口合入后接收这些已求值的参数。
        var operation = Step.Operation;
        var arguments = new Dictionary<string, JsonElement>(operation.Arguments ?? []);
        arguments["targetId"] = JsonSerializer.SerializeToElement(target.Id);
        if (arguments.ContainsKey("amount"))
            arguments["amount"] = JsonSerializer.SerializeToElement(Number("amount"));
        if (arguments.ContainsKey("radius"))
            arguments["radius"] = JsonSerializer.SerializeToElement(Number("radius", 1));
        RecordOutput(operation.Type, arguments);
    }

    private void Output(string type, params (string Key, object? Value)[] arguments) =>
        RecordOutput(type, EffectRuntime.Fields(arguments));

    private void RecordOutput(string type, Dictionary<string, JsonElement> arguments)
    {
        Board.Effects.Outputs.Add(new(state.Trigger.Key, type, arguments));
        state.Changed = true;
    }

    private string Period(string scope) => EffectRuntime.Period(Board, scope, state.Window.AttackId)
        ?? throw new OperationError($"效果需要当前有「{scope}」周期");
}
