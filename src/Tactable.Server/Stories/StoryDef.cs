using System.Text.Json;
using System.Text.Json.Serialization;
using Tactable.Server.Content;

namespace Tactable.Server.Stories;

public sealed record StoryText(string Text, string? TextZh);
public sealed record StorySides(StorySide P1, StorySide P2);
public sealed record StorySide(string Name, string? NameZh, string? Color, string? Emblem, string? Background);
public sealed record StoryOpening(StoryText Text, Reward[]? Rewards);
public sealed record StoryMission(string Id, string ScenarioId, string Kind)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CardDefId { get; init; }
}
public sealed record Storybook(
    string Id, string Name, string? NameZh, StoryText Intro, StorySides Sides,
    string? Background, StoryMission[] Missions, StoryFlow? Flow, StoryOpening? Opening)
{
    private readonly string? source;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Source
    {
        get => source;
        init => source = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryFlow? Flow { get; init; } = Flow;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryOpening? Opening { get; init; } = Opening;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryPreparation? Preparation { get; init; }

    internal IEnumerable<Reward> ConfiguredRewards(PackageDef package)
    {
        var scenarios = package.Scenarios.Where(scenario => Missions.Any(mission => mission.ScenarioId == scenario.Id));
        return (Opening?.Rewards ?? [])
            .Concat(Flow!.Steps.SelectMany(step => step.ByResult?.Values.SelectMany(route => route.Rewards ?? []) ?? []))
            .Concat(scenarios.SelectMany(scenario => (scenario.Script!.Rewards ?? [])
                .Concat(scenario.Script.Results.SelectMany(result => result.Rewards ?? []))));
    }
}
public sealed record StoryFlow(string Start, StoryStep[] Steps);
public sealed record StoryStep(
    string Id, string Kind, string? MissionId, string[]? MissionIds, string? ChooseBy, int? ThreatLevel,
    StoryText? After, string? Next, Dictionary<string, StoryRoute>? ByResult,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SkipTo = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PreparationAfter? PreparationAfter { get; init; }

    // 进入节点时先定下本节点或紧随其后的剧情分支。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReserveStepId { get; init; }

    // 跳过这个节点时才读的一段剧情。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryText? SkipStory { get; init; }
}
public sealed record StoryRoute(string? Next, string[]? Forced, StoryText? Epilogue, Reward[]? Rewards, string? CampaignWinner);

public sealed record Objective(string Id, string Seat, string? Audience, string Text, string? TextZh)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ProgressKinds { get; init; }

    // 只描述这版目标已明示的数量，不参与任务结算。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryCondition[]? PublicCounts { get; init; }

    // 随当前目标一起替换。关联只用于页面提示，不授予互动资格。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? InteractionIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? DoorIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? TokenRefs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectiveFinish[]? Finishes { get; init; }
}

public sealed record ObjectiveFinish(string InteractionId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Damage { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryCondition? When { get; init; }
}
public sealed record StoryOpeningAlly(string[]? RequiredUnitDefIds = null, bool UnusedOnly = false,
    bool LoanIfUnowned = false, bool Disabled = false, bool SplitCost = false, string? StorybookId = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SplitCostStorybookId { get; init; }

    internal StoryOpeningAlly? ForBook(string id)
    {
        if (StorybookId is not null && StorybookId != id)
            return null;
        // 同一场景可跨书使用，费用分期的范围可以比必带名单窄。
        return SplitCostStorybookId is null || SplitCostStorybookId == id ? this : this with { SplitCost = false };
    }
}

public sealed record MissionScript(
    StoryText Briefing, Objective[] Objectives, StoryRegion[]? Regions, StoryDoor[]? Doors, StorySetup? Setup,
    StoryEventDef[] Events, StoryResultDef[] Results, Reward[]? Rewards)
{
    // 仅在主持席的投影视图里补全场景标记。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryScriptToken[]? Tokens { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryOpeningAlly? OpeningAlly { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryMapStage[]? MapStages { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RestDamageRecoveryThroughRound { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryDamageRecoveryLimit? HeroDamageRecoveryLimit { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PassActivationSeat { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryRestCost? RestCost { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryInteraction[]? Interactions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryDoorPlacement? DoorPlacement { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? MobileDistanceEndpointRefs { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ObjectSightEndpointRefs { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, StoryCarrierStats>? CarrierStats { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryMovementLink[]? MovementLinks { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryRangedAttackLink[]? RangedAttackLinks { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StatusPlacementAnywhere { get; init; }

    // 攻击不受精度减值影响，本任务自己的效果除外。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IgnoreAccuracyPenalties { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? OptionalDeploymentMinHeroDistance { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool? ChooseOpeningHeroPlacement { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string[]>? RosterExclusions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? OpenDeploymentExcludedTags { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? OpenDeploymentExcludedFactions { get; init; }

    internal StoryMapStage? FindMapStage(string id, MapDef initialMap) => id == StoryMapStage.Initial
        ? new(id, initialMap, Regions, Doors)
        : MapStages?.FirstOrDefault(stage => stage.Id == id);
}
public sealed record StoryDamageRecoveryLimit(int ThroughRound, string[] CardDefIds);
public sealed record StoryMovementLink(string FromRef, string ToRef)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Seat { get; init; }
}
public sealed record StoryRangedAttackLink(string FromRegionId, string ToRegionId,
    string? AttackerRef, string? DefenderRef, int? Accuracy, bool Optional = false);
