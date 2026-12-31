using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using static Tactable.Server.Content.PackageValidation;

namespace Tactable.Server.Content;

internal sealed partial class EffectValidation
{
    private sealed record OperationScope(TargetSpec? Target, bool Manual, bool ReplaceDefeat, bool MissionRoute,
        string[] Timing, string? GroupAttachment, string? AgendaKind, bool CampaignReward, bool UnitTrigger = false,
        string? CardRef = null, bool SecretAgenda = false, bool MissionSource = false, bool UnitActivation = false,
        bool DiscardCommand = false, bool GrantAtStart = false);

    // 任务效果的所属方取自触发者，可能是任一方。从棋子里选时允许写明由哪一方选。
    private static bool ChoosesFigureForSeat(Arguments args, OperationScope scope) =>
        scope.MissionSource && String(args["chooseSeat"]) is "p1" or "p2"
        && args["source"].ValueKind == JsonValueKind.Object
        && args["source"].TryGetProperty("objectKind", out var kind) && String(kind) is "figure" or "hero";

    private void ValidateOperations(EffectOp[] operations, string label, OperationScope scope, int depth)
    {
        Require(depth <= 8 && operations.Length <= 32 && (operations.Length > 0 || scope.Manual && depth == 0),
            $"{label}的操作序列需有 1 到 32 项，且嵌套不能超过 8 层");

        for (var index = 0; index < operations.Length; index++)
        {
            var operation = operations[index];
            var position = $"{label}第 {index + 1} 个操作";
            if (operation is null || !Text(operation.Type))
                throw new InvalidDataException($"{position}缺少 type");

            var args = new Arguments(operation.Arguments ?? [], $"{position}「{operation.Type}」");
            if (args.Has("chooseSeat"))
            {
                Require(operation.Type switch
                {
                    "choose" => args["source"].ValueKind == JsonValueKind.Array || ChoosesFigureForSeat(args, scope),
                    "repeatChoice" or "gainConditions" => true,
                    "chooseTargets" => String(args["chooseSeat"]) == "opponent"
                        && args["target"].ValueKind == JsonValueKind.Object
                        && args["target"].TryGetProperty("objectKind", out var kind) && String(kind) == "figure",
                    "chooseNextActivationGroup" => String(args["chooseSeat"]) is "p1" or "p2" or "opponent",
                    "rerollDie" => args.Has("choose") && OnlyAt(scope.Timing, RuleTiming.AttackRoll)
                        && String(args["pool"]) is "attack" or "defense" or "attackOrDefense",
                    _ => false
                }, $"{args.Label}的 chooseSeat 需要显式选项、任务指定一方选择棋子、对手选择棋子、选择下一激活组或攻击掷骰时点的重掷待选");
                args.Check("chooseSeat", value => String(value) is { } selector
                    && (selector is "p1" or "p2" or "opponent" or "attack.attacker.owner" or "attack.target.owner"
                        || selector == "mission" && scope.MissionSource && operation.Type is "choose" or "repeatChoice"
                        || operation.Type is "choose" or "repeatChoice"
                            && selector.StartsWith("choice.", StringComparison.Ordinal)
                            && selector.EndsWith(".owner", StringComparison.Ordinal) && selector.Length > 13));
            }
            switch (operation.Type)
            {
                case "setAttackDiceChoice":
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackDeclare),
                        $"{position}需要 attack.declare 时点");
                    var choice = ReadObject<AttackDiceChoice>(args["choice"], args.Label + "的 choice");
                    Require(ValidAttackDiceChoice(choice, dice), $"{args.Label}的攻击骰选择规则无效");
                    break;
                case "revealDeploymentGroup":
                case "replaceAttackDiceFromOpenGroup":
                    if (operation.Type == "revealDeploymentGroup")
                        args.Check("unitDefIds", value => ArrayOf(value,
                            id => units.Any(unit => unit.Id == String(id) && unit.Side == "p1"), maximum: units.Length)
                            && ValidStrings(value.EnumerateArray().Select(id => String(id)!).ToArray()));
                    Require(scope.CardRef is not null && OnlyAt(scope.Timing, RuleTiming.AttackDeclare),
                        $"{position}需要卡牌来源和 attack.declare 时点");
                    break;
                case "finishAgenda":
                    args.Check("action", value => String(value) is "discard" or "shuffle" or "choose");
                    Require(scope.AgendaKind is "secret" or "ongoing" && !scope.Timing.Contains(RuleTiming.CampaignSettle),
                        $"{args.Label}需要以秘密或持续议程为来源，并在任务结算前处理");
                    break;
                case "grantRoundAction":
                    Require(scope.AgendaKind == "secret" && !scope.Manual && OnlyAt(scope.Timing, RuleTiming.RoundStart),
                        $"{args.Label}需要在 round.start 由秘密议程授予行动");
                    args.Check("effectId", value => String(value) is { } id && effects.Any(effect =>
                        effect is { Source: { Kind: "card", RoundGrant: true } source }
                        && source.Ref == scope.CardRef && effect.Id == id));
                    break;
                case "grantActivationAction":
                    Require(scope.AgendaKind == "secret" && !scope.Manual
                        && scope.SecretAgenda && OnlyAt(scope.Timing, RuleTiming.EffectActivate),
                        $"{args.Label}需要在 effect.activate 公开秘密议程后授予行动");
                    args.Check("effectId", value => String(value) is { } id && effects.Any(effect =>
                        effect is { Source: { Kind: "card", ActivationGrant: true } source }
                        && source.Ref == scope.CardRef && effect.Id == id));
                    break;
                case "waitForInsertedActions":
                    Require(!scope.Timing.Contains(RuleTiming.CampaignSettle), $"{args.Label}只用于任务内");
                    break;
                case "drawCampaignAgenda":
                    Require(!scope.Timing.Contains(RuleTiming.CampaignSettle), $"{args.Label}只用于任务内");
                    break;
                case "chooseCampaignCreditPayment":
                    Require(OnlyAt(scope.Timing, RuleTiming.MissionStart), $"{args.Label}只用于 mission.start");
                    args.Value("amount", 1);
                    args.String("prompt");
                    ValidateBranch(args, "onPaid", scope, depth, optional: true);
                    ValidateBranch(args, "onDeclined", scope, depth);
                    break;
                case "grantCampaignResource":
                    args.Check("resource", value => String(value) is "influence" or "credits" or "xp");
                    Require(OnlyAt(scope.Timing, RuleTiming.MissionEnd)
                        || OnlyAt(scope.Timing, RuleTiming.FigureDefeated) && scope.AgendaKind == "ongoing"
                            && String(args["resource"]) == "influence",
                        $"{args.Label}只用于 mission.end，或持续议程在 figure.defeated 获得影响力");
                    args.Value("amount", 0);
                    break;
                case "removeCampaignReward":
                    Require(OnlyAt(scope.Timing, RuleTiming.CampaignSettle), $"{args.Label}只用于 campaign.settle");
                    args.Check("seat", value => String(value) is "p1" or "p2");
                    args.Check("cardDefId", value => String(value) is { } id
                        && cards.TryGetValue(id, out var definition) && definition.Deck == "奖励");
                    break;
                case "consumeCampaignReward":
                    Require(scope.CampaignReward && !scope.Timing.Contains(RuleTiming.CampaignSettle),
                        $"{args.Label}需要以奖励牌为来源，并在当前任务结算前执行");
                    break;
                case "reinforceAdjacent":
                    Require(depth == 0 && index == 0 && scope.CardRef is { } cardId
                        && cards.GetValueOrDefault(cardId) is { Deck: "command" } command
                        && OnlyAt(scope.Timing, RuleTiming.CommandCardPlay)
                        && (command is { CommandWindow: "round.start", CommandRequiresMatch: true }
                            || command.CommandWindow is null && operations.Length == 1),
                        $"{args.Label}只能作为轮初指令牌的首步或激活中指令牌的唯一操作");
                    args.String("tag");
                    args.Check("maxReinforceCost", value => Integer(value, 0), optional: true);
                    args.Check("shuffleSource", value => value.ValueKind == JsonValueKind.True, optional: true);
                    break;
                case "removeOpponentCommandDiscard":
                    Require(scope.CardRef is { } sourceId && cards.GetValueOrDefault(sourceId) is { Deck: "command" }
                        && OnlyAt(scope.Timing, RuleTiming.CommandCardPlay),
                        $"{position}只能用于指令牌打出时移除对手指令弃牌");
                    break;
                case "searchCommandByFigureName":
                case "borrowCommand":
                case "attachCommandToEnemyGroup":
                    Require(depth == 0 && operations.Length == 1 && OnlyAt(scope.Timing, RuleTiming.CommandCardPlay),
                        $"{position}只能作为打出指令牌时的唯一操作");
                    break;
                case "attachToGroup":
                    Require(scope.GroupAttachment == "available", $"{args.Label}需要 source.groupAttachment 为 available");
                    args.Check("remainingFigures", value => Integer(value, 1)
                        && OnlyAt(scope.Timing, RuleTiming.FigureDefeated, RuleTiming.EffectActivate, RuleTiming.DeployAfter), optional: true);
                    args.Check("tags", value => ArrayOf(value, tag => Text(String(tag))), optional: true);
                    args.Check("tagsAny", value => ArrayOf(value, tag => Text(String(tag)))
                        && value.GetArrayLength() > 0, optional: true);
                    args.String("faction", optional: true);
                    args.Check("attackType", value => String(value) is "melee" or "ranged", optional: true);
                    if (args.Has("baseSize"))
                    {
                        var size = ReadObject<UnitSize>(args["baseSize"], args.Label + "的 baseSize");
                        Require(size is { W: > 0, H: > 0 }, $"{args.Label}的底座宽高须为正整数");
                    }
                    args.String("storeAs", optional: true);
                    args.Check("influenceCost", value => Integer(value, 1), optional: true);
                    if (args.Has("influenceCost"))
                        Require(scope.AgendaKind == "secret" && OnlyAt(scope.Timing, RuleTiming.DeployAfter),
                            $"{args.Label}的 influenceCost 只用于部署后的秘密议程");
                    break;
                case "chooseGroupAttachment":
                    Require(scope.UnitTrigger && OnlyAt(scope.Timing, RuleTiming.DeployAfter, RuleTiming.SkirmishSetupComplete, RuleTiming.RoundStart),
                        $"{args.Label}需要无费用的单位来源触发效果，时点为 deploy.after、skirmish.setupComplete 或 round.start");
                    args.Check("cardDefIds", value => ArrayOf(value, item =>
                            String(item) is { } id && cards.ContainsKey(id))
                        && value.GetArrayLength() > 0 && value.EnumerateArray().Select(String).Distinct().Count()
                        == value.GetArrayLength());
                    break;
                case "damage":
                case "strain":
                case "recover":
                case "cleave":
                    args.Value("amount", 0);
                    args.Target("target", scope.Target);
                    if (operation.Type == "recover")
                        args.Check("resource", value => String(value) is "damage" or "strain" or "strainThenDamage" or "both");
                    if (operation.Type == "damage")
                    {
                        args.String("damageType", optional: true);
                        args.Check("resolveDamageHooks", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                            optional: true);
                    }
                    break;
                case "restoreHeroFace":
                    args.Target("target", scope.Target);
                    args.Check("allowDamaged", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    if (args.Has("remainingHealth"))
                        args.Value("remainingHealth", 1);
                    break;
                case "setConditionImmunity":
                    args.String("category", optional: true);
                    goto case "setDamageImmunity";
                case "setDamageImmunity":
                    args.Target("target", scope.Target);
                    args.Check("enabled", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False);
                    break;
                case "destroyToken":
                case "removeToken":
                    args.Target("target", scope.Target);
                    break;
                case "applyCondition":
                    args.Check("conditionId", value => String(value) is { } id && conditions.Contains(id));
                    args.Target("target", scope.Target);
                    args.Check("requiresAttackDamage",
                        value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    Require(!args.Has("requiresAttackDamage")
                        || OnlyAt(scope.Timing, RuleTiming.AttackSurgeSpend, RuleTiming.AttackSurgeResolve)
                        || args["requiresAttackDamage"].ValueKind == JsonValueKind.True
                            && OnlyAt(scope.Timing, RuleTiming.AttackBeforeSurges),
                        $"{position}的 requiresAttackDamage 需要 attack.beforeSurges、attack.surgeSpend 或 attack.surgeResolve 时点");
                    if (args.Has("duration"))
                        ValidateDuration(ReadObject<DurationSpec>(args["duration"], args.Label + "的 duration"),
                            args.Label + "的 duration");
                    break;
                case "replaceAppliedCondition":
                    Require(OnlyAt(scope.Timing, RuleTiming.ConditionApplied),
                        $"{position}的状态替换只用于 condition.applied");
                    args.String("category");
                    break;
                case "gainConditions":
                    args.Target("target", scope.Target);
                    args.String("category");
                    args.Value("count", 1);
                    break;
                case "discardConditionOrPower":
                    args.Target("target", scope.Target);
                    args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    break;
                case "removeCondition":
                    args.Target("target", scope.Target);
                    args.Check("conditionId", value => String(value) is { } id && conditions.Contains(id), optional: true);
                    args.String("category", optional: true);
                    args.Check("chooser", value => String(value) == "targetOwner", optional: true);
                    args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    Require(!args.Has("conditionId") || !args.Has("category") && !args.Has("chooser") && !args.Has("optional"),
                        $"{args.Label}指定 conditionId 时不能设置状态待选参数");
                    break;
                case "removeAllConditions":
                    args.Target("target", scope.Target);
                    args.String("category", optional: true);
                    break;
                case "blockCondition":
                    Require(OnlyAt(scope.Timing, RuleTiming.ConditionApplyCheck),
                        $"{position}需要 condition.applyCheck 时点");
                    args.String("category");
                    break;
                case "exchangeGroupReadiness":
                    Require(depth == 0 && operations.Length == 1 && OnlyAt(scope.Timing, RuleTiming.ActivationGroupEnd),
                        $"{args.Label}只能作为整组激活结束响应的唯一操作");
                    args.Check("sharedTags", value => ArrayOf(value, item => Text(String(item))));
                    break;
                case "reduceDefeatPoints":
                    Require(depth == 0 && operations.Length == 1 && OnlyAt(scope.Timing, RuleTiming.FigureDefeated),
                        $"{args.Label}只能作为全组击败响应的唯一操作");
                    args.Check("amount", value => Integer(value, 1));
                    break;
                case "defeat":
                    args.Target("target", scope.Target);
                    if (args.Has("halfVictoryPoints"))
                    {
                        args.Check("halfVictoryPoints", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False);
                        Require(scope.CardRef is { } defeatCard && cards.GetValueOrDefault(defeatCard) is { Deck: "command" }
                            && OnlyAt(scope.Timing, RuleTiming.CommandCardPlay),
                            $"{args.Label}的 halfVictoryPoints 只用于指令牌打出时的击败");
                    }
                    break;
                case "addDie":
                case "removeDie":
                case "rerollDie":
                case "replaceDie":
                    args.Check("pool", value => operation.Type == "rerollDie"
                            ? String(value) is "attack" or "defense" or "test" or "free" or "attackOrDefense"
                        : String(value) is "attack" or "defense" or "test");
                    if (String(args["pool"]) == "free")
                        Require(OnlyAt(scope.Timing, RuleTiming.DiceRoll),
                            $"{args.Label}的 free 骰池重掷需要 dice.roll 时点");
                    if (args.Has("countAttribute"))
                    {
                        Require(operation.Type == "rerollDie" && String(args["pool"]) == "attack"
                            && OnlyAt(scope.Timing, RuleTiming.AttackRoll) && args.Has("choose")
                            && !args.Has("count") && !args.Has("countTargets"),
                            $"{args.Label}的 countAttribute 只用于攻击骰重掷待选，不能另填次数");
                        args.String("countAttribute");
                        args.Target("attributeOwner");
                        args.Check("excludeDie", Die, optional: true);
                    }
                    else if (args.Has("countTargets"))
                    {
                        Require(operation.Type == "rerollDie" && String(args["pool"]) == "test"
                            && OnlyAt(scope.Timing, RuleTiming.TestRoll) && args.Has("choose") && !args.Has("count"),
                            $"{args.Label}的 countTargets 只用于 test.roll 的重掷待选，与 count 二选一");
                        args.Target("countTargets");
                    }
                    else if (operation.Type != "replaceDie")
                        args.Value("count", 1);
                    if (operation.Type == "addDie")
                    {
                        args.Check("die", Die);
                        if (String(args["pool"]) == "test")
                            Require(OnlyAt(scope.Timing, RuleTiming.TestBeforeRoll),
                                $"{args.Label}只能在 test.beforeRoll 增加检定骰");
                    }
                    else if (operation.Type == "replaceDie")
                    {
                        var pool = String(args["pool"]);
                        var chooseFrom = args.Has("chooseFrom");
                        var chooseTo = args.Has("chooseTo");
                        args.String("from", optional: chooseFrom);
                        bool Replacement(JsonElement value) => Die(value)
                            && (pool != "defense" || !chooseFrom && !chooseTo || dice[String(value)!].Pool == pool);
                        args.Check("to", value => Replacement(value) || ArrayOf(value, Replacement), optional: chooseTo);
                        args.Check("chooseFrom", value => String(value) is "optional" or "required", optional: true);
                        args.Check("chooseTo", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                            optional: true);
                        args.Check("differentFrom", value => value.ValueKind == JsonValueKind.True, optional: true);
                        if (args.Has("differentFrom"))
                            Require(chooseFrom && args["chooseTo"].ValueKind == JsonValueKind.True
                                && dice.Values.Count(die => die.Pool == pool) >= 2,
                                $"{args.Label}的 differentFrom 需要选择原骰与替换骰，且对应骰池至少要有两种骰子");
                        Require(args.Has("from") || chooseFrom, $"{args.Label}需要 from 或 chooseFrom");
                        Require(args.Has("to") || chooseTo && args["chooseTo"].ValueKind == JsonValueKind.True,
                            $"{args.Label}需要 to 或 chooseTo");
                        if (chooseFrom || chooseTo)
                            Require(pool == "attack" && OnlyAt(scope.Timing, RuleTiming.AttackDicePool)
                                || pool == "defense" && OnlyAt(scope.Timing, RuleTiming.AttackDeclare, RuleTiming.AttackDicePool),
                                $"{args.Label}的骰子待选需要 attack.dicePool 时点，防御骰也可在 attack.declare 时选择");
                    }
                    else
                        args.String("selector", optional: true);
                    if (operation.Type is "rerollDie" or "removeDie" && args.Has("choose"))
                    {
                        args.Check("choose", value => String(value) is "optional" or "required"
                            || String(value) == "oneOrMore" && operation.Type == "rerollDie"
                                && OnlyAt(scope.Timing, RuleTiming.AttackRoll)
                                && String(args["pool"]) is "attack" or "defense" or "attackOrDefense");
                        if (operation.Type == "removeDie")
                        {
                            args.Check("pool", value => String(value) is "attack" or "defense");
                            Require(OnlyAt(scope.Timing, RuleTiming.AttackDicePool)
                                || String(args["pool"]) == "defense" && OnlyAt(scope.Timing,
                                    RuleTiming.AttackDeclare, RuleTiming.AttackPowerMarker, RuleTiming.AttackDicePool),
                                $"{position}的选择移骰需要 attack.dicePool 时点，防御骰也可在 attack.declare 或 attack.powerMarker 时选择");
                        }
                    }
                    if (operation.Type == "rerollDie" && args.Has("rolledByOwner"))
                    {
                        args.Check("rolledByOwner", value => value.ValueKind == JsonValueKind.True);
                        Require(OnlyAt(scope.Timing, RuleTiming.AttackRoll) && !args.Has("chooseSeat") && !args.Has("opponentRerolls")
                            && (String(args["pool"]) is "attack" or "defense" || String(args["pool"]) == "attackOrDefense"
                                && args.Has("count") && Integer(args["count"], 1) && args["count"].GetInt32() == 1),
                            $"{position}的按骰池归属重掷要求同一方的骰子");
                    }
                    if (operation.Type == "rerollDie" && args.Has("opponentRerolls"))
                    {
                        args.Check("opponentRerolls", value => value.ValueKind == JsonValueKind.True);
                        Require(OnlyAt(scope.Timing, RuleTiming.AttackRoll) && String(args["pool"]) == "attack"
                            && args.Has("choose") && String(args["choose"]) == "required" && !args.Has("chooseSeat")
                            && args.Has("count") && Integer(args["count"], 1) && args["count"].GetInt32() == 1,
                            $"{position}的对手重掷要求效果方选定一颗攻击骰");
                    }
                    if (operation.Type == "rerollDie" && args.Has("attackIcons"))
                    {
                        args.Check("attackIcons", value => Integer(value, 0));
                        Require(String(args["pool"]) == "attack" && OnlyAt(scope.Timing, RuleTiming.AttackRoll),
                            $"{args.Label}的 attackIcons 需要 attack.roll 时点和攻击骰池");
                    }
                    if (args.Has("recordFlag"))
                    {
                        args.String("recordFlag");
                        Require(operation.Type == "rerollDie" && String(args["pool"]) != "test"
                            && OnlyAt(scope.Timing, RuleTiming.AttackRoll),
                            $"{args.Label}的 recordFlag 需要 attack.roll 时点的攻击或防御重掷");
                    }
                    if (operation.Type == "rerollDie" && String(args["pool"]) == "attackOrDefense")
                        Require(args.Has("choose"), $"{args.Label}的 attackOrDefense 重掷需要 choose");
                    break;
                case "chooseReplacementFace":
                    Require(OnlyAt(scope.Timing, RuleTiming.DiceReroll), $"{position}的换骰改面需要 dice.reroll 时点");
                    break;
                case "removeRerolledResult":
                    Require(OnlyAt(scope.Timing, RuleTiming.DiceReroll), $"{position}的重掷结果移除需要 dice.reroll 时点");
                    break;
                case "removeDefenseDieResult":
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackBeforeSurges),
                        $"{position}的防御骰结果移除需要 attack.beforeSurges 时点");
                    break;
                case "chooseDieFace":
                    args.Check("pool", value => String(value) == "attack");
                    args.Check("attackIcons", value => Integer(value, 0), optional: true);
                    args.Check("choose", value => String(value) is "optional" or "required", optional: true);
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackRoll, RuleTiming.AttackBeforeSurges),
                        $"{position}的骰面选择需要 attack.roll 或 attack.beforeSurges 时点");
                    break;
                case "setDiceFromAttribute":
                    args.Check("pool", value => String(value) == "attack");
                    args.String("attribute");
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackDicePool),
                        $"{position}需要 attack.dicePool 时点");
                    break;
                case "blockInteraction":
                    Require(OnlyAt(scope.Timing, RuleTiming.InteractCheck), $"{position}需要 interact.check 时点");
                    args.Target("target", optional: true);
                    break;
                case "allowHeroInteraction":
                    Require(OnlyAt(scope.Timing, RuleTiming.InteractCheck), $"{position}需要 interact.check 时点");
                    args.Check("attributes", value => ArrayOf(value, item => String(item) is not null)
                        && ValidStrings(value.EnumerateArray().Select(item => String(item)!).ToArray()));
                    break;
                case "blockControl":
                    Require(OnlyAt(scope.Timing, RuleTiming.ControlCheck), $"{position}需要 control.check 时点");
                    args.Target("target", optional: true);
                    break;
                case "suppressAbilities":
                    args.Check("effectIds", value => ArrayOf(value, item => String(item) is { } id
                            && effects.Any(effect => effect.Source.Kind == "unit" && effect.Id == id))
                        && ValidStrings(value.EnumerateArray().Select(item => String(item)!).ToArray()));
                    if (args.Has("duration"))
                    {
                        var suppressionDuration = ReadObject<DurationSpec>(args["duration"], args.Label + "的 duration");
                        if (suppressionDuration.Type == "activation")
                            Require(scope.GrantAtStart && depth == 0 && index == 0 && suppressionDuration.Amount is null
                                && !args.Has("target") && scope.Target is null,
                                $"{args.Label}按激活停用须在 activation.start 用 grantTo 授予，作为首步且不另选目标");
                        else
                            Require(suppressionDuration is { Type: "attachment", Amount: null }
                                && scope.GroupAttachment == "attached" && OnlyAt(scope.Timing, RuleTiming.GroupAttached)
                                && !args.Has("target"), $"{args.Label}按附属牌停用需要 group.attached 时点及 attached 牌来源");
                    }
                    else
                        args.Target("target", scope.Target);
                    break;
                case "ignoreFiguresForActivation":
                    Require(scope.UnitActivation, $"{position}需要单位在自身激活期间主动发动");
                    break;
                case "modifyAttackSight":
                    var activeSight = OnlyAt(scope.Timing, RuleTiming.AttackTargeting)
                        && (args.Has("ignoreFigures") || args.Has("originRange"))
                        && !args.Has("ignoreSourceFigure");
                    var passiveSight = OnlyAt(scope.Timing, RuleTiming.AttackTargetCheck)
                        && args.Has("ignoreSourceFigure") != args.Has("ignoreFigures")
                        && !args.Has("originRange") && !args.Has("forActivation");
                    Require(activeSight && (!args.Has("forActivation") || args.Has("ignoreFigures")) || passiveSight,
                        $"{position}需要攻击视线时点和有效的视线修正");
                    args.Check("ignoreFigures", value => value.ValueKind == JsonValueKind.True, optional: true);
                    args.Check("originRange", value => Integer(value, 1), optional: true);
                    args.Check("ignoreSourceFigure", value => value.ValueKind == JsonValueKind.True, optional: true);
                    args.Check("forActivation", value => value.ValueKind == JsonValueKind.True, optional: true);
                    break;
                case "extendAttackReach":
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackTargetCheck),
                        $"{position}需要 attack.targetCheck 时点");
                    args.Check("reach", value => Integer(value, 2));
                    break;
                case "modifyAttack":
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackTargeting),
                        $"{position}需要 attack.targeting 时点");
                    args.Check("options", ValidAttackModifierOptions);
                    break;
                case "addSurge":
                    var ability = ReadObject<SurgeDef>(args["ability"], args.Label + "的 ability");
                    Require(ability.Cost > 0 && ValidSurges([ability], conditions), args.Label + "的电能力无效");
                    break;
                case "addSurgesFromCarriedWeapons":
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackBeforeSurges),
                        $"{position}需要 attack.beforeSurges 时点");
                    args.Check("cardDefIds", value => ArrayOf(value, item =>
                        String(item) is { } id && cards.TryGetValue(id, out var card) && card.Weapon is not null));
                    break;
                case "addSurgeFromFigure":
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackPowerMarker),
                        $"{position}需要 attack.powerMarker 时点");
                    args.Target("target", scope.Target);
                    var surgeSource = ReadObject<TargetSpec>(args["target"], args.Label + "的 target");
                    Require(surgeSource.ObjectKind == "figure" && surgeSource.Relation == "ally"
                        && surgeSource.Range is not null,
                        $"{args.Label}的 target 须限定范围内的友方棋子");
                    break;
                case "shareFigureSurges":
                    Require(scope.UnitTrigger && OnlyAt(scope.Timing, RuleTiming.AttackBeforeSurges),
                        $"{position}需要单位来源的无费用触发效果和 attack.beforeSurges 时点");
                    args.Target("target", scope.Target);
                    var recipient = ReadObject<TargetSpec>(args["target"], args.Label + "的 target");
                    Require(recipient is { Kind: "attacker", Relation: "ally", Range: not null, IncludeSelf: not true },
                        $"{args.Label}的 target 须限定范围内的其他友方攻击者");
                    break;
                case "modifyRoll":
                    args.Check("field", value => String(value) is "accuracy" or "damage" or "surge" or "block" or "evade" or "dodge" or "successes");
                    args.Value("delta", int.MinValue);
                    args.String("roll");
                    break;
                case "lockAttackResults":
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackBeforeSurges),
                        $"{position}需要 attack.beforeSurges 时点");
                    args.Check("results", value => value.ValueKind == JsonValueKind.Object
                        && value.EnumerateObject().Any()
                        && value.EnumerateObject().All(field => RollIcon(field.Name)
                            && field.Value.ValueKind == JsonValueKind.Number
                            && field.Value.TryGetInt32(out var total) && total >= 0), optional: true);
                    break;
                case "convertRoll":
                    args.Check("pool", value => String(value) is "attack" or "defense");
                    args.Check("from", value => RollIcon(String(value)));
                    args.Check("to", value => String(value) is not null
                        || ArrayOf(value, item => String(item) is not null));
                    args.Value("count", 1);
                    Require(args["to"].ValueKind == JsonValueKind.String
                            ? RollIcon(String(args["to"])) && String(args["to"]) != String(args["from"])
                            : args["to"].EnumerateArray().All(item => RollIcon(String(item))),
                        $"{args.Label}的目标图标无效");
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackRoll, RuleTiming.AttackBeforeSurges,
                        RuleTiming.DefenseResolve, RuleTiming.AttackResolve),
                        $"{position}的图标转换需要 attack.roll、attack.beforeSurges、defense.resolve 或 attack.resolve 时点");
                    break;
                case "allowPowerMarker":
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackBeforePowerMarker),
                        $"{position}的强化标记授权需要 attack.beforePowerMarker 时点");
                    args.Check("markerIds", value => ArrayOf(value, PowerMarkerId, InstanceMarkers.Power.Length), optional: true);
                    args.Target("target", scope.Target);
                    break;
                case "convertPowerMarker":
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackBeforePowerMarker),
                        $"{position}的强化标记转换需要 attack.beforePowerMarker 时点");
                    args.Check("markerId", PowerMarkerId, optional: true);
                    args.Check("as", value => PowerMarkerId(value) && String(value) != String(args["markerId"]));
                    break;
                case "suppressAttackKeyword":
                    args.Check("keyword", value => String(value) is "pierce" or "blast" or "cleave", optional: true);
                    args.Check("conditionId", value => String(value) is { } id && conditions.Contains(id), optional: true);
                    Require(args.Has("keyword") != args.Has("conditionId"), $"{position}的 keyword 和 conditionId 需要二选一");
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackRoll, RuleTiming.DefenseResolve, RuleTiming.AttackResolve),
                        $"{position}的关键词抑制需要 attack.roll、defense.resolve 或 attack.resolve 时点");
                    break;
                case "modifySurgeUses":
                    args.Value("amount", 1, optional: true);
                    args.Check("maxUses", value => Integer(value, 1), optional: true);
                    Require(args.Has("amount") != args.Has("maxUses"), $"{position}的 amount 和 maxUses 需要二选一");
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackBeforeDeclare, RuleTiming.AttackDicePool, RuleTiming.AttackBeforeSurges),
                        $"{position}的电能力次数修正需要 attack.beforeDeclare、attack.dicePool 或 attack.beforeSurges 时点");
                    break;
                case "pierce":
                    args.Value("amount", 0);
                    args.String("roll");
                    break;
                case "reducePierce":
                    args.Value("amount", 1, optional: true);
                    args.Check("convertTo", value => String(value) == "damage", optional: true);
                    Require(OnlyAt(scope.Timing, RuleTiming.DefenseResolve, RuleTiming.AttackResolve),
                        $"{position}的穿透扣减需要 defense.resolve 或 attack.resolve 时点");
                    break;
                case "addCleave":
                    args.Value("amount", 0);
                    args.Check("separate", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackDeclare, RuleTiming.AttackBeforeSurges, RuleTiming.AttackSurgeSpend, RuleTiming.AttackSurgeResolve, RuleTiming.AttackResolve),
                        $"{position}的追加顺劈需要 attack.declare、attack.beforeSurges、attack.surgeSpend、attack.surgeResolve 或 attack.resolve 时点");
                    break;
                case "addBlast":
                    args.Value("amount", 1);
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackDeclare, RuleTiming.AttackDicePool,
                        RuleTiming.AttackBeforeSurges, RuleTiming.AttackSurgeSpend, RuleTiming.AttackSurgeResolve, RuleTiming.AttackResolve),
                        $"{position}的增加爆炸需要攻击宣告、攻击骰池、花电前、花电或攻击结算时点");
                    break;
                case "reduceBlast":
                    args.Value("amount", 0, optional: true);
                    args.String("storeAs", optional: true);
                    args.String("prompt", optional: true);
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackDamage),
                        $"{position}的扣减爆炸需要 attack.damage 时点");
                    break;
                case "requireAttackAccuracy":
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackResolve),
                        $"{args.Label}只用于 attack.resolve");
                    args.Value("amount", 1);
                    break;
                case "forceAttackMiss":
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackDeclare, RuleTiming.AttackSurgeSpend, RuleTiming.AttackSurgeResolve),
                        $"{position}的失手效果需要 attack.declare、attack.surgeSpend 或 attack.surgeResolve 时点");
                    break;
                case "replaceDamage":
                    args.Check("resource", value => String(value) is "strain" or "zero");
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackDamage),
                        $"{position}的伤害替代需要 attack.damage 时点");
                    break;
                case "damageAroundAttackTarget":
                    args.Value("radius", 1);
                    args.Value("amount", 1);
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackAfter, RuleTiming.AttackSurgeAfter),
                        $"{position}的攻击后范围伤害需要 attack.after 或 attack.surgeAfter 时点");
                    break;
                case "blast":
                    if (args.Has("wholeFootprint"))
                    {
                        args.Check("wholeFootprint", value => value.ValueKind == JsonValueKind.True);
                        Require(OnlyAt(scope.Timing, RuleTiming.FigureBeforeDefeat)
                            && args["target"].ValueKind == JsonValueKind.Object
                            && ReadObject<TargetSpec>(args["target"], args.Label + "的 target") is
                                { Kind: "context", Selector: "defeat.figure" },
                            $"{position}的 wholeFootprint 只用于 figure.beforeDefeat 的 defeat.figure 中心");
                    }
                    args.Value("radius", 1);
                    args.Value("amount", 0);
                    args.Target("target", scope.Target);
                    args.String("damageType", optional: true);
                    args.String("excludeRef", optional: true);
                    args.Check("includeCenter", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    break;
                case "interact":
                case "chooseInteract":
                case "chooseDoorAction":
                    if (operation.Type == "chooseDoorAction")
                    {
                        args.Check("interact", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                        args.Value("damage", 1, optional: true);
                        Require(args["interact"].ValueKind != JsonValueKind.False || args.Has("damage"),
                            $"{position}至少需要一种门操作");
                    }
                    if (operation.Type is "interact" or "chooseInteract")
                    {
                        args.Check("asHero", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                            optional: true);
                        args.Value("bonusSuccesses", 1, optional: true);
                    }
                    if (operation.Type == "interact")
                        args.Target("target", scope.Target);
                    else
                        Require(!args.Has("target"), $"{position}的候选由互动规则生成");
                    args.String("figure", optional: true);
                    Require(OnlyAt(scope.Timing, RuleTiming.ActivationStart, RuleTiming.EffectActivate, RuleTiming.EffectAfter,
                        RuleTiming.InteractAfter), $"{position}只能在激活或效果后时点执行");
                    break;
                case "openAdjacentUnlockedDoor":
                    args.Target("target", scope.Target);
                    break;
                case "move":
                    args.Target("target", scope.Target);
                    Require(args.Has("occupiedTarget") || !args.Has("storeOccupiedAs"),
                        args.Label + "的 storeOccupiedAs 需要使用 occupiedTarget");
                    if (args.Has("occupiedTarget"))
                    {
                        Require(!args.Has("destination"), args.Label + "的 occupiedTarget 不能和 destination 同时使用");
                        args.Target("occupiedTarget");
                        Require(ReadObject<TargetSpec>(args["occupiedTarget"], args.Label + "的 occupiedTarget").ObjectKind
                            is "figure" or "hero", args.Label + "的 occupiedTarget 必须筛选棋子");
                        args.String("storeOccupiedAs", optional: true);
                        foreach (var option in new[] { "optional", "requireCandidate" })
                            args.Check(option, value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                                optional: true);
                        Require(!args.Has("allowStay"), args.Label + "的 occupiedTarget 不使用 allowStay");
                    }
                    else if (args.Has("direction"))
                    {
                        args.Check("direction", Direction);
                        Require(!args.Has("destination") && String(args["mode"]) == "push",
                            args.Label + "的 direction 只能用于推动，不能和 destination 同时使用");
                        foreach (var option in new[] { "optional", "allowStay", "requireCandidate" })
                            Require(!args.Has(option), args.Label + "的 " + option + " 需要使用格子筛选");
                    }
                    else if (args["destination"] is { ValueKind: JsonValueKind.Object } destination &&
                        destination.TryGetProperty("kind", out _))
                    {
                        args.Target("destination");
                        foreach (var option in new[] { "optional", "allowStay", "requireCandidate" })
                            args.Check(option, value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                                optional: true);
                        Require(ReadObject<TargetSpec>(destination, args.Label + "的 destination").ObjectKind == "space",
                            args.Label + "的 destination 必须筛选格子");
                    }
                    else
                    {
                        foreach (var option in new[] { "optional", "allowStay", "requireCandidate" })
                            Require(!args.Has(option), args.Label + "的 " + option + " 需要使用格子筛选");
                        args.Check("destination", value => Text(String(value)) || Cell(value)
                            || ArrayOf(value, Cell, 256) && value.GetArrayLength() > 0);
                    }
                    args.String("storeAs", optional: true);
                    if (String(args["mode"]) == "exactSpaces")
                    {
                        Require(args["destination"] is { ValueKind: JsonValueKind.Object } routeChoice
                            && routeChoice.TryGetProperty("kind", out var kind) && String(kind) == "playerChoice",
                            args.Label + "的 exactSpaces 需要玩家逐步选格");
                        Require(!args.Has("allowStay"), args.Label + "的 exactSpaces 不使用 allowStay");
                        args.Check("points", value => Integer(value, 1) && value.GetInt32() <= 256);
                    }
                    else
                        args.Value("points", 0, optional: true);
                    args.Check("mode", value => String(value) is "voluntary" or "voluntarySpaces" or "push" or "exactSpaces",
                        optional: true);
                    Require(!args.Has("occupiedTarget") || String(args["mode"]) != "exactSpaces",
                        args.Label + "的 occupiedTarget 不能用于 exactSpaces");
                    foreach (var option in new[] { "mobileTransit", "choosePath" }.Where(args.Has))
                    {
                        args.Check(option, value => value.ValueKind is JsonValueKind.True or JsonValueKind.False);
                        Require(String(args["mode"]) == "voluntarySpaces" && !args.Has("occupiedTarget")
                            && args["destination"] is { ValueKind: JsonValueKind.Object } landing
                            && landing.TryGetProperty("kind", out var selection) && String(selection) == "playerChoice",
                            args.Label + $"的 {option} 需要 voluntarySpaces 和玩家选择终点");
                    }
                    Require(!args.Has("choosePath") || !args.Has("allowStay"), args.Label + "的 choosePath 不使用 allowStay");
                    args.Check("resolveMovementHooks", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    ValidateBranch(args, "onMoved", scope, depth, optional: true);
                    break;
                case "place":
                    args.Target("target", scope.Target);
                    args.Target("destination");
                    Require(ReadObject<TargetSpec>(args["destination"], args.Label + "的 destination").ObjectKind == "space",
                        args.Label + "的 destination 必须筛选格子");
                    args.Check("requireCandidate", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    args.Check("fitAroundDestination", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    ValidateBranch(args, "onPlaced", scope, depth, optional: true);
                    break;
                case "pushOutsideRegion":
                    args.Target("target", scope.Target);
                    args.String("regionId");
                    break;
                case "openDoor":
                    args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    goto case "closeDoor";
                case "closeDoor":
                    args.Target("target");
                    Require(ReadObject<TargetSpec>(args["target"], args.Label + "的 target").ObjectKind == "door",
                        args.Label + "的 target 必须筛选门");
                    break;
                case "pushToken":
                    args.Check("movementSeat", value => String(value) is "p1" or "p2", optional: true);
                    if (args.Has("movementSeat"))
                        Require(!(args.Has("ignoreTerrain") && args["ignoreTerrain"].ValueKind == JsonValueKind.True
                            || args.Has("allowOccupied") && args["allowOccupied"].ValueKind == JsonValueKind.True),
                            $"{args.Label}按移动点移动不能忽略地形或允许共格");
                    args.Check("ignoreTerrain", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    ValidateBranch(args, "onMoved", scope, depth, optional: true);
                    args.Target("target");
                    Require(ReadObject<TargetSpec>(args["target"], args.Label + "的 target").ObjectKind == "token",
                        args.Label + "的 target 必须筛选标记物");
                    args.Value("spaces", 0);
                    ValidatePushDestination(args);
                    args.Check("excludeSameDef", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    args.Check("allowOccupied", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    break;
                case "placeToken":
                    args.Check("tokenDefId", value => String(value) is { } id && tokenIds.Contains(id));
                    args.Target("destination");
                    var placement = ReadObject<TargetSpec>(args["destination"], args.Label + "的 destination");
                    Require(placement.ObjectKind == "space" && placement.Kind != "random",
                        args.Label + "的 destination 必须筛选可选格子");
                    args.Target("source", optional: true);
                    if (args.Has("source"))
                    {
                        var source = ReadObject<TargetSpec>(args["source"], args.Label + "的 source");
                        Require(source.ObjectKind == "token" && source.Kind != "random",
                            args.Label + "的 source 必须筛选可选标记物");
                        Require(placement.Anchor is null && (placement.Kind == "adjacent" || placement.Range.HasValue
                            || placement.LineOfSight.HasValue),
                            args.Label + "使用 source 时，destination 应以所选标记物为锚点筛选距离或视线");
                    }
                    args.Check("allowOccupied", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    args.Check("count", value => Integer(value, 1), optional: true);
                    args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    args.Value("health", 1, optional: true);
                    args.Check("terrain", value => String(value) is "~" or "x" or "#", optional: true);
                    args.Check("owner", value => String(value) is "owner" or "opponent", optional: true);
                    args.String("storeAs", optional: true);
                    args.Check("linkToCard", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    if (args["linkToCard"].ValueKind == JsonValueKind.True)
                        Require(scope.CardRef is not null && !args.Has("source")
                            && (!args.Has("count") || args["count"].GetInt32() == 1),
                            args.Label + "的 linkToCard 要求卡牌来源且只放置一枚标记物");
                    break;
                case "extraMovement":
                    args.Target("target", scope.Target);
                    args.Value("points", 1);
                    args.Check("immediateOutsideActivation", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    break;
                case "extraAttack":
                    args.Target("attacker", scope.Target);
                    args.Check("perAttackDie", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    var perAttackDie = args["perAttackDie"].ValueKind == JsonValueKind.True;
                    if (perAttackDie)
                        Require(args.Has("attack") && args.Has("attacker")
                            && ReadObject<TargetSpec>(args["attacker"], args.Label + "的 attacker")?.Kind == "self",
                            args.Label + "的 perAttackDie 需要自身发起的临时攻击");
                    args.Check("controlAttacker", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    args.Target("target", optional: true);
                    args.Check("attackerCondition", value => String(value) is { } id && conditions.Contains(id),
                        optional: true);
                    args.String("excludeTargetRef", optional: true);
                    args.Check("excludeTargetRefs", value => ArrayOf(value, item => Text(String(item))), optional: true);
                    args.Check("excludeDiceRefs", value => ArrayOf(value, item => Text(String(item))), optional: true);
                    args.String("excludeWeaponRef", optional: true);
                    args.String("weaponOf", optional: true);
                    if (args.Has("weaponOf"))
                        Require(!args.Has("attack") && !args.Has("attackFrom") && !args.Has("surges"),
                            args.Label + "借用武器时不能同时配置临时攻击、借用骰池或临时电能力");
                    Require(!(args.Has("excludeTargetRef") || args.Has("excludeTargetRefs")) || !args.Has("target"),
                        args.Label + "的目标排除引用只能用于普通攻击待选，请在 target 内使用 excludeRef");
                    args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    if (args.Has("attack"))
                    {
                        var attack = ReadObject<AttackDef>(args["attack"], args.Label + "的 attack");
                        Require(!args.Has("weapon") && !args.Has("attackFrom")
                            && PackageValidation.ValidAttack(attack, dice, attackOnly: true),
                            args.Label + "的临时攻击定义无效，且不能同时配置 weapon 或 attackFrom");
                        if (perAttackDie)
                            Require(attack is { Dice.Length: > 0, DiceChoice: null, Rerolls: 0, FocusDie: null },
                                args.Label + "的 perAttackDie 需要固定骰池，重掷和专注骰沿用单位配置");
                        Require(!args.Has("excludeDiceRefs") || attack?.DiceChoice is not null,
                            args.Label + "的 excludeDiceRefs 需要临时攻击的 diceChoice");
                    }
                    else
                        Require(!args.Has("excludeDiceRefs"), args.Label + "的 excludeDiceRefs 需要临时攻击");
                    args.String("weapon", optional: true);
                    args.Check("attackType", value => String(value) is "melee" or "ranged", optional: true);
                    if (args.Has("attackType"))
                        Require(args.Has("weapon"), args.Label + "的 attackType 需要同时配置 weapon");
                    if (args.Has("attackFrom"))
                    {
                        args.Check("attackFrom", value => String(value) is "defeat.figure" or "target");
                        Require(!args.Has("weapon"), args.Label + "的 attackFrom 不能同时配置 weapon");
                        if (String(args["attackFrom"]) == "target")
                            Require(args.Has("target"), args.Label + "的 attackFrom: target 需要配置 target");
                        else
                            Require(OnlyAt(scope.Timing, RuleTiming.FigureDefeated),
                                args.Label + "的 attackFrom: defeat.figure 仅用于 figure.defeated");
                    }
                    if (args.Has("surges"))
                    {
                        var surges = ReadArray<SurgeDef>(args["surges"], args.Label + "的 surges");
                        Require(PackageValidation.ValidSurges(surges, conditions), args.Label + "的临时攻击电能力无效");
                    }
                    ValidateInsertedAttackModifiers(args);
                    args.Check("requireCandidate", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    args.String("storeAs", optional: true);
                    break;
                case "insertAction":
                    args.Target("target", scope.Target);
                    args.Check("actionKind", value => String(value) is "move" or "attack" or "moveThenAttack" or "general" or "additional" or "moveAttackSpecial" or "attackSpecial", optional: true);
                    args.Value("points", 1, optional: true);
                    args.Target("attackTarget", optional: true);
                    if (args.Has("weapon"))
                    {
                        args.String("weapon");
                        Require(String(args["actionKind"]) == "attack" && !args.Has("attack") && !args.Has("attackFrom"),
                            args.Label + "的 weapon 需要 actionKind 为 attack，且不能同时配置 attack 或 attackFrom");
                    }
                    args.Check("attackType", value => String(value) is "melee" or "ranged", optional: true);
                    if (args.Has("attackType"))
                        Require(args.Has("weapon"), args.Label + "的 attackType 需要同时配置 weapon");
                    args.Check("countsAsAction", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    if (args.Has("countsAsAction"))
                        Require(!args.Has("actionKind") || String(args["actionKind"]) == "attack",
                            args.Label + "配置 countsAsAction 时 actionKind 必须是 attack");
                    args.Check("countsAsAttack", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    if (args.Has("countsAsAttack"))
                        Require(String(args["actionKind"]) == "attack" && !args.Has("countsAsAction"),
                            args.Label + "的 countsAsAttack 需要 actionKind 为 attack，且不能同时配置 countsAsAction");
                    if (args.Has("attackFrom"))
                    {
                        args.Check("attackFrom", value => String(value) == "defeat.figure");
                        Require(OnlyAt(scope.Timing, RuleTiming.FigureDefeated) && !args.Has("attack")
                            && String(args["actionKind"]) is "attack" or "moveThenAttack",
                            args.Label + "的 attackFrom 只能用于 figure.defeated 时点的 attack 或 moveThenAttack，且不能同时配置 attack");
                    }
                    if (args.Has("attack"))
                    {
                        var attack = ReadObject<AttackDef>(args["attack"], args.Label + "的 attack");
                        Require(PackageValidation.ValidAttack(attack, dice), args.Label + "的临时攻击定义无效");
                        Require(!args.Has("actionKind") || String(args["actionKind"]) is "attack" or "moveThenAttack",
                            args.Label + "配置临时攻击时 actionKind 必须是 attack 或 moveThenAttack");
                    }
                    if (args.Has("surges"))
                    {
                        var surges = ReadArray<SurgeDef>(args["surges"], args.Label + "的 surges");
                        Require(PackageValidation.ValidSurges(surges, conditions), args.Label + "的临时攻击电能力无效");
                    }
                    if (args.Has("attackModifiers"))
                    {
                        Require(String(args["actionKind"]) != "move", args.Label + "的纯移动不能配置攻击修正");
                        ValidateInsertedAttackModifiers(args);
                    }
                    break;
                case "allowRepeatSpecialAction":
                    Require(depth == 0 && operations.Length == 1 && OnlyAt(scope.Timing, RuleTiming.ActivationStart),
                        $"{args.Label}只能作为激活开始时的唯一操作");
                    break;
                case "extraAction":
                    args.Target("target", scope.Target);
                    if (args.Has("perHostileDefeat"))
                        args.Check("perHostileDefeat", value => value.ValueKind == JsonValueKind.True
                            && depth == 0 && operations.Length == 1 && !args.Has("actionKind")
                            && scope.CardRef is { } sourceCard
                            && cards.GetValueOrDefault(sourceCard) is { Deck: "command", CommandWindow: null,
                                CommandUser.DuringActivation: true }
                            && OnlyAt(scope.Timing, RuleTiming.CommandCardPlay)
                            && args["target"].ValueKind == JsonValueKind.Object
                            && ReadObject<TargetSpec>(args["target"], args.Label + "的 target").Kind == "self");
                    args.String("actionKind", optional: true);
                    break;
                case "choose":
                    args.String("choiceId");
                    args.String("excludeChoiceId", optional: true);
                    if (args["source"].ValueKind == JsonValueKind.Object)
                        args.Target("source");
                    else
                        ValidateChoiceOptions(args);
                    args.Check("required", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False);
                    args.Check("remember", value => String(value) is "round" or "task"
                        || String(value) == "card" && scope.CardRef is not null
                        || String(value) == "campaignHero" && scope.AgendaKind == "ongoing"
                            && OnlyAt(scope.Timing, RuleTiming.MissionStart)
                            && args["source"].ValueKind == JsonValueKind.Object
                            && args["source"].TryGetProperty("objectKind", out var kind) && String(kind) == "hero",
                        optional: true);
                    args.Check("oncePerOption", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    Require(args["oncePerOption"].ValueKind != JsonValueKind.True || !args.Has("remember"),
                        $"{args.Label}的 oncePerOption 只用于本次效果，不能设置 remember");
                    args.Value("maxCost", 0, optional: true);
                    args.String("prompt");
                    break;
                case "repeatChoice":
                    args.String("prompt");
                    var options = ReadArray<RepeatChoiceOption>(args["options"], args.Label + "的 options");
                    Require(options.Length is >= 1 and <= 32 && options.All(option => option is not null
                        && Text(option.Id) && Text(option.Label) && option.Operations is not null)
                        && options.Select(option => option.Id).Distinct(StringComparer.Ordinal).Count() == options.Length,
                        $"{args.Label}需有 1 到 32 个编号互异的选项，每项需有编号、名称及操作");
                    foreach (var option in options)
                    {
                        var optionLabel = $"{args.Label}的选项「{option.Id}」";
                        if (option.Condition is not null)
                            ValidateCondition(option.Condition, optionLabel, 0);
                        ValidateOperations(option.Operations, optionLabel, scope, depth + 1);
                    }
                    break;
                case "consumeChoice":
                    args.String("choiceId");
                    break;
                case "if":
                    var expression = ReadObject<ConditionExpr>(args["condition"], args.Label + "的 condition");
                    ValidateCondition(expression, args.Label + "的 condition", 0);
                    ValidateBranch(args, "then", scope, depth);
                    ValidateBranch(args, "else", scope, depth, optional: true);
                    break;
                case "sequence":
                    ValidateBranch(args, "operations", scope, depth);
                    break;
                case "emitStorySignal":
                    args.String("id");
                    args.String("figure", optional: true);
                    Require(!scope.Timing.Contains(RuleTiming.MissionEnd) && !scope.Timing.Contains(RuleTiming.CampaignSettle),
                        $"{args.Label}需在任务结束前执行");
                    break;
                case "revealStoryEvent":
                    args.String("prompt", optional: true);
                    Require(!scope.Timing.Contains(RuleTiming.MissionEnd) && !scope.Timing.Contains(RuleTiming.CampaignSettle),
                        $"{args.Label}需在任务结束前执行");
                    break;
                case "recordAttackFlag":
                    args.String("key");
                    Require(scope.Timing.All(timing => timing is RuleTiming.AttackBeforeDeclare or RuleTiming.AttackDeclare
                        or RuleTiming.AttackDicePool or RuleTiming.AttackRoll or RuleTiming.AttackBeforeSurges
                        or RuleTiming.AttackSurgeSpend or RuleTiming.AttackSurgeResolve or RuleTiming.DefenseResolve
                        or RuleTiming.AttackResolve or RuleTiming.AttackDamage or RuleTiming.EffectAfter),
                        $"{args.Label}需在攻击结算前执行");
                    break;
                case "replaceAttackTarget":
                    if (args["target"].ValueKind == JsonValueKind.String)
                        args.String("target");
                    else
                        args.Target("target", scope.Target);
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackReplaceTarget),
                        $"{args.Label}只能在 attack.replaceTarget 时点执行");
                    args.Check("ignoreRange", value => value.ValueKind == JsonValueKind.True, optional: true);
                    break;
                case "markOnce":
                    args.String("key");
                    args.Check("scope", value => String(value) is "round" or "activation" or "attack" or "task");
                    args.Check("per", value => String(value) is "source" or "group" or "shared" or "effect" or "seat", optional: true);
                    args.Check("limit", value => Integer(value, 1));
                    args.String("targetRef", optional: true);
                    ValidateBranch(args, "onSuccess", scope, depth, optional: !args.Has("targetRef"));
                    break;
                case "waiveInteractionAction":
                    Require(OnlyAt(scope.Timing, RuleTiming.InteractBefore),
                        $"{args.Label}只能在 interact.before 免除本次互动的行动费用");
                    break;
                case "replaceTestAttribute":
                    Require(OnlyAt(scope.Timing, RuleTiming.TestBeforeRoll),
                        $"{args.Label}只能在 test.beforeRoll 替换检定属性");
                    args.String("attribute");
                    break;
                case "searchSupplyCrate":
                    args.String("figure", optional: true);
                    break;
                case "discardSupplyCrate":
                    Require(scope.Timing.All(timing => timing == RuleTiming.BeforeSupplyDraw),
                        $"{args.Label}只能在补给抽牌前弃置本次互动的箱子");
                    break;
                case "discardSupplyDraw":
                    Require(scope.Timing.All(timing => timing == RuleTiming.SupplyDraw),
                        $"{args.Label}只能拦截本次领取抽出的补给牌");
                    break;
                case "chooseSupplyPair":
                    Require(scope.Timing.All(timing => timing is RuleTiming.BeforeSupplyDraw or RuleTiming.CardDraw),
                        $"{args.Label}只能用于领取补给前或直接抽牌时");
                    args.String("prompt");
                    break;
                case "replaceSupplyDraw":
                    Require(OnlyAt(scope.Timing, RuleTiming.BeforeSupplyDraw),
                        $"{args.Label}只能在补给抽牌前替换本次抽牌");
                    args.Value("count", 1, optional: true);
                    args.String("prompt");
                    args.Check("cardDefIds", value => ArrayOf(value, item =>
                            String(item) is { } id && cards.ContainsKey(id))
                        && value.GetArrayLength() > 0 && value.EnumerateArray().Select(String).Distinct().Count()
                        == value.GetArrayLength());
                    break;
                case "discard":
                    args.String("card");
                    args.String("destination", optional: true);
                    break;
                case "card.move":
                    args.String("card");
                    if (args.Has("destinationHero"))
                    {
                        Require(!args.Has("destination"), $"{args.Label}的 destination 和 destinationHero 只能填一项");
                        args.Target("destinationHero");
                    }
                    else
                        args.String("destination");
                    break;
                case "chooseMoveCard":
                    args.String("zone");
                    args.String("destination");
                    args.String("prompt");
                    args.String("deck", optional: true);
                    args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    args.Check("shuffle", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    ValidateBranch(args, "onSuccess", scope, depth, optional: true);
                    break;
                case "drawCommands":
                    args.Check("count", value => Integer(value, 1));
                    args.String("discardOnePrompt", optional: true);
                    break;
                case "revealCommandForScore":
                    Require(OnlyAt(scope.Timing, RuleTiming.RoundEnd),
                        $"{position}的指令牌堆顶计分只用于 round.end");
                    break;
                case "inspectBothCommandTops":
                case "claimTerminals":
                case "preventMutualAttacks":
                case "reduceOpponentControl":
                case "preventCommandDraw":
                case "preventOpponentCommands":
                case "returnRandomCommand":
                    break;
                case "discardRandomCommands":
                case "inspectCommandTop":
                    if (operation.Type == "inspectCommandTop")
                        args.String("prompt", optional: true);
                    else
                        args.Check("side", value => String(value) is "owner" or "opponent");
                    ValidateBranch(args, "onSuccess", scope, depth, optional: true);
                    goto case "discardCommandTop";
                case "discardCommandTop":
                    args.Check("count", value => Integer(value, 1));
                    break;
                case "redrawSourceCommand":
                    Require(scope.DiscardCommand, $"{position}需要 commandDiscardFor 或 commandRedrawOnDefeat 来源");
                    break;
                case "redrawCommandHand":
                    args.Check("count", value => Integer(value, 1));
                    args.String("prompt");
                    break;
                case "offerCommandDiscard":
                    args.Check("count", value => Integer(value, 1));
                    args.String("prompt");
                    ValidateBranch(args, "onSuccess", scope, depth, optional: true);
                    ValidateBranch(args, "onFailure", scope, depth, optional: true);
                    break;
                case "inspectCommandHand":
                    args.Check("mayDiscard", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    Require(!args.Has("onSuccess") || args.Has("mayDiscard") && args["mayDiscard"].ValueKind == JsonValueKind.True,
                        $"{args.Label}的 onSuccess 需要允许弃牌");
                    ValidateBranch(args, "onSuccess", scope, depth, optional: true);
                    break;
                case "returnExchangePayment":
                    Require(depth == 0 && index == 0
                        && OnlyAt(scope.Timing, RuleTiming.EffectAfter), $"{position}只能作为效果完成响应的第一步");
                    break;
                case "exchangeCommandDiscards":
                    args.String("prompt");
                    args.String("paymentPrompt");
                    break;
                case "chooseSupplyCard":
                    args.Target("target", scope.Target);
                    args.String("prompt");
                    Require(args.Has("topCount") != args.Has("cardDefIds"),
                        $"{args.Label}需要 topCount 或 cardDefIds，二选一");
                    if (args.Has("topCount"))
                    {
                        args.Check("topCount", value => Integer(value, 1));
                        break;
                    }
                    args.Check("cardDefIds", value => ArrayOf(value, item =>
                            String(item) is { } id && cards.ContainsKey(id))
                        && value.GetArrayLength() > 0 && value.EnumerateArray().Select(String).Distinct().Count()
                        == value.GetArrayLength());
                    break;
                case "draw":
                    args.Check("ifAvailable", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    args.String("deck");
                    args.Value("count", 1);
                    args.Check("visibility", value => Visibility(String(value)));
                    args.String("destination", optional: true);
                    break;
                case "searchDeck":
                    args.String("deck");
                    args.Value("count", 1);
                    args.String("destination");
                    args.Check("cardDefIds", value => ArrayOf(value, item => Text(String(item))), optional: true);
                    args.Check("returnUnselected", value => String(value) == "bottom", optional: true);
                    args.Check("shuffle", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    args.String("prompt", optional: true);
                    args.Check("chooser", value => String(value) is "owner" or "p1" or "p2", optional: true);
                    break;
                case "peekDeck":
                    args.Check("reveal", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    args.String("deck");
                    args.Check("chooser", value => String(value) is "owner" or "p1" or "p2", optional: true);
                    break;
                case "arrangeDeck":
                    args.Check("orderOnly", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    Require(!args.Has("destination") || args["orderOnly"].ValueKind != JsonValueKind.True,
                        $"{args.Label}只排序时不能指定弃牌区");
                    args.String("deck");
                    args.Value("count", 1);
                    args.String("destination", optional: true);
                    args.Check("chooser", value => String(value) is "owner" or "p1" or "p2", optional: true);
                    break;
                case "exhaust":
                case "readyCard":
                    if (args.Has("requireCandidate"))
                    {
                        Require(operation.Type == "readyCard" && args.Has("zone"),
                            $"{args.Label}的 requireCandidate 只用于按牌区重置");
                        args.Check("requireCandidate", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False);
                    }
                    var weaponChoice = args.Has("weaponOf");
                    Require(new[] { "zone", "card", "weaponOf" }.Count(args.Has) == 1,
                        $"{args.Label}必须且只能填写 zone、card 或 weaponOf");
                    Require(!weaponChoice || operation.Type == "exhaust", $"{args.Label}的 weaponOf 只用于横置");
                    Require(!args.Has("weaponType") || weaponChoice, $"{args.Label}的 weaponType 需要 weaponOf");
                    if (args.Has("card"))
                    {
                        Require(!args.Has("deckKind") && !args.Has("optional") && !args.Has("onSuccess") && !args.Has("storeAs"),
                            $"{args.Label}的 deckKind、optional、onSuccess 和 storeAs 需要待选");
                        args.String("card");
                        if (operation.Type == "exhaust")
                            args.Check("forTask", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                                optional: true);
                        break;
                    }
                    if (weaponChoice)
                    {
                        args.String("weaponOf");
                        args.Check("weaponType", value => String(value) is "melee" or "ranged", optional: true);
                    }
                    else
                        args.String("zone");
                    args.String("storeAs", optional: true);
                    Require(operation.Type != "exhaust" || !args.Has("forTask"),
                        "待选横置时不能填写 forTask");
                    args.String("deck", optional: true);
                    args.Check("deckKind", value => String(value) is "commanderClass" or "heroClass" or "agenda" or "shop",
                        optional: true);
                    args.Check("cost", value => Integer(value, 0), optional: true);
                    args.String("prompt", optional: true);
                    args.Check("chooser", value => String(value) is "owner" or "p1" or "p2", optional: true);
                    args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        optional: true);
                    ValidateBranch(args, "onSuccess", scope, depth, optional: true);
                    break;
                case "reveal":
                    args.String("object");
                    args.Check("visibility", value => Visibility(String(value)));
                    break;
                case "changeMarker":
                case "transferMarker":
                case "readMarker":
                case "spendMarker":
                    args.Check("markerId", value => MarkerId(String(value)) ||
                        operation.Type is "changeMarker" or "transferMarker" && String(value) == "power");
                    ValidateMarkerHolder(args, "target", "card", scope.Target);
                    if (operation.Type == "transferMarker")
                        ValidateMarkerHolder(args, "destination", "destinationCard");
                    if (operation.Type is "readMarker" or "spendMarker")
                        args.String("storeAs");
                    else if (operation.Type == "transferMarker")
                    {
                        if (String(args["amount"]) != "all")
                            args.Value("amount", 1);
                        else if (args.Has("destination"))
                            args.Check("allowStop", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                    }
                    else
                    {
                        args.String("label", optional: true);
                        args.Value("delta", String(args["markerId"]) == "power" ? 1 : int.MinValue);
                        args.Check("supplyLimit", value => Integer(value, 1) && String(args["markerId"]) != "power"
                            && !PowerMarkerId(args["markerId"]) && Integer(args["delta"], 1) && args["delta"].GetInt32() == 1,
                            optional: true);
                        args.Check("moveExisting", value => args.Has("supplyLimit") && value.ValueKind == JsonValueKind.True,
                            optional: true);
                    }
                    break;
                case "distributeDamage":
                case "distributeStrain":
                case "distributePowerMarkers":
                    args.Value("amount", 0);
                    args.Target("target", scope.Target);
                    if (operation.Type == "distributePowerMarkers" && args.Has("powerId"))
                    {
                        args.Check("powerId", PowerMarkerId);
                        args.Check("allowStop", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                        Require(!args.Has("powerByDefenseDie"), $"{position}指定强化种类后不能再按防御骰选择");
                    }
                    else if (operation.Type == "distributePowerMarkers")
                        args.Check("powerByDefenseDie", value => value.ValueKind == JsonValueKind.Object
                            && value.EnumerateObject().Any()
                            && value.EnumerateObject().All(pair => defenseDice.Contains(pair.Name) && PowerMarkerId(pair.Value)),
                            optional: true);
                    break;
                case "spendMarkerForRoll":
                    args.Check("markerId", value => MarkerId(String(value)));
                    args.Check("figure", value => String(value) is "attack.attacker" or "attack.target");
                    args.Check("fields", value => ArrayOf(value, field => String(field) is "damage" or "accuracy" or "block" or "evade")
                        && value.EnumerateArray().Select(String).Distinct(StringComparer.Ordinal).Count() == value.GetArrayLength());
                    Require(OnlyAt(scope.Timing, RuleTiming.AttackBeforeSurges, RuleTiming.DefenseResolve, RuleTiming.AttackResolve),
                        $"{position}的标记加值需要 attack.beforeSurges、defense.resolve 或 attack.resolve 时点");
                    break;
                case ResourceIncrease.Reduction:
                    args.Value("amount", 1);
                    Require(OnlyAt(scope.Timing, RuleTiming.ResourceBeforeIncrease),
                        $"{position}只用于 resource.beforeIncrease");
                    break;
                case "resource":
                    args.String("resourceId");
                    args.Value("delta", int.MinValue);
                    if (args["target"].ValueKind != JsonValueKind.String)
                        args.Target("target", scope.Target);
                    else
                        args.Check("target", value => String(value) is "p1" or "p2" or "owner" or "opponent");
                    break;
                case "payOpponentScore":
                    Require(depth == 0 && index == 0 && OnlyAt(scope.Timing, RuleTiming.AttackBeforeSurges),
                        $"{args.Label}只能在 attack.beforeSurges 作为首步支付");
                    args.String("storeAs");
                    break;
                case "transferScore":
                    args.Value("amount", 1);
                    Require(OnlyAt(scope.Timing, RuleTiming.RoundEnd, RuleTiming.AttackDeclare),
                        $"{args.Label}只能在 round.end 或 attack.declare 时点执行");
                    break;
                case "roll":
                    args.Check("dice", value => ArrayOf(value, Die));
                    args.String("storeAs");
                    args.String("roller", optional: true);
                    args.Check("visibility", value => Visibility(String(value)), optional: true);
                    break;
                case "test":
                    if (args.Has("attributes"))
                    {
                        Require(!args.Has("attribute"), $"{args.Label}只能填写 attribute 或 attributes");
                        args.Check("attributes", value => ArrayOf(value, item => Text(String(item)))
                            && value.EnumerateArray().Select(String).Distinct().Count() == value.GetArrayLength());
                    }
                    else
                        args.String("attribute");
                    args.Check("adjacentAllies", value => args.Has("heroRole") && value.ValueKind == JsonValueKind.True,
                        optional: true);
                    if (args.Has("heroRole"))
                    {
                        Require(!args.Has("target") && scope.Timing.All(timing => timing == RuleTiming.MissionEvent),
                            $"{args.Label}的 heroRole 仅限剧情事件，不能与 target 同用");
                        args.String("heroRole");
                    }
                    else
                        args.Target("target", scope.Target);
                    args.Value("difficulty", 1);
                    args.Check("successModifier", value => Integer(value, int.MinValue), optional: true);
                    args.Check("strainBonus", value =>
                    {
                        if (value.ValueKind != JsonValueKind.Object || scope.Timing.Contains(RuleTiming.DeployCost)
                            || value.EnumerateObject().Count() != 2)
                            return false;
                        var hasCost = value.TryGetProperty("cost", out var cost);
                        var hasSuccesses = value.TryGetProperty("successes", out var successes);
                        var hasMaxCost = value.TryGetProperty("maxCost", out var maxCost);
                        var hasSuccessesPerCost = value.TryGetProperty("successesPerCost", out var successesPerCost);
                        var fixedCost = hasCost && hasSuccesses && !hasMaxCost && !hasSuccessesPerCost
                            && Integer(cost, 1) && Integer(successes, 1);
                        var selectableCost = !hasCost && !hasSuccesses && hasMaxCost && hasSuccessesPerCost
                            && Integer(maxCost, 1) && Integer(successesPerCost, 1)
                            && (long)maxCost.GetInt32() * successesPerCost.GetInt32() <= int.MaxValue;
                        return fixedCost || selectableCost;
                    }, optional: true);
                    args.String("storeAs", optional: true);
                    ValidateBranch(args, "onSuccess", scope, depth, optional: true);
                    ValidateBranch(args, "onFailure", scope, depth, optional: true);
                    break;
                case "modifyCost":
                    args.String("costKind");
                    args.Target("target", scope.Target);
                    args.Value("delta", int.MinValue);
                    args.Value("limit", 0);
                    if (args.Has("figureCount"))
                    {
                        Require(OnlyAt(scope.Timing, RuleTiming.DeployCost) && !args.Has("duration")
                            && String(args["costKind"]) == "deploy", args.Label + "的部署人数仅能用于本次整组部署");
                        args.Check("figureCount", value => Integer(value, 1));
                    }
                    if (args.Has("duration"))
                    {
                        var duration = ReadObject<DurationSpec>(args["duration"], args.Label + "的 duration");
                        Require(OnlyAt(scope.Timing, RuleTiming.DeployCost, RuleTiming.FigureDefeated) && duration.Amount is null
                            && duration.Type == "task", args.Label + "的 duration 只能在 deploy.cost 或 figure.defeated 填 task");
                        args.Check("costKind", value => String(value) is "deploy" or "reinforce");
                    }
                    break;
                default:
                    if (ValidateExtendedOperation(operation.Type, args, scope, depth))
                        break;
                    Require(scope.Manual, $"{position}「{operation.Type}」未知，需设置 fallback: manual");
                    break;
            }
        }
    }

    private void ValidateBranch(Arguments args, string field, OperationScope scope, int depth,
        bool optional = false)
    {
        if (optional && !args.Has(field))
            return;
        var label = $"{args.Label}的 {field}";
        args.Check(field, value => value.ValueKind == JsonValueKind.Array);
        EffectOp[] operations;
        try
        {
            operations = args[field].Deserialize<EffectOp[]>(Database.Json)!;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"{label}的字段「{exception.Path}」类型无效", exception);
        }
        ValidateOperations(operations, label, scope, depth + 1);
    }

    private static bool MarkerId(string? id) => Text(id) && id != "power"
        && (!id!.StartsWith("power.", StringComparison.Ordinal)
            || id is "power.damage" or "power.surge" or "power.block" or "power.evade");

    private static void ValidateMarkerHolder(Arguments args, string target, string card, TargetSpec? inherited = null)
    {
        if (args.Has(card))
        {
            Require(!args.Has(target), $"{args.Label}只能指定「{target}」或「{card}」之一");
            args.String(card);
        }
        else
            args.Target(target, inherited);
    }

    private static bool PowerMarkerId(JsonElement value) => String(value) is { } id && InstanceMarkers.IsPower(id);

    private bool Die(JsonElement value) => String(value) is { } id && dice.ContainsKey(id);

    private static void ValidateChoiceOptions(Arguments args)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        args.Check("source", value => ArrayOf(value, option =>
        {
            if (String(option) is { } id)
                return Text(id) && ids.Add(id);
            if (option.ValueKind != JsonValueKind.Object
                || !option.TryGetProperty("id", out var rawId) || String(rawId) is not { } optionId
                || !Text(optionId) || !ids.Add(optionId)
                || !option.TryGetProperty("label", out var label) || !Text(String(label)))
                return false;
            if (option.TryGetProperty("condition", out var condition))
                ValidateCondition(ReadObject<ConditionExpr>(condition, args.Label + "的选项条件"),
                    args.Label + "的选项条件", 0);
            return true;
        }));
    }

    private bool ValidAttackModifierOptions(JsonElement value)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        return ArrayOf(value, option => option.ValueKind == JsonValueKind.Object
            && option.TryGetProperty("id", out var id) && Text(String(id)) && ids.Add(String(id)!)
            && option.TryGetProperty("label", out var label) && Text(String(label))
            && (!option.TryGetProperty("reach", out var reach) || Integer(reach, 1))
            && (!option.TryGetProperty("damage", out var damage) || Integer(damage, int.MinValue))
            && (!option.TryGetProperty("recoverStrain", out var strain) || Integer(strain, 0))
            && (!option.TryGetProperty("cleave", out var cleave) || Integer(cleave, 0))
            && (!option.TryGetProperty("pierce", out var pierce) || Integer(pierce, 0))
            && (!option.TryGetProperty("conditionId", out var condition)
                || String(condition) is { } conditionId && conditions.Contains(conditionId))
            && (!option.TryGetProperty("ability", out var ability)
                || ReadObject<SurgeDef>(ability, "攻击修正的电能力") is { Cost: > 0 } surge && ValidSurges([surge], conditions))
            && (option.TryGetProperty("ability", out _) || option.TryGetProperty("reach", out _) || option.TryGetProperty("damage", out _)
                || option.TryGetProperty("recoverStrain", out _) || option.TryGetProperty("cleave", out _)
                || option.TryGetProperty("pierce", out _) || option.TryGetProperty("conditionId", out _)));
    }

    private static bool ArrayOf(JsonElement value, Func<JsonElement, bool> valid, int maximum = 32) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0
        && value.GetArrayLength() <= maximum && value.EnumerateArray().All(valid);

    private static bool RollIcon(string? icon) => icon is "accuracy" or "damage" or "surge" or "block" or "evade" or "dodge";

    private static bool Cell(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Count() == 2
        && value.TryGetProperty("x", out var x) && Integer(x, 0) && x.GetInt32() < 256
        && value.TryGetProperty("y", out var y) && Integer(y, 0) && y.GetInt32() < 256;

    private void ValidateInsertedAttackModifiers(Arguments args) =>
        args.Check("attackModifiers", value => value.ValueKind == JsonValueKind.Object
            && value.EnumerateObject().All(field => field.Name switch
            {
                "accuracy" or "pierce" or "surge" or "blast" => Integer(field.Value, 0),
                "damage" => Integer(field.Value, int.MinValue),
                "fixedAccuracy" => Integer(field.Value, 1),
                "figureSightRegionId" => Text(String(field.Value)),
                "removeAttackDie" or "clearDefenseDice" or "suppressAbilities" or "suppressAttackerAbilities" or "ignoreFigureBlockers" =>
                    field.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "attackDice" => ArrayOf(field.Value, die => String(die) is { } id && Text(id)
                    && dice.GetValueOrDefault(id)?.Pool == "attack"),
                "defenseDice" => ArrayOf(field.Value, die => Text(String(die)) && defenseDice.Contains(String(die)!)),
                "surges" => ArrayOf(field.Value, surge => ValidSurges(
                    [ReadObject<SurgeDef>(surge, args.Label + "的电能力")], conditions)),
                _ => false
            }),
            optional: true);

    private sealed class Arguments(Dictionary<string, JsonElement> fields, string label)
    {
        public string Label => label;
        public JsonElement this[string key] => fields.GetValueOrDefault(key);
        public bool Has(string key) => fields.ContainsKey(key);

        public void Check(string key, Func<JsonElement, bool> valid, bool optional = false) =>
            Require(optional && !Has(key) || valid(this[key]), $"{label}的参数「{key}」缺失或无效");

        public void String(string key, bool optional = false) =>
            Check(key, value => Text(EffectValidation.String(value)), optional);

        // 引用只读取运行时上下文。动态值的数量范围由执行器在取值后检查。
        public void Value(string key, int minimum, bool optional = false) =>
            Check(key, value => IsNumberValue(value, minimum), optional);

        public static bool IsNumberValue(JsonElement value, int minimum) =>
            Integer(value, minimum) || value.ValueKind == JsonValueKind.Object && NumberExpression(value, 0);

        private static bool NumberExpression(JsonElement value, int depth)
        {
            if (depth > 16)
                return false;
            if (value.ValueKind != JsonValueKind.Object)
                return Integer(value, int.MinValue);

            if (value.TryGetProperty("ref", out var reference))
                return Text(EffectValidation.String(reference))
                    && (value.EnumerateObject().Count() == 1 || value.EnumerateObject().Count() == 2
                        && value.TryGetProperty("multiplier", out var multiplier) && Integer(multiplier, int.MinValue));

            if (value.EnumerateObject().Count() != 1)
                return false;
            if (value.TryGetProperty("min", out var minimum))
                return minimum.ValueKind == JsonValueKind.Array && minimum.GetArrayLength() is >= 1 and <= 16
                    && minimum.EnumerateArray().All(item => NumberExpression(item, depth + 1));
            if (value.TryGetProperty("sum", out var sum))
                return sum.ValueKind == JsonValueKind.Array && sum.GetArrayLength() is >= 1 and <= 16
                    && sum.EnumerateArray().All(item => NumberExpression(item, depth + 1));
            if (value.TryGetProperty("subtract", out var subtract))
                return subtract.ValueKind == JsonValueKind.Array && subtract.GetArrayLength() == 2
                    && subtract.EnumerateArray().All(item => NumberExpression(item, depth + 1));
            return false;
        }

        public void Target(string key, TargetSpec? inherited = null, bool optional = false, bool each = false)
        {
            if (!Has(key) && (inherited is not null || optional))
                return;
            var field = $"{label}的参数「{key}」";
            var target = ReadObject<TargetSpec>(this[key], field);
            ValidateTarget(target, field);
            Require(each || target.Kind != "all", $"{field}要选出目标，kind 不能用 all");
        }
    }
}
