using System.Text.Json.Serialization;
using Tactable.Server.Stories;

namespace Tactable.Server.Content;

public sealed record PackageDef(
    string Id, string Name, int Version, PackageSettings? Settings,
    DieDef[] Dice, ConditionDef[] Conditions, UnitDef[] Units, CardDef[] Cards,
    TokenDef[] Tokens, MapDef[] Maps, ScenarioDef[] Scenarios)
{
    public TileDef[] Tiles { get; init; } = [];
    public Storybook[] Storybooks { get; init; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(EffectArrayJsonConverter))]
    public EffectDef[]? Effects { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameZh { get; init; }
}

public sealed record PackageSettings(GeometrySettings? Geometry)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SkirmishInitiativeDie { get; init; }
}
public sealed record GeometrySettings(string? Diagonal, bool? BlockLosCorners, bool? AllowLosGrazing);
public sealed record DieDef(string Id, string Name, string Color, string Pool, DieFace[] Faces)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameZh { get; init; }
}

public sealed record DieFace(
    int Damage, int Surge, int Accuracy, int Block, int Evade, int Dodge, string? Label);
public sealed record ConditionDef(string Id, string Name, string Color)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Category { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? GrantedTags { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PreventVoluntaryExit { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PreventSurgeAbilities { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PreventSpecialActions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PreventAdjacentSmallEnemyExit { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameZh { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextZh { get; init; }
}

public sealed record UnitDef(
    string Id, string Name, string? Side, string? Image, int Figures, UnitSize Size,
    int Health, int? Strain, int Speed, string[] Defense, AttackDef Attack,
    SurgeDef[] Surges, int Cost, string? Notes)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DeploymentCopies { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AllySpeedBonus? AllySpeedBonus { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Faction { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IgnoreMissionAffiliation { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PrintedName { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanCarrySupplyCrates { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Tags { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Massive { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? MovementCostExemptions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ImmuneToCardEffects { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Mode { get; init; }

    private readonly string? source;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Source
    {
        get => source;
        init => source = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; init; }

    private readonly string? cardId;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CardId
    {
        get => cardId;
        init => cardId = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameZh { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextZh { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string[]>? Attributes { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FixedAttributeSuccesses { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WoundedUnitDef? Wounded { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReinforceCost { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Unique { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Rank { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CanReplaceRerollDie { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? HasDeploymentCard { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OpenGroupEligible { get; init; }
}

public sealed record WoundedUnitDef(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Health,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Strain,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Speed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AttackDef? Attack,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Defense,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, string[]>? Attributes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SurgeDef[]? Surges,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TextZh,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Notes);

public sealed record UnitSize(int W, int H);
public sealed record AttackDef(string Type, string[] Dice)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttackDiceChoice? DiceChoice { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Reach { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Rerolls { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FocusDie { get; init; }
}
public sealed record AttackDiceChoice(int Count, Dictionary<string, int> Limits)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxPerColor { get; init; }
}

public sealed record SurgeDef(int Cost, int Damage, int Pierce, string? Text)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MaxUses { get; init; } = 1;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Accuracy { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Condition { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ConditionOnAttacker { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int RecoverDamage { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int RecoverStrain { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Blast { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Cleave { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextZh { get; init; }
}

public sealed record CommandCancelDef(bool OpponentOnly, int? MaxCost, string? FriendlyGroupTag);

public sealed record CommandUserDef(string? UnitName, string? Faction, string[]? Tags)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeclareAttack { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeclareAbility { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? UnitDefIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AdjacentTerminal { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DuringActivation { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AdjacentEnemy { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool VisibleOpposingPair { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? TagsAny { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Massive { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Large { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AnyFigure { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Unique { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Small { get; init; }
}

public sealed record TimePeriodRange([property: JsonRequired] int Min, [property: JsonRequired] int Max);

public sealed record SupplyBonus(int ObjectRange = 1, int WoundedSpeed = 0, int WoundedEndurance = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? StoreStrainUntil = null);

public sealed record AllySpeedBonus(string Tag, int Amount);
public sealed record FigureSpeedBonus(int Amount, string? Seat = null, string? Tag = null, bool RequiresAttachment = false);

public sealed record CardDef(
    string Id, string Name, string Deck, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Cost,
    string? Image, string? Text, string? Side)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameZh { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextZh { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CardPreparation? Preparation { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RewardCardDefId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RewardUnitDefId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FigureSpeedBonus? FigureSpeedBonus { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SupplyBonus? SupplyBonus { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CanSetAttackRerollFace { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RetainAttachedConditionId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TimePeriodRange? TimePeriod { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CommandCopyTag { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CommandUserDef? CommandUser { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CommandCancelDef? CommandCancel { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CommandWindow { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CommandAffiliation { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CommandChooseTile { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CommandRequiresMatch { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CommandCancelNext { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CommandAttachToUserGroup { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CommandStayInPlay { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ItemCategory { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ItemLimitGroup { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CommandLimit { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SkirmishUpgradeDef? SkirmishUpgrade { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CardWeaponDef? Weapon { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeaponModificationDef? Modification { get; init; }
}

public sealed record SkirmishAttachmentDef(string[]? TagsAny = null, bool? Unique = null, bool? Massive = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? GrantedTags { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AllyRange { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int OutsideActivationMoveBonus { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TransferOnDefeat { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DeployAfterSpentGroups { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OpeningCommandId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReplaceEnemyStrainWithDiscard { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SurgeDef[]? Surges { get; init; }
}

public sealed record SkirmishUpgradeDef(string? Faction, string? Rank, bool Unique = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequiredUnitId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SkirmishAttachmentDef? Attachment { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int CommandCostBonus { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AllowedArmyUnitIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UniqueArmy { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ChooseZoneDeployLast { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DoubleEnemyStrainDiscard { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CommandDrawSearchTag { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AlliedDeploymentsDef? Allies { get; init; }
}

public sealed record AlliedDeploymentsDef(string Faction, int Limit);

public sealed record CardWeaponDef(AttackDef Attack, SurgeDef[]? Surges = null, int ModificationSlots = 0)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Traits { get; init; }
}
public sealed record WeaponModificationDef(string WeaponType, string[] Traits);

public sealed record CardPreparation(bool? Sellable, bool? SellUnpriced, string? AgendaKind, string? MissionId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SellFor { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RequiredForMission { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DeploymentOnly { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AllyUnitDefId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ExtraAllyUnitDefIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AllyEliteUnitDefId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HeroMods? HeroMods { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PersistentHeroMarker { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PreparationEffect? Effect { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EarnedVillainChoice[]? EarnedVillainChoices { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OtherSideMissionVillainUnitDefId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? OtherSideMissionVillainUnitDefIds { get; init; }

    internal string[]? OtherSideMissionUnits => OtherSideMissionVillainUnitDefIds
        ?? (OtherSideMissionVillainUnitDefId is { } id ? [id] : null);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OtherSideMissionRewardCardDefId { get; init; }
}

public sealed record EarnedVillainChoice(string[] UnitDefIds, string Prompt, string? Faction = null);

public sealed record PreparationEffect(string Op, int? Cost, int? Amount, string? Resource,
    int? CreditsPerHero)
{
    internal static bool IsValid(CardDef card) => card.Preparation?.Effect switch
    {
        null => true,
        { Op: "payToDiscard" or "payToDiscardAtCommanderStart", Cost: > 0, Amount: > 0,
            Resource: "agendaDraw" or "influence", CreditsPerHero: null }
            => card.Preparation.AgendaKind == "ongoing",
        { Op: "orderAgenda", Cost: null, Amount: > 0, Resource: null, CreditsPerHero: null }
            => card.Preparation.AgendaKind == "ongoing",
        { Op: "replaceSide", Cost: > 0, Amount: null, Resource: null, CreditsPerHero: null }
            => card.Preparation.AgendaKind == "secret",
        { Op: "addShopOffer", Cost: null, Amount: null, Resource: null, CreditsPerHero: > 0 }
            => card.Side == "p2" && card.Preparation.AgendaKind is null && card.Preparation.Sellable != true,
        { Op: "drawExtraShopOffer", Cost: null, Amount: > 0, Resource: null, CreditsPerHero: null }
            => card.Side == "p2" && card.Preparation.AgendaKind is null,
        _ => false
    };
}

public sealed record HeroMods(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Health,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Activation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ModificationSlots = null);

public sealed record AttackableDef(int Health) : ObjectAttackRules;

public record ObjectAttackRules
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RetainOnDefeat { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IgnoreFigureBlockers { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IgnoreFigureBlockerSeat { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AttackerSeats { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HeroAttackersOnly { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectDefenseDef? Defense { get; init; }
}

public sealed record ObjectDefenseDef
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Block { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Dice { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AdjacentHeroTest { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AdjacentBlockDef? AdjacentBlock { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectDefenseThreatResponse? ThreatResponse { get; init; }
}

public sealed record ObjectDefenseThreatResponse(int Cost, int Block);

public sealed record AdjacentBlockDef(string Seat, int Block)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PerFigure { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IncludeSameSpace { get; init; }
}

public sealed record TokenEntryCost(string Seat, int Points, string? Attribute);

public sealed record TokenDef(string Id, string Name, string? Color, string? Image)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BackImage { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BackColor { get; init; }

    // 两面都公开的标记。朝下只表示状态，不遮正面。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TwoSided { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Terrain { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EdgeDeploymentSeat { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BlocksSight { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BlocksDistance { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TokenEntryCost? EntryCost { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PreventVoluntaryStop { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NeutralFigure { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HostileFigure { get; init; }

    internal bool CountsAsFigure => NeutralFigure || HostileFigure;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TransparentToSight { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Kind { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DropOnDamage { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AllowVoluntaryDrop { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttackableDef? Attackable { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameZh { get; init; }
}

public sealed record TileDef(string Id, string Name, string AssetId, double W, double H);
public sealed record MapDef(
    string Id, string Name, int Width, int Height, string[] Terrain, EdgeDef[] Edges, BackgroundDef? Background)
{
    public MapImageDef[] Images { get; init; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TerrainOverride[]? TerrainOverrides { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int[][]>? TileCells { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[][]? InteriorCells { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[][]? LookoutCells { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameZh { get; init; }
}

public sealed record MapImageDef(
    string AssetId, double X, double Y, double W, double H,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Rotation = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Opacity = null);
public sealed record EdgeDef(string Id, string Kind, bool Open)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EdgePassage[]? PassThrough { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttackableDef? Attackable { get; init; }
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
public sealed record BackgroundDef(string AssetId, double X, double Y, double W, double H, double Opacity);
public sealed record ScenarioDef(
    string Id, string Name, string MapId, ScenarioToken[] Tokens, ScenarioZone[] Zones, string? Notes)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? HasScript { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameZh { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MissionScript? Script { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScenarioAttackOverride[]? AttackOverrides { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScenarioAttackRedirect[]? AttackRedirects { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string[]>? SkirmishMissionDecks { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SkirmishControlRule? SkirmishControl { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SkirmishDeliveryRule? SkirmishDelivery { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SkirmishCarryRule[]? Carry { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SkirmishHazardRule? SkirmishHazard { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryRegion[]? Regions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SkirmishTracker[]? Trackers { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RandomTokenPlacement[]? RandomTokens { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TokenPoolDef[]? TokenPools { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryDoor[]? Doors { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AlternateDeployment { get; init; }

    internal bool HasSkirmishZones() => Zones is { Length: 2 } && Zones.All(z => z.Cells.Length > 0)
        && Zones.Any(z => z.Seat == "p1") && Zones.Any(z => z.Seat == "p2");
}

public sealed record SkirmishTracker(string Id, string Name, string? NameZh, bool PerSeat, int Value)
{
    // 填了就由引擎维护，数值是这一方控制了几个这些标记。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ControlledTokenDefIds { get; init; }
    // 写了就算作额外胜利分：判胜时加上，不进已得分。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SkirmishBonus? Bonus { get; init; }
}

// 没写 per 的由任务效果加减。写了 per 的按当前局面算，条件没了就跟着没。
public sealed record SkirmishBonus(int Points = 0, TargetSpec? Per = null, int[]? Tiers = null,
    ConditionExpr? Condition = null);

// 开局把 defIds 洗乱，每格暗放一枚。多出来的不进场。
public sealed record RandomTokenPlacement(string[] DefIds, int[][] Cells);
// 放在地图旁的一堆标记。未列入 faceUpDefIds 的开局面朝下。
public sealed record TokenPoolDef(string Id, string Name, string[] DefIds)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameZh { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? FaceUpDefIds { get; init; }
}
// DeployRegionId 限定轮末增援能放在哪个区域。
public sealed record SkirmishHazardRule(string TokenDefId, int Damage, int Movement, int DefeatPoints,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DeployRegionId = null);
public sealed record SkirmishDeliveryRule(string TokenDefId, int Points, int SpeedPenalty = 0);
// 哪些标记可以拾取，以及带着时的加减。Interact 为 false 时只能由任务效果给。
public sealed record SkirmishCarryRule(string[] TokenDefIds, int? Limit = null, int Speed = 0, int Health = 0,
    UnitSize? BaseSize = null, bool Interact = true, string? TokenOwner = null, UnitSize? NoAttackBaseSize = null,
    bool BlockedByImpassable = false, bool DenyOpponentVictory = false)
{
    // 填 true 时速度和生命按带着几个累加。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Stack { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MovementLoss { get; init; }
}
public sealed record SkirmishControlRule(string TokenDefId, int Points, int? BackPoints = null,
    ControlMarkerSupply? Markers = null);
public sealed record ControlMarkerSupply(int Count, string InitiativeLabel, string OpponentLabel);

public sealed record ScenarioAttackOverride(string UnitDefId, AttackDef Attack)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Unarmed { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Seat { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttackTrackerCondition? Tracker { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SurgeDef[]? Surges { get; init; }
}

public sealed record AttackTrackerCondition(string Id, int Value);

public sealed record ScenarioAttackRedirect(string UnitDefId, int Strain)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HealthyOnly { get; init; }
}

public sealed record ScenarioToken(string DefId, int X, int Y)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PublicKind { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AttackTargetRef { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public System.Text.Json.JsonElement Attackable { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Ref { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Audience { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? FaceUp { get; init; }

    // 属于选了哪个部署区的一方，填该区的 seat。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Zone { get; init; }

    // 这枚标记在本场代表什么。不填时用标记定义的名字。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameZh { get; init; }

    internal static string Label(TokenDef definition, string? name, string? nameZh) => name is null && nameZh is null
        ? ContentName.Display(definition.Name, definition.NameZh) : ContentName.Display(name ?? definition.Name, nameZh);
}
public sealed record ScenarioZone(string Seat, string Name, int[][] Cells)
{
    // 开局可摆放的格子比部署区大时填写。部署区本身仍按 cells 判断。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[][]? DeployCells { get; init; }
}
