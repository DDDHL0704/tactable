using System.Text.Json.Serialization;
using Tactable.Server.Campaigns;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed record HeroRole(string FigureId, string Label, bool BlockDeclarationWhenGuarded = false);

internal sealed record OpeningContinuation(RuleTrigger Start, RuleHookKey[] Scheduled, string[]? DeployingHeroes = null);

internal sealed record StoryState(string StorybookId, string MissionId, int MissionNo)
{
    public string MapStageId { get; set; } = StoryMapStage.Initial;
    public Dictionary<string, string> Groups { get; init; } = [];
    public Dictionary<string, string[]> UnrevealedReserveGroups { get; init; } = [];
    public Dictionary<string, AllyReservation> SetAsideAllies { get; init; } = [];
    public HashSet<string> ManualOpenGroups { get; init; } = [];
    public bool OpenDeploymentGroupsPublic { get; set; }
    public HashSet<string>? OpenDeploymentGroups { get; set; }
    public HashSet<string> AdditionalOpenDeploymentGroups { get; init; } = [];
    public HashSet<string> SetAsideOnDefeatGroups { get; init; } = [];
    public HashSet<string> NoRedeployGroups { get; init; } = [];
    public HashSet<string> NoReinforceGroups { get; init; } = [];
    public HashSet<string> OpenDeploymentIgnoredTags { get; init; } = [];
    public HashSet<string> OpenDeploymentIgnoredFactions { get; init; } = [];
    public HashSet<string>? UnearnedUniqueUnits { get; init; }
    public bool IgnoreOpenDeploymentRosterExclusions { get; set; }
    public Dictionary<string, StoryGroupStats> GroupStats { get; init; } = [];
    public Dictionary<string, StoryCarrierStats> CarrierStats { get; init; } = [];
    public HashSet<string> TrackersWithIncreaseBlocked { get; init; } = [];
    public Dictionary<string, HeroRole> HeroRoles { get; init; } = [];
    public HashSet<string> HeroGroups { get; init; } = [];
    public HashSet<string> DeployedFigures { get; init; } = [];
    public Dictionary<string, string[]> DeploymentReservations { get; init; } = [];
    public Dictionary<string, TemporaryDeployment> TemporaryDeployments { get; init; } = [];
    public HashSet<string> EvacuatedFigures { get; init; } = [];
    public Dictionary<string, string> HeroIdsByGroup { get; init; } = [];
    public string? RotatingExtraGroupId { get; set; }
    public string? RoundInitiative { get; set; }
    public PriorityActivation? PriorityActivation { get; set; }
    public HashSet<string> RoundEndGroups { get; init; } = [];
    public HashSet<string>? PendingRoundEndGroups { get; set; }
    public HashSet<string> InsertOnlyGroups { get; init; } = [];
    public Dictionary<string, string> ActivationReplacements { get; init; } = [];
    public Dictionary<string, StoryToken> Tokens { get; init; } = [];
    public Dictionary<string, string> TokenGroupAttachments { get; init; } = [];
    public HashSet<string> HeldHeroCards { get; init; } = [];
    public HashSet<string> ReleasedHeroGroups { get; init; } = [];
    public HashSet<string> ActiveRegions { get; init; } = [];
    public HashSet<string> RevealedRegions { get; init; } = [];
    public HashSet<string> OpenedDoors { get; init; } = [];
    public Dictionary<string, StoryDoor> PlacedDoors { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DoorPlacementActivationId { get; set; }
    public int ClaimSequence { get; set; }
    public Dictionary<string, StoryTokenRemoval> RemovedTokens { get; init; } = [];
    public Dictionary<string, int> LastTriggered { get; init; } = [];
    public Dictionary<string, int> ChoiceUses { get; init; } = [];
    public HashSet<string> Skipped { get; init; } = [];
    public HashSet<string> Queued { get; init; } = [];
    public Dictionary<string, int> PendingRounds { get; init; } = [];
    public HashSet<string> Matched { get; set; } = [];
    public List<Objective> Objectives { get; init; } = [];
    public List<StoryReveal> Events { get; init; } = [];
    public List<Reward> EffectRewards { get; init; } = [];
    public Dictionary<string, long> EarlyRevealedEvents { get; init; } = [];
    public List<string> SetupNotes { get; init; } = [];
    public bool OpeningRulesPending { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int OpeningActionsStarted { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OpeningContinuation? StartAfterHeroPlacement { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? OpeningAllyUnitDefId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? OpeningAllyGroupId { get; set; }
    public HashSet<string> ExtraAllyGroupIds { get; init; } = [];
    public HashSet<string> StowedOpeningAllies { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long AllyThreatPayments { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OpeningAllyDeploymentPending { get; set; }
    public bool SkipStatusThreatIncrease { get; set; }
    public bool BlockStatusDeployment { get; set; }
    public bool DeploymentWindowOpen { get; set; }
    public StoryDeploymentWindow? DeploymentWindow { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public List<StoryDeploymentWindow>? QueuedDeploymentWindows { get; set; }
    public bool StatusStartPending { get; set; }
    public bool TrackerAdjustmentPending { get; set; }
    public bool AdvanceAfterRoundEnd { get; set; }
    public bool UsesRewardChoices { get; set; }
    public string? ResultId { get; set; }
    public string? ResultReason { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResultReasonText { get; set; }
    public StoryText? Opening { get; set; }
    public CampaignResolution? Resolution { get; set; }
}

internal sealed record TemporaryDeployment(string? LinkedFigureId, string? AttackRestriction, string? SourceCardId);

internal sealed record StoryDeploymentDiscount(int Amount, string[] TagsAny);

internal sealed record StoryDeploymentWindow(string? RegionId, string[]? UnitDefIds, string[]? ExcludeUnitDefIds,
    int? MaxGroups, bool AllowInactiveRegion = false, bool AllowReinforcement = false, bool ExhaustGroups = false,
    bool StrictRegion = false, int? MaxTotalCost = null, bool OptionalDeployment = false,
    StoryDeploymentDiscount? DeploymentDiscount = null)
{
    public bool UseRegionOrigin { get; init; }
    public StoryWindowCosts? WindowCosts { get; init; }

    // 区域可包含预设的整组站位。按部署点选出的窗口仅从首格开始向外找落点。
    public StoryRegion DeploymentArea(StoryRegion region) =>
        UseRegionOrigin && region.Id == RegionId ? region with { Cells = region.Cells.Take(1).ToArray() } : region;

    public int DeployedGroups { get; set; }
    public long SpentThreat { get; set; }

    public bool AllowsInactiveRegion(string id) => AllowInactiveRegion && RegionId == id;

    public bool Allows(string unitDefId) => (MaxGroups is null || DeployedGroups < MaxGroups)
        && (UnitDefIds is null || UnitDefIds.Contains(unitDefId))
        && ExcludeUnitDefIds?.Contains(unitDefId) != true;
}

internal sealed record PriorityActivation(string GroupId, int Round);

internal sealed record StoryToken(string? Ref, string? Audience, string? DropAudience = null, bool FaceKnownToHeroes = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool RevealOnAttackOrDamage = false);
internal sealed record StoryTokenRemoval(string Reason, string? Seat,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StoryClaim? Claim = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ClaimantFigureId = null);
internal sealed record StoryClaim(int Sequence, string StageId, int X, int Y);
internal sealed record StoryReveal(string Id, long Seq, List<StoryLog> Actions);
internal sealed record StoryLog(string Type, string Text, string? Audience = null, Table.MovementView? Movement = null,
    string? Kind = null, string? RollId = null, Table.LogChange[]? Changes = null, int? Order = null,
    string? Summary = null, int? ResultOrder = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CommanderText { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CommanderSummary { get; init; }

    // 只在本次生成战报时使用。只有已经点名的结果才替代起步行。
    [JsonIgnore]
    internal string? NamedMoverId { get; init; }
}
