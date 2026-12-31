using System.Text.Json.Serialization;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal sealed record QueuedGroupActivation(string GroupId, string? OncePerRoundKey, string? SuppressGroupKey,
    string? SourceLabel = null);
internal sealed record PendingGroupActivation(string GroupId, string Seat, string? FigureId, QueuedGroupActivation? Inserted,
    bool ChoosingTurn = false);
internal enum RoundStartActivationStage { Queued, Active, Completed, Skipped }
internal sealed record RoundStartActivationContinuation(string GroupId, string StoreAs, EffectContinuation Effect,
    RoundStartActivationStage Stage = RoundStartActivationStage.Queued);

internal sealed record QueuedCompanionActivation(string GroupId, bool ResumeActivation, string? LimitOwnerId = null)
{
    public QueuedCompanionActivation[] Following { get; init; } = [];
}
internal sealed record SuspendedActivation(ActivationView? Activation, ActivationState ActionState)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TurnView? Acting { get; init; }
}

internal sealed record ActivationState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsInsertedAction { get; init; }
    public int MovementPoints { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int>? EntryDiscounts { get; init; }
    // 旧存档只记录当前激活棋子。插入行动还需要区分同一时段内的其他棋子。
    public bool MovementStoppedByPush { get; init; }
    public string[] DisplacingFigures { get; init; } = [];
    public int StrainMoveUses { get; init; }
    public int BaseActions { get; init; } = 2;
    public Dictionary<string, int> ActionsByKind { get; init; } = [];
    public int GrantedActions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int HostileDefeats { get; init; }
    // null 表示尚未启用。启用前的击败也计入本次激活。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ActionsGrantedForDefeats { get; init; }
    public string[] RestrictedActions { get; init; } = [];
    public bool AttackActionUsed { get; init; }
    public bool HasAttacked { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AttackedFigureIds { get; init; }
    public bool IgnoreAttackFigureBlockers { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RepeatSpecialActionAllowed { get; init; }
    public bool MultipleAttacksAllowed { get; init; }
    public int? MultipleAttacksMinDamage { get; init; }
    public string[] StartingSpaces { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string[]>? StartingSight { get; init; }
    public bool LeftStartingSpace { get; init; }
    public string[] BlockedActions { get; init; } = [];
    public bool ActionsSpent { get; init; }
    // 留守跟着当前组暂停和恢复，不能把中途插入的同伴也一起结束。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EndRemaining { get; init; }
    public string? NextFigureId { get; init; }
    public string? EndingSeat { get; init; }
    public QueuedGroupActivation? QueuedGroupActivation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TurnView? InsertedGroup { get; init; }
    public SuspendedActivation? SuspendedActivation { get; init; }
    public QueuedCompanionActivation? QueuedCompanionActivation { get; init; }
    [JsonPropertyName("activatedCompanionOwnerIds")]
    public string[] UsedCompanionLimits { get; init; } = [];
}
