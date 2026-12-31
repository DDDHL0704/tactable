using System.Text.Json.Serialization;
using Tactable.Geometry;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

public sealed record TableView(
    string RoomId, string Code, string Name, string Mode, string PackageId, string ScenarioId,
    long Seq, int Round, string Initiative, string? You, Dictionary<string, SeatView> Seats,
    MapDef Map, IReadOnlyList<GroupView> Groups, IReadOnlyList<FigureView> Figures,
    IReadOnlyList<TokenView> Tokens, IReadOnlyList<ZoneView> Zones, IReadOnlyList<TrackerView> Trackers,
    IReadOnlyList<RollView> Rolls, IReadOnlyList<LogEntry> Log, IReadOnlyList<ChatEntry> Chat,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CampaignId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CampaignTaskStatus = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StoryView? Story = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CampaignVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActivationView? Activation = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PendingDefeatView? PendingDefeat = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SkirmishResult? SkirmishResult { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SkirmishReadySeats { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FreeSetup { get; init; }

    public long ViewOrder { get; init; }

    public string Phase { get; init; } = BoardState.ActivationPhase;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StatusStarting { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ThreatPerRound { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StatusEnding { get; init; }
    public string? ActivationTurn { get; init; }
    public ActionContext Action { get; init; } = new(BoardState.ActivationPhase, null, null, null, null,
        0, 0, 0, 0, [], null, null);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StatusDeploymentView? StatusDeployment { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MovementLinkView[]? MovementLinks { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UndoTargetView? UndoTarget { get; init; }
    public UndoPointView[] UndoPoints { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UndoRequestView? UndoRequest { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UndoResultView? UndoResult { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TokenPoolView[]? TokenPools { get; init; }

    // 遭遇战场景的门组。剧本桌面从 story.doors 读。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryDoor[]? Doors { get; init; }
}

// 暗面只给枚数，不给编号和次序，翻回去后也认不出是哪一枚。
public sealed record TokenPoolView(string Id, string Name, string[] FaceUp, int FaceDown);

public sealed record UndoRequestView(string RequestId, string Requester, string TargetId, string Summary,
    int Steps = 1, long Seq = 0);
public sealed record UndoPointView(string Id, long Seq,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Seat);
public sealed record UndoResultView(string RequestId, string Status);
public sealed record UndoTargetView(string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Seat = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BatchId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Seq = null);

public sealed record MovementLinkView(Cell From, Cell To)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Seat { get; init; }
}

public sealed record DefeatedCosts(long P1, long P2);
public sealed record SkirmishResult(string Winner, string Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DefeatedCosts? DefeatedCosts = null);
public sealed record SeatView(string Label, string? PlayerId, string? Nickname, bool Connected);
public sealed record GroupView(string Id, string Owner, string UnitDefId, string Label, bool Activated, string[] FigureIds)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeroId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AttachedTokenCount { get; init; }

    // 只在投影时填写。对手只看得到暗放了几枚。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SecretMarkerView[]? SecretMarkers { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayLabel { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CompanionOfFigureId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SetAside { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SeatCompanion { get; init; }

    internal bool IsCompanion => CompanionOfFigureId is not null || SeatCompanion;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SharedActivationWith { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InstanceMarkerView[]? Markers { get; init; }

    public int ActivationTokens { get; init; } = 1;

    // 较早的房间快照只存了布尔值。
    public int ActivationsUsed { get; init; } = Activated ? 1 : 0;

    internal GroupView WithActivations(int tokens, int used) =>
        this with { ActivationTokens = tokens, ActivationsUsed = used, Activated = used >= tokens };

    internal string ActivationCount(BoardState board) =>
        $"{GroupDisplay.Group(board, this)} 激活 {ActivationsUsed}/{ActivationTokens}";
}

public sealed record ActivationView(string GroupId, string Seat, string? FigureId, int ActionsLeft, string[] DoneFigureIds)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ActingGroupId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? CompanionFigureIds { get; init; }
}
public sealed record PendingDefeatView(string FigureId);
public sealed record StatusDeploymentView(string[] DeployableGroupIds, string[] ReinforceableGroupIds)
{
    public DeploymentOptionView[] Candidates { get; init; } = [];
    public DeploymentOptionView[] Unavailable { get; init; } = [];
}

public sealed record DeploymentOptionView(string GroupId, string UnitDefId, string Kind, string Resource,
    int OnMap, int Total,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Cost,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? BaseCost)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ActualCost { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Shortfall { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CostPending { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Prepaid { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RegionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasonCode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init; }
}
public sealed record RegionShortfall(string Id, string Label, int Cost, int Missing);
public sealed record InteractionRegionView(string Id, string Label, Cell[] Cells)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MovementPointCost { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ActionLabel { get; init; }
}
public sealed record ObjectiveShortfall(string Kind, int? Missing = null, int? Current = null,
    int? Limit = null, string? RegionId = null, string? RegionLabel = null, string? Seat = null);

public sealed record ObjectiveInteractionView(string ObjectiveId, string Seat, string FigureId, AttackTarget Target,
    string Label, int? Distance, bool Enabled, ObjectiveShortfall[] Shortfalls,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Wins = false)
{
    public bool Objective => true;
}

public sealed record ActionOptionView(
    string Id, string Type, string Label, bool Enabled, string? Reason = null,
    string[]? TargetIds = null, int[][]? CellOptions = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Reselect { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Objective { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Wins { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ObjectiveTargetIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? WinningTargetIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CardId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasonKind { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? TargetLabels { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Cost { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RegionShortfall[]? RegionShortfalls { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InteractionRegionView[]? TargetRegions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[][]? RotationOptions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long[]? RotationCosts { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MovementCost[]? MoveCosts { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[][]? MoveLinks { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MovementCost[]? RotationDetails { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttackWeaponOption[]? Weapons { get; init; }

    // 部署窗口另定的基础费用，0 是免费。没有另定时省略，按单位费用算。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BaseCost { get; init; }
}
public sealed record AttackWeaponOption(string CardId, string Label, string[] TargetIds);
public sealed record ChoiceAttack(string AttackerFigureId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AttackTarget? Target,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WeaponCardId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Cell? Cell);

public sealed record OpenGroupCandidate(string UnitDefId, int Cost, int Remaining, bool Shared, int Total);
public sealed record UnavailableOpenGroup(string UnitDefId, int Cost, int Total, string Reason);
public sealed record OpenGroupSelection(int Count, OpenGroupCandidate[] Candidates)
{
    public UnavailableOpenGroup[] Unavailable { get; init; } = [];
}

public sealed record CombinedChoiceView(string Kind, string Prompt, ChoiceOptionView[] Options)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FigureId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChoiceAttack? Attack { get; init; }
}

public sealed record ChoiceView(int OptionCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Id = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Prompt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ChoiceOptionView[]? Options = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AttackAfterMove { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CombinedChoiceView? Combined { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PlacementChoiceView? Placement { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WaitText { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OpenGroupSelection? OpenGroups { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? NextSurgeIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Purpose { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GrantId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChoiceAttack? Attack { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MovingTokenId { get; init; }
    // 这次选择是替哪枚棋子做的。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FigureId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RollId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AgendaReturnCardView[]? AgendaReturnOrder { get; init; }
    // 选择方以外只在来源公开时才有。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChoiceSourceView? Source { get; init; }
}
// Kind 是 card、unit、condition 或 mission，Id 是对应的内容编号。
public sealed record ChoiceSourceView(string Kind, string Id, string Label)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Ability { get; init; }
}
public sealed record AgendaReturnCardView(string CardDefId, string Label);
public sealed record PlacementChoiceView(string FigureId, string FigureLabel, int Index, int Total, Cell[] SelectedCells);
public sealed record ActionNoticeView(string Id, string Text);
public sealed record ChoiceOptionView(string Id, string Label)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? TargetIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttackTarget? Target { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MovementCost? MoveCost { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? W { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? H { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InteractionRegionView? Region { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Cell? Cell { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TokenId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DieIndex { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DieId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Face { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SurgeCost { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SurgeUsesLeft { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeploymentOptionView? Deployment { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SurgeLabel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SurgeOnly { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NoEffect => NoEffectReason is not null;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NoEffectReason { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxDamage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttackTarget[]? BlastTargets { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttackTarget[]? CleaveTargets { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Preview { get; init; }

    // 这一项要打出的手牌实例。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CardId { get; init; }

    // 各选项来自不同的牌或单位时，逐项写明。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChoiceSourceView? Source { get; init; }
}
public sealed record InstanceMarkerView(string Id, string Label, int Count);
public sealed record SecretMarkerView
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; init; }
}

public sealed record FigureView(
    string Id, string GroupId, string Owner, string UnitDefId, string Label, int? X, int? Y,
    int W, int H, int Damage, int Strain, string[] Conditions, Dictionary<string, bool> Flags, bool Defeated)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InstanceMarkerView[]? Markers { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Health { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Speed { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Endurance { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayLabel { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int EffectHealthDelta { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EffectHealthInherited { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Evacuated { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? EvacuatedRound { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Mobile { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AwaitingReinforcement { get; init; }

    internal bool IsGroupVacancy => Defeated || AwaitingReinforcement && X is null;
    internal bool IsWounded => Flags.GetValueOrDefault("wounded");
    internal bool IsIncapacitated => Flags.GetValueOrDefault("incapacitated");
    internal bool IsWithdrawn => Flags.GetValueOrDefault("withdrawn");
}
public sealed record TokenView(
    string Id, string? DefId, string Label, string? Color, int X, int Y, bool FaceUp, string? Owner)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PublicKind { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Terrain { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InstanceMarkerView[]? Markers { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BackImage { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BackColor { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectAttackRules? AttackRules { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AttackTargetId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Kind { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Health { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Damage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Incapacitated { get; init; }

    internal bool IsIncapacitated => AttackableOptions.IsIncapacitated(AttackRules, Health, Damage ?? 0);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CarrierFigureId { get; init; }

    // 谁知道暗面标记的正面，只存在桌面里，不发给玩家。旧存档没有这项，按谁都不知道处理。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FaceAudience { get; init; }
}
public sealed record ZoneView(string Id, string? Owner, string Kind, string Name, string Visibility, int Count, CardView[] Cards)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? BorrowedCommandIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Disabled { get; init; }
}
public sealed record CardView(string Id, string? DefId, bool FaceUp, bool Exhausted)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CommandOriginalDefId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CommandReturnSeat { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InstanceMarkerView[]? Markers { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OwnedCardId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AttachedToOwnedCardId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AttachedToGroupId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SupplyAttachment { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CommandAttachment { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SecretOwner { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Supply { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExhaustedForTask { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fallback { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeroId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Disabled { get; init; }
}
public sealed record TrackerView(string Id, string Name, string? Owner, int Value)
{
    // 额外胜利分。判胜时和已得的胜利分相加。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Bonus { get; init; }

    // 剧本内部用的计数器，只存在桌面状态里，投影时去掉。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Hidden { get; init; }

    internal string? Audience => Hidden ? "none" : Owner;
}
internal sealed record ReportPrompt(string Type, string? FigureId = null);

public sealed record LogEntry(long Seq, DateTimeOffset At, string? Seat, string Text, bool Undone)
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? CommanderText { get; init; }

    // 待选可能跨存档。只在服务端用来对应同批结果，旧记录没有标记就保留原文。
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal ReportPrompt? Prompt { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? CommanderSummary { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Summary { get; init; }

    // 只随存档保存。投影时用于确认同一次执行的结果仍在本席的记录里。
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal int? ResultOrder { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Kind { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RollId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? UndoneSeq { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? UndoneToSeq { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Order { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LogChange[]? Changes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MovementView? Movement { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BatchId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Audience { get; init; }
}
public sealed record ChatEntry(DateTimeOffset At, string? Seat, string Nickname, string Text);
internal sealed record TableResult(bool Ok, string? Error = null, long? Seq = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CampaignView? Campaign = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UndoStatus = null);
