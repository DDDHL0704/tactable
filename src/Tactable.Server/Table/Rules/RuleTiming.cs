namespace Tactable.Server.Table.Rules;

internal static class RuleTiming
{
    public const string SkirmishBeforeZones = "skirmish.beforeZones";
    public const string SkirmishBeforeDeployment = "skirmish.beforeDeployment";
    public const string SkirmishGroupDeployed = "skirmish.groupDeployed";
    public const string SkirmishSetupComplete = "skirmish.setupComplete";
    public const string RoundStart = "round.start";
    public const string ActivationTurn = "activation.turn";
    public const string ActivationBeforeStart = "activation.beforeStart";
    public const string ActivationStart = "activation.start";
    public const string AfterAction = "action.after";
    public const string AttackDeclare = "attack.declare";
    public const string AttackRoll = "attack.roll";
    public const string AttackAfter = "attack.after";
    public const string FigureDefeated = "figure.defeated";
    public const string ActivationEnd = "activation.end";
    public const string ActivationGroupEnd = "activation.groupEnd";
    public const string RoundBeforeStatus = "round.beforeStatus";
    public const string ResourceBeforeIncrease = "resource.beforeIncrease";
    public const string RoundStatus = "round.status";
    public const string RoundEnd = "round.end";
    public const string MissionEnd = "mission.end";
    public const string CampaignSettle = "campaign.settle";

    public const string VisibilityCheck = "visibility.check";
    public const string AttackTargetCheck = "attack.targetCheck";
    public const string AttackTargeting = "attack.targeting";
    public const string AttackReplaceTarget = "attack.replaceTarget";
    public const string AttackBeforeDeclare = "attack.beforeDeclare";
    public const string AttackBeforePowerMarker = "attack.beforePowerMarker";
    public const string AttackPowerMarker = "attack.powerMarker";
    public const string AttackDicePool = "attack.dicePool";
    public const string AttackBeforeModifiers = "attack.beforeModifiers";
    public const string AttackBeforeSurges = "attack.beforeSurges";
    public const string AttackSurgeSpend = "attack.surgeSpend";
    public const string AttackSurgeResolve = "attack.surgeResolve";
    public const string AttackSurgeAfter = "attack.surgeAfter";
    public const string AttackResolve = "attack.resolve";
    public const string AttackDamage = "attack.damage";
    public const string DefenseResolve = "defense.resolve";
    public const string FigureDefeatCheck = "figure.defeatCheck";
    public const string DamageRecoverCheck = "damage.recoverCheck";
    public const string FigureBeforeDefeat = "figure.beforeDefeat";
    public const string FigureBeforeWound = "figure.beforeWound";
    public const string InteractCheck = "interact.check";
    public const string ControlCheck = "control.check";
    public const string InteractBefore = "interact.before";
    public const string InteractAfter = "interact.after";
    public const string BeforeSupplyDraw = "interact.beforeSupplyDraw";
    public const string SupplyDraw = "interact.supplyDraw";
    public const string TestBeforeRoll = "test.beforeRoll";
    public const string TestRoll = "test.roll";
    public const string DiceReroll = "dice.reroll";
    public const string DiceRoll = "dice.roll";
    public const string TestResolve = "test.resolve";
    public const string MoveAction = "move.action";
    public const string RestAfter = "rest.after";
    public const string MissionStart = "mission.start";
    public const string MissionOpenDeployment = "mission.openDeployment";
    public const string MissionEvent = "mission.event";
    public const string EffectActivate = "effect.activate";
    public const string SpecialAfter = "special.after";
    public const string EffectAfter = "effect.after";
    public const string DeployCost = "deploy.cost";
    public const string DeployAfter = "deploy.after";
    public const string GroupAttached = "group.attached";
    public const string DeployWindowClosed = "deploy.windowClosed";
    public const string CardDraw = "card.draw";
    public const string CardDiscard = "card.discard";
    public const string CommandCardPlay = "card.commandPlay";
    public const string FigureBeforeLeaveSpace = "figure.beforeLeaveSpace";
    public const string FigureLeaveSpace = "figure.leaveSpace";
    public const string FigureEnterSpace = "figure.enterSpace";
    public const string FigureBeforeDisplacement = "figure.beforeDisplacement";
    public const string ConditionApplyCheck = "condition.applyCheck";
    public const string ConditionApplied = "condition.applied";
    public const string ConditionDiscarded = "condition.discarded";
    public const string FigureStrainSuffered = "figure.strainSuffered";
    public const string FigureDamageSuffered = "figure.damageSuffered";
    public const string FigureMarkerDiscarded = "figure.markerDiscarded";
    public const string TokenDestroyed = "token.destroyed";

    private static readonly HashSet<string> Names = [
        SkirmishBeforeZones, SkirmishBeforeDeployment, SkirmishGroupDeployed, SkirmishSetupComplete, RoundStart, ActivationTurn, ActivationBeforeStart, ActivationStart, AfterAction, AttackDeclare, AttackRoll, AttackAfter,
        FigureDefeated, ActivationEnd, ActivationGroupEnd, RoundBeforeStatus, ResourceBeforeIncrease, RoundStatus, RoundEnd, MissionEnd, CampaignSettle,
        VisibilityCheck, AttackTargetCheck, AttackTargeting, AttackReplaceTarget, AttackBeforeDeclare, AttackBeforePowerMarker, AttackPowerMarker, AttackDicePool, AttackBeforeModifiers, AttackBeforeSurges, AttackSurgeSpend, AttackSurgeResolve, AttackSurgeAfter, AttackResolve, AttackDamage,
        DefenseResolve, FigureDefeatCheck, DamageRecoverCheck, FigureBeforeDefeat, FigureBeforeWound, InteractCheck, ControlCheck, InteractBefore, InteractAfter, BeforeSupplyDraw, SupplyDraw, TestBeforeRoll, TestRoll, TestResolve, DiceRoll, DiceReroll, MoveAction, RestAfter, MissionStart, MissionOpenDeployment, MissionEvent, EffectActivate,
        EffectAfter, SpecialAfter, DeployCost, DeployAfter, GroupAttached, DeployWindowClosed, CardDraw, CardDiscard, CommandCardPlay,
        FigureBeforeLeaveSpace, FigureLeaveSpace, FigureEnterSpace, FigureBeforeDisplacement, ConditionApplyCheck, ConditionApplied, ConditionDiscarded, FigureStrainSuffered, FigureDamageSuffered, FigureMarkerDiscarded,
        TokenDestroyed];

    public static bool IsInteractionResponse(string timing) => timing is InteractBefore or BeforeSupplyDraw or SupplyDraw;

    public static bool IsResourceResponse(string timing) => timing is RoundBeforeStatus or ResourceBeforeIncrease;

    public static bool IsDefeatReplacement(string timing) => timing is FigureBeforeDefeat or FigureBeforeWound;

    public static bool IsAttackWindow(string? timing) =>
        timing?.StartsWith("attack.", StringComparison.Ordinal) == true || timing == DefenseResolve;

    public static bool IsKnown(string timing) => Names.Contains(timing);
}
