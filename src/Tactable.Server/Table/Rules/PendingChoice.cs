using System.Text.Json;
using System.Text.Json.Serialization;
using Tactable.Geometry;
using Tactable.Server.Campaigns;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal sealed record PendingChoice(string Id, string Seat, string Kind, string Prompt,
    ChoiceOptionView[] Options, string HandlerId, JsonElement? Data)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DeploymentCell { get; init; }
    public PlacementChoiceView? Placement { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OpenGroupSelection? OpenGroups { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Purpose { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResumeSeat { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RollId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MovingTokenId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FigureId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChoiceSource? Source { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HideOptionCount { get; init; }

    public ChoiceView View(string? seat) => (seat == Seat
        ? new ChoiceView(Options.Length, Id, Kind, Prompt, Options) {
            OpenGroups = OpenGroups, Purpose = Purpose, Placement = Placement, MovingTokenId = MovingTokenId, FigureId = FigureId,
            GrantId = Kind == CampaignRewards.RewardChoice && Data is { ValueKind: JsonValueKind.String } grant
                ? grant.GetString() : null
        }
        // 数量也可能暴露手牌或私有目标。
        : new(HideOptionCount || Options.Any(option => option.CardId is not null || option.Deployment is not null)
                ? 0 : Options.Length)
            { WaitText = OpenGroups is null ? null : "选开放组" })
        with { Source = Source?.For(seat) };
}

internal sealed record RuleHookKey(string Timing, string EffectId, string TriggerKey,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool SamePushPath = false);
internal sealed record AttackChainUse(string RootAttackId, string EffectId);

internal sealed record NestedAttackContinuation(JsonElement Effect, string? StoreAs)
{
    public Dictionary<string, JsonElement>? Result { get; init; }
    public string? ResultAudience { get; init; }
}

internal sealed record SuspendedAttack(AttackState? OuterAttack, string OuterSeat, QueuedRuleHook[] Queue,
    string[] OuterPendingDefeats, NestedAttackContinuation Continuation, string? RootAttackId = null);

internal sealed record RegionMovement(string MapId, string FigureId, Cell Start, Cell[] Steps)
{
    public MovementFootprint? StartFootprint { get; init; }
    public MovementFootprint[]? Footprints { get; init; }
}

internal sealed record PendingMovement(string MapId, string? ActivationId, string FigureId, string Seat, string? Audience,
    MovementFootprint Origin, MovementFootprint[] Footprints, int NextStep = 0, int Spent = 0, bool ExitChecked = false,
    int DifficultExtra = 0, int EnemyExtra = 0, int? Order = null)
{
    internal MovementView Report() => new(FigureId, "move",
        [MovementView.Step(Origin), .. Footprints.Take(NextStep).Select(MovementView.Step)], Spent, DifficultExtra, EnemyExtra);
}

internal sealed record RuleBatch(string Id)
{
    // 跟待选一起存，续答时沿用同一批的顺序。
    public int LastOrder { get; set; }
    public long? StoryStartSeq { get; set; }
    public PendingChoice? Choice { get; set; }
    public List<QueuedRuleHook> Queue { get; set; } = [];
    public List<RuleHookKey> Scheduled { get; init; } = [];
    public int? HookCountStart { get; set; }
    public StatusDeploymentOrder? PendingDeployment { get; set; }
    public List<PendingGroupAttachment> PendingGroupAttachments { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuleTrigger? PendingMissionStart { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OpeningAllyOffered { get; set; }
    public HashSet<string> OfferedAllyRewards { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int OpeningDeploymentBalance { get; set; }
    [JsonPropertyName("afterAttackAction")]
    public RuleTrigger? DeferredAfterAction { get; set; }
    public List<EffectOutput> EffectOutputs { get; init; } = [];
    public List<PendingSupply> PendingSupplies { get; init; } = [];
    public List<InsertedAction> InsertedActions { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<QueuedRuleHook>? AfterInsertedActions { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PendingGroupActivation? PendingRoundStartGroupActivation { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SuspendedAttack[]? SuspendedAttacks { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HashSet<AttackChainUse>? AttackChainUses { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<EffectMark>? SharedAttackMarks { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InsertedActionFrame? GeneralAction { get; set; }
    public bool InsertedAttack { get; set; }
    public Dictionary<string, int> TransferredAttachmentCosts { get; init; } = [];
    public Dictionary<string, long> DefeatPointReductions { get; init; } = [];
    public HashSet<string> HalfVictoryPointGroups { get; init; } = [];
    public HashSet<string> DoubleVictoryPointGroups { get; init; } = [];
    public HashSet<string> PendingDefeats { get; init; } = [];
    public Dictionary<string, InstanceMarkerView[]> DefeatedMarkers { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SkirmishRoundWindow? RoundWindow { get; set; }
    public bool RoundEndPending { get; set; }
    public HashSet<string> ScoredGroups { get; init; } = [];
    public int DamageStep { get; set; }
    public Dictionary<string, int> DefeatSteps { get; init; } = [];
    public bool ScorePending { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RegionMovement? RegionMovement { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PendingMovement? Movement { get; set; }

    // 续跑仍在房间锁内从副本执行。处理器报错时保留之前的待选和队列。
    public RuleBatch Copy() => this with
    {
        OfferedAllyRewards = [.. OfferedAllyRewards],
        PendingSupplies = [.. PendingSupplies],
        ScoredGroups = [.. ScoredGroups], DefeatSteps = new(DefeatSteps),
        Queue = [.. Queue], Scheduled = [.. Scheduled], EffectOutputs = [.. EffectOutputs],
        DefeatPointReductions = new(DefeatPointReductions),
        HalfVictoryPointGroups = [.. HalfVictoryPointGroups],
        DoubleVictoryPointGroups = [.. DoubleVictoryPointGroups],
        PendingDefeats = [.. PendingDefeats], InsertedActions = [.. InsertedActions],
        PendingGroupAttachments = [.. PendingGroupAttachments], DefeatedMarkers = new(DefeatedMarkers),
        AfterInsertedActions = AfterInsertedActions is null ? null : [.. AfterInsertedActions],
        AttackChainUses = AttackChainUses is null ? null : [.. AttackChainUses],
        SharedAttackMarks = SharedAttackMarks is null ? null : [.. SharedAttackMarks]
    };
}
