using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal static class FigureConditionHooks
{
    private sealed record FigureTimingData(string? FigureId, string GroupId, string Seat);

    internal static void Register(RuleHooks hooks)
    {
        hooks.Register(RuleTiming.AfterAction, RuleHookScope.Mission, 0, "conditions.afterAction",
            (context, trigger) => ResolveTiming(context, trigger, ConditionTiming.ActionResolved));
        hooks.Register(RuleTiming.ActivationEnd, RuleHookScope.Mission, 0, "conditions.activationEnd",
            (context, trigger) => ResolveTiming(context, trigger, ConditionTiming.ActivationEnded));
    }

    internal static string? AttackBlocked(PackageDef package, FigureView figure) =>
        ConditionEngine.CanAttack(ForQuery(figure), Definitions(package, figure)) ? null : "眩晕不能攻击";

    internal static string? MoveBlocked(PackageDef package, FigureView figure, bool voluntary) =>
        ConditionEngine.CanLeaveSpace(ForQuery(figure), Definitions(package, figure), voluntary)
            ? null : "眩晕不能主动离格";

    internal static string[] Discardable(PackageDef package, FigureView figure)
    {
        var definitions = Definitions(package, figure);
        return figure.Conditions.Where(id => definitions[id].SpecialActionDiscard).ToArray();
    }

    internal static ConditionRollSnapshot CaptureRoll(RuleBatchContext context, string figureId, ConditionRollRole role)
    {
        var figure = FigureDamage.RequireFigure(context.Board, figureId);
        return ConditionEngine.CaptureRoll(FigureDamage.Conditions(context.Board, figure),
            Definitions(context.Room.Package, figure), role);
    }

    internal static ConditionModifier ResultModifiers(RuleBatchContext context, string figureId, ConditionRollRole role)
    {
        var figure = FigureDamage.RequireFigure(context.Board, figureId);
        return ConditionEngine.CaptureResultModifiers(FigureDamage.Conditions(context.Board, figure),
            Definitions(context.Room.Package, figure), role);
    }

    internal static void ResolveRoll(RuleBatchContext context, string figureId, ConditionRollSnapshot roll)
    {
        if (context.Board.Figures.Find(item => item.Id == figureId) is not { Defeated: false, IsWithdrawn: false } figure)
            return;
        var timing = roll.Modifier.Role == ConditionRollRole.Test ? ConditionTiming.TestResolved : ConditionTiming.AttackResolved;
        Resolve(context, figure, new(timing) { Roll = roll });
    }

    internal static FigureView Discard(BoardState board, PackageDef package, FigureView figure, string conditionId)
    {
        if (!Discardable(package, figure).Contains(conditionId))
            throw new OperationError("这个状态不能用特殊行动弃置");

        // 先弃置，之后 A 包派发行动结束。解除流血的行动不会再次受流血疲劳。
        return FigureDamage.SetConditions(board, figure, FigureDamage.Conditions(board, figure)
            .Where(condition => condition.Id != conditionId).ToArray());
    }

    private static void ResolveTiming(RuleBatchContext context, RuleTrigger trigger, ConditionTiming timing)
    {
        if (trigger.Data?.Deserialize<FigureTimingData>(Database.Json) is not { FigureId: { } id } data
            || context.Board.Figures.Find(item => item.Id == id) is not { Defeated: false, IsWithdrawn: false } figure
            || figure.GroupId != data.GroupId || figure.Owner != data.Seat)
            return;
        Resolve(context, figure, new(timing) { IsOwnActivation = true });
    }

    private static void Resolve(RuleBatchContext context, FigureView figure, ConditionEvent ruleEvent)
    {
        if (figure.Conditions.Length == 0)
            return;
        var applied = FigureDamage.Conditions(context.Board, figure);
        var result = ConditionEngine.ResolveEvent(applied, Definitions(context.Room.Package, figure), ruleEvent);
        var audience = FigureDamage.Audience(context.Board, figure.Id);

        if (result.RemovedInstanceIds.Length != 0)
        {
            FigureDamage.SetConditions(context.Board, figure, result.Conditions);
            foreach (var condition in applied.Where(item => result.RemovedInstanceIds.Contains(item.InstanceId)))
                context.Log("figure.conditionDiscard",
                    $"{figure.Label} 弃置{ConditionName(context.Room.Package, condition.Id)}", audience);
        }
        if (result.SufferStrain != 0)
        {
            context.Log("figure.strain", $"{figure.Label} 因流血承受 {result.SufferStrain} 点疲劳", audience);
            FigureDamage.ChangeStrain(context, figure.Id, StrainMode.Suffer, result.SufferStrain);
        }
    }

    internal static string ConditionName(PackageDef package, string id) =>
        package.Conditions.FirstOrDefault(condition => condition.Id == id) is { } definition
            ? ContentName.Display(definition.Name, definition.NameZh) : id;

    private static AppliedCondition[] ForQuery(FigureView figure) =>
        figure.Conditions.Select(id => new AppliedCondition(id, id)).ToArray();

    private static Dictionary<string, FigureConditionDefinition> Definitions(PackageDef package, FigureView figure) =>
        figure.Conditions.Distinct().ToDictionary(id => id, id => Definition(package, id));

    private static FigureConditionDefinition Definition(PackageDef package, string id)
    {
        // 已经导入的内容包可能用了自己的 ID。保留常见 ID 和中文名的映射。
        var kind = id switch
        {
            "stun" or "stunned" => "眩晕",
            "bleed" or "bleeding" => "流血",
            "weaken" or "weakened" => "虚弱",
            "focus" or "focused" => "专注",
            "hidden" => "隐匿",
            _ => ConditionName(package, id).Trim()
        };
        return kind switch
        {
            "眩晕" => new(id)
            {
                Restrictions = ConditionRestriction.Attack | ConditionRestriction.VoluntaryLeaveSpace,
                SpecialActionDiscard = true
            },
            "流血" => new(id)
            {
                SpecialActionDiscard = true,
                Triggers = [new(ConditionTiming.ActionResolved) { SufferStrain = 1, OwnActivationOnly = true }]
            },
            "虚弱" => new(id)
            {
                Modifiers = [new(ConditionRollRole.Attack) { Surge = -1 }, new(ConditionRollRole.Defense) { Evade = -1 }],
                Triggers = [new(ConditionTiming.ActivationEnded) { Remove = true, OwnActivationOnly = true }]
            },
            "专注" => Focus(package, id),
            "隐匿" => new(id)
            {
                Modifiers = [new(ConditionRollRole.Attack) { Surge = 1 }, new(ConditionRollRole.Defense) { Accuracy = -2 }],
                Triggers = [new(ConditionTiming.AttackResolved) { Remove = true, RollRole = ConditionRollRole.Attack }]
            },
            _ => new(id)
        };
    }

    private static FigureConditionDefinition Focus(PackageDef package, string id)
    {
        var green = package.Dice.FirstOrDefault(die => die.Pool == "attack" &&
            (die.Id is "green" or "attack-green" or "green-attack"
             || die.Color.Equals("green", StringComparison.OrdinalIgnoreCase)
             || ContentName.Display(die.Name, die.NameZh).Trim() is "绿骰" or "绿色骰" or "绿色攻击骰"));
        if (green is null)
            return new(id);
        return new(id)
        {
            Modifiers = [new(ConditionRollRole.Attack) { AddedDice = [green.Id] }, new(ConditionRollRole.Test) { AddedDice = [green.Id] }],
            Triggers =
            [
                new(ConditionTiming.AttackResolved)
                {
                    Remove = true, RequiresRollParticipation = true, RollRole = ConditionRollRole.Attack
                },
                new(ConditionTiming.TestResolved)
                {
                    Remove = true, RequiresRollParticipation = true, RollRole = ConditionRollRole.Test
                }
            ]
        };
    }
}
