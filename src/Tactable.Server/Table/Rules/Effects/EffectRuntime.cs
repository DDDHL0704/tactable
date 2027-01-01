using System.Text.Json;
using System.Text.Json.Serialization;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed record AttackProhibition(string First, string Second)
{
    internal bool Matches(string attacker, string target) =>
        attacker == First && target == Second || attacker == Second && target == First;
}

// 窗口数据随队列和待选存档。对象引用使用桌面的实例 ID。
internal sealed record EffectWindow(
    string? Seat = null, string? FigureId = null, string? CardId = null,
    string? AttackId = null, string? EffectId = null,
    Dictionary<string, JsonElement>? Values = null, string? DrawEvent = null, string? PurchasedEffectId = null,
    string? TestSeed = null, AttackFlag[]? AttackFlags = null, string? RollSeed = null)
{
    // 只随本次检定的三个窗口传递，避免给其他行动提供离图目标。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? TestTeam { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PlayedCommand[]? Commands { get; init; }

    public bool Participates(FigureView figure) => EffectRuntime.InPlay(figure)
        || TestTeam is not null && !figure.Defeated && !figure.IsWithdrawn
            && figure.Owner == Seat && TestTeam.Contains(figure.Id);
}

internal sealed record CommandLoan(string Seat, string CardId);
internal sealed record PlayedCommand(string DefId, string CardId, string Seat, string? FigureId, string? Tile = null);

internal sealed record AttackFlag(string SourceKind, string SourceRef, string? CardId, string? FigureId, string Key);

internal sealed record EffectRoute(string StorybookId, string? Next, string[]? Forced);

internal static partial class EffectRuntime
{
    public static EffectOutput[] TakeOutputs(RuleBatchContext rules, string triggerKey)
    {
        var outputs = rules.EffectOutputs;
        var matching = outputs.Where(item => item.TriggerKey == triggerKey).ToArray();
        outputs.RemoveAll(item => item.TriggerKey == triggerKey);
        return matching;
    }

    public static EffectRoute? Route(BoardState board) => board.Effects.Route;

    internal static bool EnqueueMarkerDiscard(RuleBatchContext rules, string figureId, string seat, string markerId,
        int amount, string? audience)
    {
        var window = new EffectWindow(seat, figureId, Values: Fields(("marker.figure", figureId),
            ("marker.id", markerId), ("marker.amount", amount), ("marker.audience", audience)));
        // 同一批可以多次扣同种标记，每次实际扣款都要有独立的响应。
        return rules.Enqueue(RuleTiming.FigureMarkerDiscarded, $"marker:{RoomState.NewId()}",
            JsonSerializer.SerializeToElement(window, Database.Json));
    }

    // 调用方使用同一批次内稳定的事件编号，交给正常的规则队列续跑。
    public static void Enqueue(RuleBatchContext rules, string timing, string triggerKey, EffectWindow? window = null,
        string? parentTiming = null) =>
        rules.Enqueue(timing, triggerKey, window is null ? null : JsonSerializer.SerializeToElement(window, Database.Json),
            parentTiming: parentTiming);
}

internal sealed record FigureActivationLimits(int Actions = 2, string[]? AllowedKinds = null,
    Dictionary<string, int>? Limits = null, string[]? AllowedEffects = null,
    bool PreventPush = false, bool MovementPointsOnlyDuringActivation = false,
    bool MovementPointsOnlyFromMove = false, bool PriorityWhileDefeatDeferred = false);

internal sealed record EffectNotice(string Seat, string Id, string Text);

internal sealed record GrantedAction(string EffectId, string CardId, string Seat, int Round,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActivationId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FigureId = null);

internal sealed record EffectUse(string EffectId, int Round, string? Activation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GroupId = null);
internal sealed record PerformedAction(int Round, string ActivationId, string Seat, string GroupId,
    string FigureId, string Kind, string? TargetId)
{
    public bool ScopeMatches(string scope, string seat, string groupId, string? figureId) => scope switch
    {
        "figure" => figureId is not null && FigureId == figureId,
        "group" => GroupId == groupId,
        "seat" => Seat == seat,
        _ => false
    };
}
internal sealed record RecordedActivation(int Round, string ActivationId, string Seat, string GroupId, string FigureId)
{
    // 旧存档未记录结束状态，读取时用当前和暂停的激活 ID 补判。
    public bool? Completed { get; init; }
    public bool StartsGroup { get; init; } = true;

    public bool ScopeMatches(string scope, RecordedActivation other) => scope switch
    {
        "figure" => FigureId == other.FigureId,
        "group" => GroupId == other.GroupId,
        "seat" => Seat == other.Seat,
        _ => false
    };
}
internal sealed record DeferredDefeat(string? Audience, string? SourceFigureId, bool HalfVictoryPoints = false,
    bool FromDamage = false, string? PrimaryAttackId = null);
internal sealed record EffectMark(string? EffectId, string Key, string Scope, string Period,
    string? GroupId = null, string? TargetId = null, string? Seat = null);