public sealed record StoryMapStage(string Id, MapDef Map, StoryRegion[]? Regions, StoryDoor[]? Doors)
{
    internal const string Initial = "initial";
}
public sealed record StoryRegion(string Id, string Name, string? NameZh, int[][] Cells, StoryDeployment? Deployment)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ControlTile { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PrivateName { get; init; }

    internal bool PrivateLocation => Deployment?.Seat == "p1" || PrivateName;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Hidden { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? MapImageIndices { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TokenDefId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? DeploymentUnitDefIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DeploymentExemptMobile { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PreventMovementExit { get; init; }

    // 列出的单位整个底座都不能进入区域外的格子。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ConfinedUnitDefIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int>? SpeedBonusBySeat { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int[][]>? VoluntaryMovementDirections { get; init; }
}
public sealed record StoryDeployment(string Seat, bool Active);
public sealed record StoryDoor(string Id, string[] EdgeIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NameZh = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement Attackable { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Locked { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? OpenSeats { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Health { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Damage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Incapacitated { get; init; }
}
public sealed record StoryDoorPlacement(string AfterEventId, string ReserveTrackerId, int EdgeCount, int StrainCost,
    JsonElement Health, int Block);

public sealed record StoryInteraction(string Id, StoryInteractionTarget Target, StoryInteractionFigure? Actor,
    StoryInteractionNearby? NoNearby, StoryInteractionCheck? Check)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PublicWhileHidden { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequiresHeldCards { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryCondition? When { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryInteractionFigure[]? Actors { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryInteractionFigure? NoAdjacent { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MovementPointCost { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FirstFreePerActivation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ActorRegionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepDoorClosed { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireSameSpace { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireAdjacent { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CarriedByActor { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CarryLimit { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OncePerActivation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; init; }
}
public sealed record StoryInteractionTarget(string Kind, string? Ref)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Refs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DefId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryInteractionFigure? Figure { get; init; }
}
public sealed record StoryInteractionFigure(string? Seat, string? GroupRef, string? UnitDefId, bool? Hero, bool? Wounded)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Small { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ReservationIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Carries { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? CarriesNoneOf { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryInteractionMarkerCount? MarkerCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Incapacitated { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Tags { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? TagsAny { get; init; }
}
public sealed record StoryInteractionMarkerCount(string MarkerId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Min,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Max);
public sealed record StoryInteractionNearby(int Distance, StoryInteractionFigure Figure);
public sealed record StoryInteractionCheck(string[]? Attributes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RequiredSuccesses)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement RequiredSuccessesDelta { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, StoryTokenCheck>? ByTokenDef { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CombineAttributes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reveal { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OncePassed { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OncePerTarget { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OncePerActivation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RetainSuccesses { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SharedProgress { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryCheckPenalty? Penalty { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryAdjacentModifier[]? TargetAdjacentModifiers { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryCheckThreatResponse? ThreatResponse { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryCheckStrainBonus? StrainBonus { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StrainReroll { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StrainRerollLimit { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DamagePerSuccess { get; init; }
}
public sealed record StoryTokenCheck(string Attribute, int RequiredSuccesses);
public sealed record StoryAdjacentModifier(StoryInteractionFigure Figure, int Delta)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IncludeSameSpace { get; init; }
}
public sealed record StoryCheckPenalty(int Distance, StoryInteractionFigure Figure, int Successes);
public sealed record StoryCheckThreatResponse(int Cost, int Penalty);
public sealed record StoryCheckStrainBonus(int Cost, int Successes);
public sealed record StoryRestCost(string TrackerId, int Amount);

public sealed record StoryObjectTarget(string Kind, string? Ref, string? DoorId);
public sealed record StoryCarrierStats(int SpeedBonus = 0, int BlockBonus = 0);
public sealed record StorySetup(
    StoryGroup[] Groups, int? OpenGroupCount, int? Round, StoryTracker[]? Trackers,
    StoryAction[]? Actions, StoryText? Instructions)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int, int>? RoundByHeroCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryCardCount? RoundCardCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BeforeHeroPlacementEventId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int BeforeHeroPlacementCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryFixedHeroPlacement[]? FixedHeroPlacements { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryOpeningSplit? OpeningSplit { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int>? SharedOpenSlotLimits { get; init; }
}
public sealed record StoryOpeningSplit(string[] RegionIds, bool IncludeAllies = false);
public sealed record StoryFixedHeroPlacement(string UnitDefId, int[] Cell);

public sealed record StoryGroup(string Ref, string UnitDefId, string Seat, bool Reserve, string? RegionId, int[][]? Cells)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RotateOnSetup { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ActivateAtRoundEnd { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NoReinforce { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NoRedeploy { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SetAsideOnDefeat { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryGroupStats? Stats { get; init; }
}
public sealed record StoryGroupStats
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreventExitAdjacentTo { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreventMoveAndAttackUntilEventId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SuppressedEffectIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement Health { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement HealthBonus { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement SpeedBonus { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int BlockBonus { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MoveThroughDoors { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowMassiveInterior { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool InteractionDamageOnly { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NoDamageRecovery { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowNeutralTargeting { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowNeutralDamage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NeutralAttackSeat { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ProtectedByHealthyHero { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StrainImmune { get; init; }
}
public sealed record StoryTracker(string Id, string Name, string? NameZh, string? Owner, int Value)
{
    // 只给剧本判断用，不发给玩家，变动也不公开。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Hidden { get; init; }
}
public sealed record StoryEventDef(
    string Id, string Name, string? NameZh, StoryCondition When, string? Repeat, string? Mode,
    string? Audience, StoryText? Story, StoryText? Hint, StoryAction[]? Actions)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryText? EarlyReveal { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryChoiceDef? Choice { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxUses { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ThreatCost { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ResourceCost { get; init; }
}
public sealed record StoryChoiceDef(string Seat, string[] Options)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Optional { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ExtraThreatCost { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RepeatResourceId { get; init; }
}
public sealed record StoryResultDef(string Id, StoryCondition When, string? Mode, string? Winner, StoryText Story, Reward[]? Rewards);

public sealed record StoryCondition(string Type)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InteractionId { get; init; }
    public StoryCondition[]? Conditions { get; init; }
    public StoryCondition? Condition { get; init; }
    public string? Timing { get; init; }
    public int[]? Rounds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RoundOffset { get; init; }
    public string? DoorId { get; init; }
    public string? State { get; init; }
    public int? Count { get; init; }
    public string[]? Refs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AdjacentToRefs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DefId { get; init; }
    public string? Reason { get; init; }
    public string? Seat { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Passed { get; init; }
    public int? MinCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GroupRef { get; init; }
    public FigureSelector? Selector { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryInteractionNearby? Nearby { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ByActor { get; init; }
    public string? RegionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Within { get; init; }
    public string? Id { get; init; }
    public string? Op { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryFigureCount? Left { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryFigureCount? Right { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement Value { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryObjectTarget? Target { get; init; }
    internal int? Number => Value.ValueKind == JsonValueKind.Number && Value.TryGetInt32(out var number) ? number : null;
    internal bool UsesHealth => Value.ValueKind == JsonValueKind.String && Value.GetString() == "health";
    public string? EventId { get; init; }
    public string? ResultId { get; init; }
    public string? StorybookId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StageId { get; init; }
}

public sealed record FigureSelector(string? GroupRef, int? Index, string? UnitDefId, string? Seat, bool? Heroes, string? Match)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeroRole { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CarryingRef { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ClaimedRef { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OnMap { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool WasDeployed { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Wounded { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Mobile { get; init; }
}

public sealed record StoryWindowCosts(int? Deploy, int? Reinforce, int? UnusedThreat);

public sealed record StoryFigureCount(StoryCondition Where, string? WeightBy);

public sealed record StoryCardCount(string? ZoneId, string[]? Decks, string[]? CardDefIds, string? Side,
    int Multiplier = 1);

public sealed record StoryTokenOption(string Ref, StoryCondition? When);

public sealed record StoryAction(string Type)
{
    // token.place 放下的标记叫什么。不填时用标记定义的名字。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameZh { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryTokenOption[]? TokenOptions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Spaces { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? NearestToClaimedTokenRefs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? RegionIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReservationId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? UnitDefIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ExcludeUnitDefIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxGroups { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryWindowCosts? WindowCosts { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowInactiveRegion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowReinforcement { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExhaustGroups { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StrictRegion { get; init; }
    // 已有部署窗口开着时排在后面，前一个关闭后接着打开。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Queue { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IncreaseThreat { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OptionalDeployment { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Decks { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? CardDefIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryPlacementDef? Placement { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RoleLabel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BlockDeclarationWhenGuarded { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeroId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OffMapOnly { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IncludeOpeningAlly { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UnitDefId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryObjectTarget? Target { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement Attackable { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement HealthDelta { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Locked { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StageId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Reset { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RestoreDoors { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement Offset { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OffsetRegionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? OffsetRotation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StowTokensInRegionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int[]>? TokenLandings { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DepartingRegionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DepartingLandingRegionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, StoryFactionAdjustment>? FactionAdjustments { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, StoryFactionAdjustment>? OwnerAdjustments { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NearestLanding { get; init; }
    public string? GroupRef { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceGroupRef { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceTokenRef { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Owner { get; init; }
    public string? RegionId { get; init; }
    public int[][]? Cells { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MovementCost { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Within { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MinDistance { get; init; }
    public bool? Active { get; init; }
    public string? Ref { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Refs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ByActor { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? DefIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Shuffle { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RevealOnAttackOrDamage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FigureSelector? Selector { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChooseSeat { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FigureSelector? ReduceByAdjacent { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FigureSelector? RequireAdjacent { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CountSpaces { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DropAudience { get; init; }
    public string? DefId { get; init; }
    public int? X { get; init; }
    public int? Y { get; init; }
    public bool? FaceUp { get; init; }
    public string? Audience { get; init; }
    public string? Reason { get; init; }
    public string? DoorId { get; init; }
    public string? EdgeId { get; init; }
    public string? State { get; init; }
    public string? Id { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement Value { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement Delta { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryFigureCount? FigureCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryCardCount? CardCount { get; init; }
    public int? Index { get; init; }
    public int? Damage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? DamageDice { get; init; }
    public int? Strain { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement MovementPoints { get; init; }
    public string[]? ConditionsAdd { get; init; }
    public string[]? ConditionsRemove { get; init; }
    public bool? Activated { get; init; }
    public Objective? Objective { get; init; }
    public string? ObjectiveId { get; init; }
    public string? EventId { get; init; }
    public string? ResultId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryFigureTest? Test { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? TargetDefIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TargetWithin { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MinimumTargetCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryTargetTracker[]? TargetTrackers { get; init; }
}
public sealed record StoryFactionAdjustment(int Damage, int Strain);

public sealed record StoryFigureTest(string Attribute, int RequiredSuccesses,
    string? OnSuccessEventId, string? OnFailureEventId);

public sealed record StoryTargetTracker(string TokenRef, string TrackerId, int MinimumValue, int SuccessDelta);

public sealed record Reward(
    string Seat, string Kind, string Name, string? NameZh, int? Amount, string? Unit, string? TrackerId, int? Step,
    string? CardDefId, string? Group, StoryCondition? When, string? Text, string? TextZh)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UnitDefId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Resource { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeroId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeroUnitDefId { get; init; }

    // 几张牌里由所属座位选一张，代替 cardDefId。已经拥有的不再列出。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ChooseCardDefIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ChooseHero { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? MayDefer { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OptionalAgendaDraw { get; init; }
}
