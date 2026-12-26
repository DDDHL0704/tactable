using System.Text.Json;
using Tactable.Server.Table.Rules;
using static Tactable.Server.Content.PackageValidation;

namespace Tactable.Server.Content;

internal sealed partial class EffectValidation
{
    private static bool IsActionKind(string? kind) => kind is "move" or "attack" or "interact" or "rest" or "special";

    private static bool EmptyArray(JsonElement value) => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0;

    private bool ValidateExtendedOperation(string type, Arguments args, OperationScope scope, int depth)
    {
        switch (type)
        {
            case "modifyThreatLevel":
                args.Value("delta", int.MinValue);
                var threatDuration = ReadObject<DurationSpec>(args["duration"], args.Label + "的 duration");
                Require(threatDuration.Amount is null && (threatDuration.Type is "round" or "task"),
                    $"{args.Label}的 duration 只能填轮次或任务");
                break;
            case "resolveAbility":
                args.Check("effectId", value => String(value) is { } id && effectIds.Contains(id));
                var referenced = effects.FirstOrDefault(effect => effect.Id == String(args["effectId"]));
                if (args.Has("times"))
                    args.Check("times", value => Integer(value, 1) && value.GetInt32() <= 8);
                args.Check("perActivation", value => Integer(value, 1), optional: true);
                if (args.Has("perActivation"))
                    Require(referenced?.Source.Kind == "unit",
                        $"{args.Label}的 perActivation 只能覆盖单位效果");
                if (args.Has("range"))
                    args.Check("range", value => Integer(value, 0) && (args.Has("target") || referenced?.Target is not null));
                if (args.Has("target"))
                    ValidateTarget(ReadObject<TargetSpec>(args["target"], args.Label + "的 target"), args.Label + "的 target");
                break;
            case "modifyStat":
                args.Check("stat", value => String(value) is "health" or "speed" or "strain" or "powerLimit" or "accuracy");
                var raisesPowerLimit = String(args["stat"]) == "powerLimit";
                args.Value("delta", raisesPowerLimit ? 1 : int.MinValue);
                args.Target("target", scope.Target);
                var duration = ReadObject<DurationSpec>(args["duration"], args.Label + "的 duration");
                if (raisesPowerLimit)
                    Require(duration.Type == "task", $"{args.Label}的强化标记上限只能在任务期间提高");
                Require(duration.Amount is null && (duration.Type is "attack" or "activation" or "round" or "task"
                    || duration.Type == "attachment" && scope.GroupAttachment == "attached"
                        && OnlyAt(scope.Timing, RuleTiming.GroupAttached)),
                    $"{args.Label}的 duration 可填攻击、激活、轮次、任务，或在附上时填 attachment");
                break;
            case "ignoreMovementCost":
            case "grantMobile":
                if (type == "ignoreMovementCost")
                    args.Check("cost", value => String(value) is "difficultTerrain" or "hostileFigure");
                if (type == "grantMobile" && args.Has("groupRef"))
                {
                    args.String("groupRef");
                    Require(!args.Has("target"), $"{args.Label}的 groupRef 和 target 只能填一项");
                }
                else
                    args.Target("target", scope.Target);
                var movementDuration = ReadObject<DurationSpec>(args["duration"], args.Label + "的 duration");
                Require(movementDuration.Amount is null && (movementDuration.Type is "attack" or "activation" or "round" or "task"
                    || movementDuration.Type == "attachment" && scope.GroupAttachment == "attached"
                        && OnlyAt(scope.Timing, RuleTiming.GroupAttached)),
                    $"{args.Label}的 duration 可填攻击、激活、轮次、任务，或在附上时填 attachment");
                break;
            case "limitActivationActions":
                Require(OnlyAt(scope.Timing, RuleTiming.ActivationStart), $"{args.Label}只用于 activation.start");
                args.Check("actions", value => Integer(value, 0) && value.GetInt32() <= 3);
                break;
            case "setActivationActionAvailability":
                args.Target("target", scope.Target);
                args.Check("actions", value => ArrayOf(value, item => IsActionKind(String(item))));
                args.Check("available", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False);
                break;
            case "setActivationLimits":
            case "incapacitate":
                args.Target("target", scope.Target);
                args.Check("actions", value => Integer(value, 1) && value.GetInt32() <= (type == "incapacitate" ? 1 : 3),
                    optional: true);
                args.Check("allowedKinds", value => EmptyArray(value)
                    || ArrayOf(value, item => IsActionKind(String(item))), optional: true);
                args.Check("limits", value => value.ValueKind == JsonValueKind.Object &&
                    value.EnumerateObject().All(item => IsActionKind(item.Name) && Integer(item.Value, 0)), optional: true);
                args.Check("preventPush", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                args.Check("movementPointsOnlyDuringActivation", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                args.Check("movementPointsOnlyFromMove", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                args.Check("priorityWhileDefeatDeferred", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                // 空名单明确禁止花行动发动效果，写错编号不能静默变成禁用。
                args.Check("allowedEffects", value => EmptyArray(value)
                    || ArrayOf(value, item => String(item) is { } id && effectIds.Contains(id)), optional: true);
                break;
            case "allowMultipleAttacks":
                args.Target("target", scope.Target);
                args.Check("minDamage", value => Integer(value, 1), optional: true);
                break;
            case "replaceDefeat":
                Require(scope.ReplaceDefeat, $"{args.Label}只能用于 figure.beforeDefeat 的替代效果，且不能重复替代");
                ValidateBranch(args, "operations",
                    scope with { Target = new("context") { Selector = "defeat.figure" }, ReplaceDefeat = false }, depth);
                break;
            case "chooseTargets":
                args.Target("target");
                args.Check("maxCount", value => Integer(value, 1) && value.GetInt32() <= 256
                    || String(value) == "printedAttackDice" && OnlyAt(scope.Timing, RuleTiming.AttackAfter));
                args.String("storeAs");
                args.String("prompt");
                break;
            case "forEachTarget":
                args.Target("target", scope.Target, each: true);
                args.Check("order", value => Direction(value) || String(value) == "selection" && args.Has("target")
                    && args["target"].ValueKind == JsonValueKind.Object
                    && args["target"].TryGetProperty("kind", out var kind) && String(kind) == "context", optional: true);
                args.Check("limit", value => Integer(value, 1) && value.GetInt32() <= 256);
                ValidateBranch(args, "operations",
                    scope with { Target = new("context") { Selector = "iteration.target" } }, depth);
                break;
            case "returnCard":
                args.String("card");
                args.Check("position", value => String(value) is "original" or "top" or "bottom", optional: true);
                break;
            case "placeGroupNearDeployment":
                args.String("groupRef");
                break;
            case "redeployDefeatedFigure":
                Require(OnlyAt(scope.Timing, RuleTiming.FigureDefeated),
                    $"{args.Label}只能用于 figure.defeated");
                break;
            case "deploy":
                args.String("groupRef");
                args.String("regionId", optional: true);
                break;
            case "reserveDeploymentGroup":
                args.String("groupRef");
                break;
            case "addOpenDeploymentGroup":
                Require(OnlyAt(scope.Timing, RuleTiming.MissionStart, RuleTiming.RoundStart,
                    RuleTiming.RoundEnd, RuleTiming.ActivationEnd),
                    $"{args.Label}只能用于任务开场、轮初、轮末或激活结束");
                args.String("prompt");
                args.Check("unitDefIds", value => ArrayOf(value,
                    id => units.Any(unit => unit.Id == String(id) && unit.Side == "p1"), maximum: units.Length)
                    && ValidStrings(value.EnumerateArray().Select(id => String(id)!).ToArray()));
                args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                args.Check("maxCopies", value => Integer(value, 1), optional: true);
                args.Check("firstDeployDiscount", value => Integer(value, 0), optional: true);
                args.Check("shareFirstDeployDiscount", value => value.ValueKind == JsonValueKind.False
                    || value.ValueKind == JsonValueKind.True && Integer(args["firstDeployDiscount"], 1), optional: true);
                break;
            case "addEarnedVillainOpenGroup":
                Require(OnlyAt(scope.Timing, RuleTiming.MissionOpenDeployment),
                    $"{args.Label}只能用于 mission.openDeployment");
                args.String("prompt");
                args.Check("factions", value => ArrayOf(value,
                    faction => units.Any(unit => unit.Faction == String(faction)), maximum: units.Length)
                    && ValidStrings(value.EnumerateArray().Select(String).ToArray()!), optional: true);
                break;
            case "deployTemporaryUnit":
                Require(OnlyAt(scope.Timing, RuleTiming.RoundStart, RuleTiming.RoundEnd),
                    $"{args.Label}只能用于轮初或轮末");
                args.Check("unitDefId", value => String(value) is { } id && units.Any(unit =>
                    unit.Id == id && unit.Side == "p1" && unit.Figures == 1 && unit.Mode is null or "campaign"));
                if (args.Has("linkTo"))
                {
                    args.Target("linkTo");
                    Require(ReadObject<TargetSpec>(args["linkTo"], args.Label).ObjectKind is "figure" or "hero",
                        $"{args.Label}只能关联棋子");
                    args.String("prompt");
                }
                args.Check("attackRestriction", value => String(value) == "noneAllowed"
                    || String(value) == "linkedFigureOnly" && args.Has("linkTo"), optional: true);
                break;
            case "deployOpenGroupFree":
                Require(OnlyAt(scope.Timing, RuleTiming.RoundStatus, RuleTiming.RoundEnd,
                    RuleTiming.ActivationEnd, RuleTiming.ActivationBeforeStart),
                    $"{args.Label}只能用于状态阶段、轮末、整组激活前或激活结束");
                args.String("prompt");
                args.Check("unitDefIds", value => ArrayOf(value,
                    id => units.Any(unit => unit.Id == String(id) && unit.Side == "p1"), maximum: units.Length)
                    && ValidStrings(value.EnumerateArray().Select(id => String(id)!).ToArray()));
                break;
            case "validateRoster":
                Require(scope.UnitTrigger && OnlyAt(scope.Timing, RuleTiming.SkirmishSetupComplete),
                    $"{args.Label}需要遭遇战开场完成时点的无费用单位触发效果");
                args.Check("faction", value => String(value) is { } faction
                    && units.Any(unit => unit.Faction == faction));
                args.Check("allowedFaction", value => String(value) is { } allowed
                    && allowed != String(args["faction"]) && units.Any(unit => unit.Faction == allowed), optional: true);
                args.Check("tags", value => ArrayOf(value, item => Text(String(item)))
                    && ValidStrings(value.EnumerateArray().Select(String).ToArray()!), optional: args.Has("allowedFaction"));
                args.Check("forbiddenPlayDecks", value => ArrayOf(value, item => String(item) is { } deck
                        && cards.Values.Any(card => card.Deck == deck))
                    && ValidStrings(value.EnumerateArray().Select(String).ToArray()!), optional: true);
                args.Check("maxGroups", value => Integer(value, 0));
                break;
            case "reserveDeploymentBatches":
            case "reserveDeploymentGroups":
            case "selectOpenDeploymentGroups":
                Require(OnlyAt(scope.Timing, RuleTiming.MissionStart),
                    $"{args.Label}只能用于任务开场");
                args.String("prompt");
                args.Check("unitDefIds", value => ArrayOf(value,
                    id => units.Any(unit => unit.Id == String(id) && unit.Side == "p1"), maximum: units.Length)
                    && ValidStrings(value.EnumerateArray().Select(id => String(id)!).ToArray()));
                if (type == "selectOpenDeploymentGroups")
                {
                    args.Check("count", value => Integer(value, 1)
                        && value.GetInt32() <= args["unitDefIds"].GetArrayLength());
                    args.Check("sharedSlotUnitDefIds", value => ArrayOf(value,
                        id => args["unitDefIds"].EnumerateArray().Any(candidate => String(candidate) == String(id))
                            && units.Any(unit => unit.Id == String(id) && !unit.Unique), maximum: units.Length)
                        && value.GetArrayLength() > 0
                        && ValidStrings(value.EnumerateArray().Select(id => String(id)!).ToArray()), optional: true);
                    args.Check("maxCopies", value => args.Has("sharedSlotUnitDefIds") && Integer(value, 1), optional: true);
                    args.Check("maxCopiesByUnitDefId", value => value.ValueKind == JsonValueKind.Object
                        && args.Has("sharedSlotUnitDefIds")
                        && ValidStrings(value.EnumerateObject().Select(item => item.Name).ToArray())
                        && value.EnumerateObject().All(item => Integer(item.Value, 1)
                            && args["sharedSlotUnitDefIds"].EnumerateArray().Any(id => String(id) == item.Name)),
                        optional: true);
                    break;
                }
                if (type == "reserveDeploymentBatches")
                {
                    args.Check("reservationIds", value => ArrayOf(value, item => Text(String(item)))
                        && value.GetArrayLength() > 1
                        && ValidStrings(value.EnumerateArray().Select(String).ToArray()!));
                    args.Check("maxCopiesByUnitDefId", value => value.ValueKind == JsonValueKind.Object
                        && ValidStrings(value.EnumerateObject().Select(item => item.Name).ToArray())
                        && value.EnumerateObject().All(item => Integer(item.Value, 1) && item.Value.GetInt32() <= 256
                            && args["unitDefIds"].EnumerateArray().Any(id => String(id) == item.Name)
                            && units.Any(unit => unit.Id == item.Name && !unit.Unique)), optional: true);
                    args.Check("minBatchCost", value => Integer(value, 1));
                    args.Check("maxBatchCost", value => Integer(value, args["minBatchCost"].GetInt32()));
                    args.Check("maxTotalCost", value => Integer(value, 1)
                        && value.GetInt32() >= (long)args["minBatchCost"].GetInt32()
                            * args["reservationIds"].GetArrayLength());
                }
                else
                {
                    args.String("reservationId");
                    args.Value("maxTotalCost", 0);
                }
                args.Check("noReinforce", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                args.Check("noRedeploy", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                break;
            case "openDeploymentWindow":
                args.Check("allowInactiveRegion", value => value.ValueKind == JsonValueKind.False
                    || value.ValueKind == JsonValueKind.True && args.Has("regionId"), optional: true);
                args.Check("strictRegion", value => value.ValueKind == JsonValueKind.False
                    || value.ValueKind == JsonValueKind.True && args.Has("regionId"), optional: true);
                args.Check("allowReinforcement", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                args.Check("exhaustGroups", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                args.Check("optionalDeployment", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                args.Value("maxTotalCost", 0, optional: true);
                args.Check("deploymentDiscount", value => value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty("amount", out var amount) && Integer(amount, 1)
                    && value.TryGetProperty("tagsAny", out var tags) && ArrayOf(tags, tag => Text(String(tag))),
                    optional: true);
                args.String("regionId", optional: true);
                args.Check("unitDefIds", value => ArrayOf(value,
                    item => String(item) is { } id && units.Any(unit => unit.Id == id)), optional: true);
                args.Check("excludeUnitDefIds", value => ArrayOf(value,
                    item => String(item) is { } id && units.Any(unit => unit.Id == id)), optional: true);
                args.Check("maxGroups", value => Integer(value, 1), optional: true);
                break;
            case "setDeploymentGroupRestrictions":
                var attachmentRestriction = OnlyAt(scope.Timing, RuleTiming.GroupAttached) && scope.GroupAttachment == "attached";
                Require(attachmentRestriction || OnlyAt(scope.Timing, RuleTiming.FigureDefeated, RuleTiming.MissionStart,
                    RuleTiming.MissionEvent, RuleTiming.RoundStart, RuleTiming.ActivationEnd),
                    $"{args.Label}只能用于附属、击败、任务开始、任务事件、轮开始或激活结束时点");
                if (args.Has("groupRef"))
                {
                    args.String("groupRef");
                    Require(!args.Has("target"), $"{args.Label}的 groupRef 和 target 只能填一项");
                }
                else
                    args.Target("target", scope.Target);
                args.Check("noReinforce", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    optional: true);
                args.Check("noRedeploy", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    optional: true);
                Require(args.Has("noReinforce") || args.Has("noRedeploy"),
                    $"{args.Label}至少需要 noReinforce 或 noRedeploy");
                var restrictionDuration = ReadObject<DurationSpec>(args["duration"], args.Label + "的 duration");
                Require(restrictionDuration.Amount is null && (attachmentRestriction
                    ? restrictionDuration.Type == "attachment" && String(args["groupRef"]) == "source.attachedGroup"
                    : restrictionDuration.Type is "round" or "task"),
                    $"{args.Label}在附属时限于所附组及附属期间，其他时点限于轮次或任务");
                break;
            case "showDeploymentRoster":
                Require(OnlyAt(scope.Timing, RuleTiming.SupplyDraw, RuleTiming.CardDraw),
                    $"{args.Label}只能用于抽牌或领取补给时点");
                break;
            case "revealOpenDeploymentGroups":
                Require(OnlyAt(scope.Timing, RuleTiming.MissionStart),
                    $"{args.Label}只能用于任务开始时点");
                break;
            case "setOpenDeploymentEligibility":
                Require(OnlyAt(scope.Timing, RuleTiming.MissionStart),
                    $"{args.Label}只能用于任务开始时点");
                args.Check("ignoreRosterExclusions", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    optional: true);
                args.Check("ignoreTags", value => ArrayOf(value, item => Text(String(item))), optional: true);
                args.Check("ignoreFactions", value => ArrayOf(value, item => Text(String(item)))
                    && ValidStrings(value.EnumerateArray().Select(String).ToArray()!), optional: true);
                Require(args.Has("ignoreRosterExclusions") || args.Has("ignoreTags") || args.Has("ignoreFactions"),
                    $"{args.Label}至少需要一种开放部署组资格豁免");
                break;
            case "createDeploymentGroup":
                args.Check("unitDefId", value => String(value) is { } id && units.Any(unit => unit.Id == id));
                args.Check("owner", value => String(value) is "p1" or "p2");
                args.String("label", optional: true);
                break;
            case "deployWithSurge":
                args.String("groupRef");
                args.Check("costKind", value => String(value) is "deploy" or "reinforce");
                args.Check("chooseDeploymentPoint", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    optional: true);
                Require(OnlyAt(scope.Timing, RuleTiming.AttackSurgeSpend, RuleTiming.AttackSurgeResolve),
                    $"{args.Label}只能用于攻击涌动窗口");
                break;
            case "deploySeatCompanion":
                Require(OnlyAt(scope.Timing, RuleTiming.MissionStart, RuleTiming.EffectActivate),
                    $"{args.Label}只能用于 mission.start 或 effect.activate");
                args.Check("unitDefId", value => String(value) is { } unitId
                    && units.Any(unit => unit.Id == unitId && unit.Figures == 1));
                break;
            case "placeSharedCompanion":
            case "deployCompanion":
                var atPoint = type == "placeSharedCompanion";
                if (atPoint)
                    Require(OnlyAt(scope.Timing, RuleTiming.MissionEvent), $"{args.Label}只能用于 mission.event");
                else
                {
                    args.Target("owner", scope.Target);
                    args.Check("placement", value => String(value) is "adjacent" or "heroSpace", optional: true);
                }
                args.Check("unitDefId", value => String(value) is { } unitId
                    && units.Any(unit => unit.Id == unitId && unit.Figures == 1
                        && (!atPoint || unit.Size is { W: 1, H: 1 })));
                args.Check("sharedActivationWith", value => value.ValueKind == JsonValueKind.Array
                    && value.GetArrayLength() > 0 && value.EnumerateArray().All(item =>
                        String(item) is { } id && units.Any(unit => unit.Id == id)), optional: !atPoint);
                break;
            case "claimInitiative":
                args.Check("first", value => String(value) == "user", optional: true);
                goto case "waitForReadyLead";
            case "waitForReadyLead":
                Require(OnlyAt(scope.Timing, RuleTiming.CommandCardPlay, RuleTiming.RoundStart),
                    $"{args.Label}只能用于 card.commandPlay 或 round.start");
                break;
            case "setRoundInitiative":
                args.Check("seat", value => String(value) is "p1" or "p2");
                break;
            case "passActivationTurn":
                Require(OnlyAt(scope.Timing, RuleTiming.ActivationTurn), $"{args.Label}只能用于 activation.turn");
                break;
            case "chooseNextActivationGroup":
                Require(OnlyAt(scope.Timing, RuleTiming.ActivationStart, RuleTiming.ActivationGroupEnd),
                    $"{args.Label}只能用于 activation.start 或 activation.groupEnd");
                args.String("prompt");
                break;
            case "setNextActivationGroup":
                args.Target("target", scope.Target);
                break;
            case "prioritizeNextActivation":
                args.String("groupRef");
                break;
            case "setRegularActivation":
                args.String("groupRef");
                args.Check("enabled", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False);
                break;
            case "setGroupController":
                args.String("groupRef");
                args.Check("seat", value => String(value) is "p1" or "p2");
                break;
            case "replaceActivation":
                args.String("from");
                args.String("groupRef", optional: true);
                break;
            case "exhaustGroup":
            case "returnGroup":
                args.String("groupRef");
                break;
            case "readyGroup":
                if (args.Has("groupRef"))
                {
                    Require(!args.Has("target"), $"{args.Label}只能填写 groupRef 或 target");
                    args.String("groupRef");
                    break;
                }
                args.Target("target", scope.Target);
                var readyGroupTarget = args.Has("target")
                    ? ReadObject<TargetSpec>(args["target"], $"{args.Label}的参数「target」")
                    : scope.Target;
                Require(readyGroupTarget is { ObjectKind: "deploymentGroup", DeploymentState: "used" or "spent" }
                        or { ObjectKind: "figure", DeploymentState: null },
                    $"{args.Label}的 target 必须选择在场棋子或 deploymentGroup 的 used 或 spent 候选");
                break;
            case "insertGroupActivation":
                Require(OnlyAt(scope.Timing, RuleTiming.RoundStart, RuleTiming.ActivationGroupEnd),
                    $"{args.Label}只能用于 round.start 或 activation.groupEnd");
                args.Target("target", scope.Target);
                var activationTarget = args.Has("target")
                    ? ReadObject<TargetSpec>(args["target"], $"{args.Label}的 target") : scope.Target;
                Require(activationTarget is { ObjectKind: "deploymentGroup", DeploymentState: null or "ready" },
                    $"{args.Label}的 target 必须选择 deploymentGroup 的 ready 候选");
                args.Value("maxCost", 0, optional: true);
                if (args.Has("maxCombinedCost") || args.Has("samePrintedName"))
                    Require(OnlyAt(scope.Timing, RuleTiming.ActivationGroupEnd), $"{args.Label}的两组费用和同名限制仅用于整组激活结束");
                args.Check("maxCombinedCost", value => Integer(value, 0), optional: true);
                args.Check("samePrintedName", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                args.Check("unitIds", value => ArrayOf(value, item => String(item) is { } id && units.Any(unit => unit.Id == id)),
                    optional: true);
                args.Check("tagsAny", value => ArrayOf(value, item => Text(String(item))), optional: true);
                args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                args.String("oncePerRoundKey", optional: true);
                args.String("suppressGroupKey", optional: true);
                if (args.Has("storeAs"))
                {
                    Require(OnlyAt(scope.Timing, RuleTiming.RoundStart), $"{args.Label}的 storeAs 只能用于 round.start");
                    args.String("storeAs");
                }
                break;
            case "insertCompanionActivation":
                Require(OnlyAt(scope.Timing, RuleTiming.ActivationStart, RuleTiming.ActivationEnd, RuleTiming.ActivationGroupEnd),
                    $"{args.Label}只能用于 activation.start、activation.end 或 activation.groupEnd");
                args.Check("hostScope",
                    value => String(value) is "owner" or "otherFriendly" or "friendly", optional: true);
                args.Check("unitDefId", value => String(value) is { } id
                    && units.Any(unit => unit.Id == id && unit.Figures == 1), optional: true);
                args.Check("oncePerHostActivation",
                    value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
                break;
            case "extraActivation":
                args.Check("action", value => String(value) is "grant" or "transfer");
                args.Target("target", scope.Target);
                if (String(args["action"]) == "transfer")
                    args.Target("from");
                else
                    Require(!args.Has("from"), $"{args.Label}增加标记时不填写 from");
                break;
            case "missionRoute":
                Require(scope.MissionRoute, $"{args.Label}只能用于 mission.end 或 campaign.settle");
                ValidateMissionRoute(args);
                break;
            default:
                return ValidateSkirmishOperation(type, args, scope, depth)
                    || ValidateTokenSideOperation(type, args, scope, depth)
                    || ValidateGroupMarkOperation(type, args, scope)
                    || ValidateTokenMoveOperation(type, args, scope)
                    || ValidateMissionUnitOperation(type, args, scope);
        }
        return true;
    }

    private void ValidateMissionRoute(Arguments args)
    {
        var bookId = String(args["storybookId"]);
        if (bookId is null || !storybooks.TryGetValue(bookId, out var book))
            throw new InvalidDataException($"{args.Label}的参数「storybookId」必须引用包内的故事书");
        Require(args.Has("next") || args.Has("forced"), $"{args.Label}需要 next 或 forced");
        args.Check("next", value => String(value) is { } id && book.Flow?.Steps.Any(step => step.Id == id) == true,
            optional: true);
        args.Check("forced", value => ArrayOf(value, item => String(item) is { } id
            && book.Missions.Any(mission => mission.Id == id && mission.Kind == "forced"))
            && value.EnumerateArray().Select(String).Distinct(StringComparer.Ordinal).Count() == value.GetArrayLength(),
            optional: true);
    }
}