internal sealed record EffectStat(string FigureId, string Stat, int Delta, string Scope, string Period)
{
    public string? SourceLabel { get; init; }
    public ChoiceSource? Origin { get; init; }
    public string? SourceCardId { get; init; }
    public string? GroupId { get; init; }
}
internal sealed record EffectTrackerModifier(string TrackerId, int Delta, string Scope, string Period);
internal sealed record EffectCostModifier(string GroupId, string CostKind, int Delta, string Scope, string Period,
    bool UntilDeployed = false)
{
    public string[]? SharedUnitDefIds { get; init; }

    public bool Matches(GroupView group, string kind) => CostKind == kind
        && (SharedUnitDefIds is null ? GroupId == group.Id
            : group.Owner == "p1" && SharedUnitDefIds.Contains(group.UnitDefId));
}
internal sealed record EffectDeploymentRestriction(string GroupId, bool NoReinforce, bool NoRedeploy,
    string Scope, string Period);
internal sealed record SuppressedAbility(string? FigureId, string EffectId, int Round)
{
    public string? ActivationId { get; init; }
    public string? GroupId { get; init; }
    public string? AttachmentCardId { get; init; }
}
internal sealed record PendingGroupAttachment(string GroupId, string CardId, string? CardOwner = null);
internal sealed record TimedEffectCondition(string FigureId, string InstanceId, string Scope, string Period);
internal sealed record EffectChoiceMemory(string EffectId, string Seat, string Key, string Value,
    string Timing, int Round, string? ActivationId, string? AttackId, bool PersistForTask = false)
{
    public bool PersistForRound { get; init; }
    public string? CampaignHeroId { get; init; }
    public string? CardId { get; init; }

    public bool IsCurrent(BoardState board) => PersistForTask
        || Round == board.Round && (PersistForRound || EffectRuntime.IsCurrentPeriod(board, "activation", ActivationId));
}
internal sealed record EffectOutput(string TriggerKey, string Type, Dictionary<string, JsonElement> Arguments,
    string? AttackId = null, string? Seat = null)
{
    internal static bool IsRollValue(string type) => type is "modifyRoll" or "pierce" or "reducePierce"
        or "convertRoll" or "lockAttackResults" or "addSurge" or "modifySurgeUses";

    // 来源可能在下一窗口前离开牌区。记录当时的数值可见范围，和来源文字分开判断。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PublicRollValue { get; init; }

    // 爆炸和顺劈可能等到攻击结算才扣血。保留发动时的来源受众。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DamageSourceAudience { get; init; }

    public AttackFlag? RerollFlag { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PublicReroll { get; init; }
    // 选骰提示要写明是哪项效果在重掷。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChoiceSource? Source { get; init; }
}

internal sealed record EffectRoomState
{
    public List<EffectNotice> Notices { get; init; } = [];
    public List<GrantedAction> RoundActions { get; init; } = [];
    public List<EffectUse> Uses { get; init; } = [];
    public List<PerformedAction> ActionHistory { get; init; } = [];
    public List<RecordedActivation> Activations { get; init; } = [];
    public Dictionary<string, DeferredDefeat> DeferredDefeats { get; init; } = [];
    public List<EffectMark> Marks { get; init; } = [];
    public List<EffectChoiceMemory> Choices { get; init; } = [];
    public Dictionary<string, string> NextActivationGroups { get; init; } = [];
    public Dictionary<string, string> FirstGroupsThisRound { get; init; } = [];
    public HashSet<string> WaitingForReadyLead { get; init; } = [];
    public Dictionary<string, FigureActivationLimits> ActivationLimits { get; init; } = [];
    public List<EffectStat> Stats { get; init; } = [];
    public List<EffectTrackerModifier> TrackerModifiers { get; init; } = [];
    public List<EffectCostModifier> CostModifiers { get; init; } = [];
    public List<EffectDeploymentRestriction> DeploymentRestrictions { get; init; } = [];
    public List<SuppressedAbility> SuppressedAbilities { get; init; } = [];
    public List<TimedEffectCondition> TimedConditions { get; init; } = [];
    public Dictionary<string, CardOrigin> CardOrigins { get; init; } = [];
    public string? TerminalController { get; set; }
    public List<CommandLoan> CommandLoans { get; init; } = [];
    public List<PlayedCommand> RoundCommands { get; init; } = [];
    public List<AttackProhibition> AttackProhibitions { get; init; } = [];
    public List<ControlReduction> ControlReductions { get; init; } = [];
    public int? CommandDrawBlockedRound { get; set; }
    public Dictionary<string, int> CommandPlayBlockedRound { get; init; } = [];
    public Dictionary<string, int> LastCommandPlayRound { get; init; } = [];
    public Dictionary<string, string> CardTokens { get; init; } = [];
    public EffectRoute? Route { get; set; }
}

internal sealed record CardOrigin(string ZoneId, int Index, string? SecretOwner);
