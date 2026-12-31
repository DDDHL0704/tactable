using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Tactable.Server.Content;
using Tactable.Server.Campaigns;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record SeatState(string Label, Guid? PlayerId = null, string? Nickname = null)
{
    // 战役席主可暂时旁观。重连按存档重新入座，不保存这次离座。
    [JsonIgnore]
    public bool Spectating { get; init; }
}
internal sealed record ZoneState(string Id, string? Owner, string Kind, string Name, string Visibility, List<CardView> Cards)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Disabled { get; init; }

    public ZoneView View(string? seat, IReadOnlySet<string> exhaustedCardIds, IReadOnlySet<string> manualCardDefIds, IReadOnlySet<string> visibleGroups)
    {
        var visible = Visibility == "all" || (Visibility == "owner" && seat is not null && seat == Owner);
        var cards = Cards.Where(card => card.SecretOwner is null || card.SecretOwner == seat)
            .Where(card => !card.SupplyAttachment || card.AttachedToGroupId is { } group && visibleGroups.Contains(group))
            .Select((card, index) => visible || card.FaceUp && card.SecretOwner is null ? card with
            {
                SecretOwner = null,
                AttachedToGroupId = card.AttachedToGroupId is { } groupId && visibleGroups.Contains(groupId) ? groupId : null,
                ExhaustedForTask = exhaustedCardIds.Contains(card.Id),
                Fallback = card.DefId is { } defId && manualCardDefIds.Contains(defId)
                    ? "manual" : null
            } : new CardView(index.ToString(), null, false, false))
            .ToArray();
        return new(Id, Owner, Kind, Name, Visibility, cards.Length, cards) { Disabled = Disabled };
    }
}

internal sealed record BoardState(MapDef Map, int Round, string Initiative)
{
    public Dictionary<string, long> RandomPositions { get; init; } = [];
    public const string ActivationPhase = "activation";
    public const string StatusPhase = "status";

    public EffectRoomState Effects { get; init; } = new();
    public List<AgendaEffectChange> AgendaEffects { get; init; } = [];
    public HashSet<string> ReturnedAgendaIds { get; init; } = [];
    public List<int> CampaignCreditPayments { get; init; } = [];
    public string Phase { get; set; } = ActivationPhase;
    // 剧情已交给状态阶段处理，部署前的响应仍可能跨多次选择。只供顶栏显示。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PreparingStatusDeployment { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public SkirmishResult? SkirmishResult { get; set; }
    public HashSet<string> ControlFlips { get; init; } = [];
    // 空数组表示尚无人确认，null 表示自由桌面或已一起亮出部署牌。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SkirmishReadySeats { get; set; }
    public bool SkirmishSetupCompleted { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SkirmishScenarioId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SkirmishZonesSwapped { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, long>? SkirmishDefeatedCosts { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, PooledToken[]>? TokenPools { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SecretGroupMarker[]? SecretGroupMarkers { get; set; }
    public MapDef Map { get; set; } = Map;
    public StoryState? Story { get; init; }
    public ActivationView? Activation { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PendingGroupActivation? PendingGroupActivation { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RoundStartActivationContinuation? RoundStartActivation { get; set; }
    public ActivationState ActionState { get; set; } = new();
    public Dictionary<string, int> StoredMovementPoints { get; init; } = [];
    public string? NextActivationSeat { get; set; }
    public int Round { get; set; } = Round;
    public string Initiative { get; set; } = Initiative;
    public List<GroupView> Groups { get; init; } = [];
    public HashSet<string> DefeatedUniqueUnits { get; init; } = [];
    public List<FigureView> Figures { get; init; } = [];
    public FigureConditionState FigureConditions { get; init; } = new();
    public List<TokenView> Tokens { get; init; } = [];
    public List<ZoneState> Zones { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ClaimedSupplyCrates { get; set; }
    // 旧桌面只记录总数。无法确认领取人的箱子仍参与结算。
    public Dictionary<string, int> SupplyCratesByHero { get; init; } = [];
    // 历史随快照回退，不能从最近 200 条日志或剩余箱数反推。
    public List<OpenedSupply> OpenedSupplies { get; init; } = [];
    public List<TrackerView> Trackers { get; init; } = [];
    public List<RollView> Rolls { get; init; } = [];
    internal void RecordRoll(RollView roll, RuleBatchContext? rules = null)
    {
        Rolls.Add(roll);
        TrimRollHistory(rules);
    }

    internal void TrimRollHistory(RuleBatchContext? rules)
    {
        // 内层操作可以写满历史，仍在结算的攻击或检定需要留着骰面。
        while (Rolls.Count > 20)
        {
            var oldest = Rolls.FindIndex(item => rules?.IsRollInProgress(item.Id) != true);
            if (oldest < 0)
                break;
            Rolls.RemoveAt(oldest);
        }
    }

    public AttackState? Attack { get; set; }
    public InteractionState Interaction { get; init; } = new();
    public Dictionary<string, DoorObject> DoorObjects { get; init; } = [];
}

internal sealed record RoomState(
    string RoomId, string Code, string Name, string Mode, PackageDef Package, string ScenarioId,
    DateTimeOffset UpdatedAt, Dictionary<string, SeatState> Seats, BoardState Board)
{
    public byte[] RandomKey { get; init; } = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
    public BoardState Board { get; init; } = Board.Zones.Count == 0 ? Board with { Zones = CreateZones() } : Board;
    public const string ActiveTask = "active";
    public const string SettledTask = "settled";

    public bool FreeSetup { get; init; }
    public string? CampaignId { get; init; }
    public int? CampaignVersion { get; init; }
    public string? CampaignTaskStatus { get; init; }
    public string? MissionId { get; init; }
    public long Seq { get; init; }
    // 同批次的落点有各自的撤销点，计分始终对照整批开始前的桌面。
    public BoardState? BatchStart(string id) =>
        UndoSnapshots.FirstOrDefault(step => step.BatchId == id) is { } first
            ? first.ScoreBaseline ?? first.Board : null;

    public UndoRequestView? UndoRequest { get; init; }
    public UndoResultView? UndoResult { get; init; }
    public string? UndoResultSeat { get; init; }
    public List<UndoSnapshot> UndoSnapshots { get; init; } = [];
    // 保密开场只能连续退自己的步骤。视图和提交共用同一段，知道旧编号也不能跨席。
    public IEnumerable<UndoSnapshot> UndoSteps(string? seat)
    {
        if (seat is null || CampaignTaskStatus == SettledTask)
            yield break;
        for (var i = UndoSnapshots.Count - 1; i >= 0; i--)
        {
            var step = UndoSnapshots[i];
            if (Board.SkirmishReadySeats is not null && step.Seat != seat)
                yield break;
            yield return step;
        }
    }

    public UndoSnapshot? ReselectStep(string? seat) =>
        seat is not null && Board.Activation?.Seat == seat && PendingBatch is null
        && UndoSnapshots.LastOrDefault() is { CanReselect: true } last && last.Seat == seat && last.Seq == Seq
            ? last : null;

    public List<RequestReplay> RequestReplays { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuleBatch? PendingBatch { get; init; }
    [JsonIgnore]
    public StoryLog[] InitialStoryLogs { get; init; } = [];
    public List<LogEntry> Log { get; init; } = [];
    public List<ChatEntry> Chat { get; init; } = [];

    public RoomState FinishUndoRequest(string status = "expired") => this with
    {
        UndoRequest = null,
        UndoResultSeat = UndoRequest?.Requester,
        UndoResult = UndoRequest is { } request ? new(request.RequestId, status) : null
    };

    public string? SeatOf(Guid player) =>
        Seats.FirstOrDefault(entry => entry.Value.PlayerId == player && !entry.Value.Spectating).Key;

    // 旧活动房可能只记了进过房的人。按存档认席主，不能把旧昵称转给另一个人。
    public RoomState WithOwners(Dictionary<string, Guid> players)
    {
        var seats = new Dictionary<string, SeatState>(Seats);
        foreach (var (seat, state) in Seats)
        {
            Guid? owner = players.TryGetValue(seat, out var id) ? id : null;
            if (state.PlayerId != owner)
                seats[seat] = new(state.Label, owner);
        }
        return this with { Seats = seats };
    }

    public TableView View(Guid player, HashSet<Guid> connected,
        Func<StatusDeploymentOrder, DeploymentPreview>? previewDeployment = null)
    {
        var seat = SeatOf(player);
        return SkirmishOpening.ForViewer(this, seat).Project(seat, connected, previewDeployment);
    }

    private TableView Project(string? seat, HashSet<Guid> connected,
        Func<StatusDeploymentOrder, DeploymentPreview>? previewDeployment)
    {
        var visibleTokens = Board.Story is null ? TokenFaces.View(this, seat) : StoryVisibility.Tokens(this, seat);
        var tokens = visibleTokens.Select(token => token with
        {
            AttackRules = null, FaceAudience = null, Incapacitated = token.IsIncapacitated,
            AttackTargetId = token is { FaceUp: true, AttackTargetId: { } id }
                && Board.Tokens.Any(t => t.Id == id && t.FaceUp && t.Health.HasValue
                    && (Board.Story is null || StoryVisibility.CanSeeToken(Board.Story, id, seat))) ? id : null
        }).ToArray();
        var hasUnrevealedReserves = seat != "p1" && Board.Story?.UnrevealedReserveGroups.Count > 0;
        IReadOnlyList<GroupView> groups = hasUnrevealedReserves
            ? Board.Groups.Where(group => StoryVisibility.CanSeeGroup(Board, group.Id, seat)).ToArray() : Board.Groups;
        IReadOnlyList<FigureView> figures = hasUnrevealedReserves
            ? Board.Figures.Where(figure => StoryVisibility.CanSeeGroup(Board, figure.GroupId, seat)).ToArray() : Board.Figures;
        if (Board.Story is not null && (PendingBatch?.PendingMissionStart?.Timing == RuleTiming.MissionStart
            || Board.Story.StartAfterHeroPlacement is not null))
            new StoryEngine(this, Board, Seq).PreviewHeroBonuses(ref groups, ref figures);
        if (Board.Story is { TokenGroupAttachments.Count: > 0 } story)
        {
            var counts = story.TokenGroupAttachments.Where(item => StoryVisibility.CanSeeToken(story, item.Key, seat))
                .ToLookup(item => item.Value);
            groups = groups.Select(group => counts.Contains(group.Id)
                ? group with { AttachedTokenCount = counts[group.Id].Count() } : group).ToArray();
        }
        groups = groups.Select(group =>
        {
            var display = GroupDisplay.Group(Board, group);
            return (display == group.Label ? group : group with { DisplayLabel = display }) with
            {
                SecretMarkers = SecretGroupMarker.View(Board, group, seat)
            };
        }).ToArray();
        var visibleFigureIds = figures.Select(figure => figure.Id).ToHashSet();
        var projectedTokens = tokens.Select(token => token with
        {
            CarrierFigureId = Board.Interaction.Carriers.TryGetValue(token.Id, out var carrierId)
                && visibleFigureIds.Contains(carrierId) ? carrierId : null,
            // 本任务能拾取的标记按任务标记显示。看不到正面的没有定义编号，不会套用。
            Kind = SkirmishCarry.Rule(this, Board, token.DefId)?.Interact == true ? "objective" : token.Kind
        }).ToArray();
        var manualCardDefIds = (Package.Effects ?? [])
            .Where(effect => effect.Fallback == "manual" && effect.Source.Kind == "card")
            .Select(effect => effect.Source.Ref).ToHashSet();
        var visibleGroups = groups.Select(group => group.Id).ToHashSet();
        var zones = Board.Zones.Select(zone => zone.View(seat, Board.Interaction.ExhaustedCardIds, manualCardDefIds, visibleGroups)).ToArray();
        if (seat is "p1" or "p2" && Board.Effects.CommandLoans.Count > 0)
        {
            var hand = Array.FindIndex(zones, zone => zone.Id == $"{seat}-hand");
            var ids = CommandPlay.BorrowedCards(this, Board, seat).Select(card => card.Id).ToArray();
            if (hand >= 0 && ids.Length > 0)
                zones[hand] = zones[hand] with { BorrowedCommandIds = ids };
        }
        var rolls = Board.Rolls.Where(roll => StoryVisibility.CanSeeRoll(Board, roll, seat))
            .Select(roll =>
            {
                if (!roll.Applied && seat is not null && PendingBatch is { Choice: not null } pending)
                    roll = BoardActions.ProjectRoll(this, pending, roll, seat);
                return roll with { Seed = null, TargetInstanceId = null, TargetAudience = null, Steps = roll.Steps?.For(seat) };
            }).ToArray();
        var log = StoryVisibility.Log(this, seat, rolls.Select(roll => roll.Id).ToHashSet());
        // 两个窗口共用一次试算，动作的可选组和面板上的价格必须一致。
        var deployment = seat == "p1" && Mode == "campaign" && previewDeployment is not null
            && (Board.Phase == BoardState.StatusPhase || Board.Story?.DeploymentWindowOpen == true)
            && Board.Story?.ResultId is null && CampaignTaskStatus != SettledTask
            ? StatusDeployment.View(this, previewDeployment) : null;
        var storyView = StoryVisibility.View(this, seat);
        var action = ActionProjection.Create(this, seat, deployment, storyView);
        var undo = UndoSteps(seat).ToArray();
        var pending = figures.FirstOrDefault(figure => PendingBatch?.PendingDefeats.Contains(figure.Id) != true
            && FigureDamage.CanConfirmDefeat(this, Board, figure));
        var projectedFigures = figures.Select(figure =>
        {
            var display = GroupDisplay.Figure(Board, figure);
            var unit = Package.Units.FirstOrDefault(definition => definition.Id == figure.UnitDefId);
            return figure with
            {
                DisplayLabel = display == figure.Label ? null : display,
                EffectHealthDelta = 0,
                EffectHealthInherited = false,
                Evacuated = Board.Story?.EvacuatedFigures.Contains(figure.Id) == true,
                Mobile = EffectRuntime.IsMobile(Board, figure),
                // 旧存档可能留有缺少单位定义的在场棋子。
                Endurance = unit is null ? null : ActionEngine.Endurance(this, Board, figure),
                Speed = MissionInteractions.IsOnBoard(figure) && unit is not null
                    ? ActionEngine.Speed(this, Board, figure, unit) : null
            };
        }).ToArray();
        return new(RoomId, Code, Name, Mode, Package.Id, ScenarioId, Seq, Board.Round, Board.Initiative,
            seat, SeatViews(connected), DoorObjects.MapView(Board, DoorObjects.Groups(this, Board)), groups, projectedFigures, projectedTokens,
            zones, Board.Trackers.Where(tracker => StoryVisibility.CanSeeTracker(this, tracker, seat))
                .Select(tracker => tracker with { Value = EffectRuntime.TrackerValue(Board, tracker.Id) }).ToArray(), rolls, log, Chat, CampaignId, CampaignTaskStatus, storyView,
            CampaignVersion ?? (CampaignId is null ? null : 0), Board.Activation, pending is null ? null : new(pending.Id))
        {
            FreeSetup = FreeSetup,
            SkirmishReadySeats = Board.SkirmishReadySeats,
            // 直接读取同分比较的账本。附属在击败时已解除，不能从结局棋盘重算。
            SkirmishResult = Board.SkirmishResult is { } result && Board.SkirmishDefeatedCosts is { } costs
                ? result with { DefeatedCosts = new(costs.GetValueOrDefault("p1"), costs.GetValueOrDefault("p2")) }
                : Board.SkirmishResult,
            TokenPools = SkirmishTokens.View(this),
            Doors = SkirmishDoors.View(this, Board),
            Phase = Board.Phase,
            // 阶段开始的待选还没结清，保持原有操作权限和威胁结算时点。
            ThreatPerRound = ModePreset.ThreatPerRound(this),
            StatusStarting = Board.Story?.StatusStartPending == true || Board.PreparingStatusDeployment,
            StatusEnding = Mode == "campaign" && Board.Story?.ResultId is null
                && (Board.Story is null ? PendingBatch?.RoundEndPending == true
                    : Board.Story.AdvanceAfterRoundEnd || PendingBatch?.Choice?.HandlerId == StoryEngine.ExtraActivationChoice),
            ActivationTurn = BoardActions.ActivationTurn(Board),
            Action = action with
            {
                Available = Board.SkirmishReadySeats is not null ? action.Available : Board.SkirmishResult is not null ? [] : [.. action.Available, .. EffectRuntime.Options(this, seat, action)],
                Notices = Board.Effects.Notices.Where(notice => notice.Seat == seat)
                    .Select(notice => new ActionNoticeView(notice.Id, notice.Text)).ToArray()
            },
            MovementLinks = StoryMovementLinks.View(this),
            UndoRequest = seat is null ? null : UndoRequest,
            UndoResult = seat is not null && seat == UndoResultSeat ? UndoResult : null,
            UndoTarget = undo.FirstOrDefault()?.ViewFor(seat!),
            UndoPoints = undo.Select(step => new UndoPointView(step.TargetId, step.Seq,
                StoryVisibility.Allows(step.Audience, seat) ? step.Seat : null)).ToArray(),
            StatusDeployment = deployment
        };
    }

    public Dictionary<string, SeatView> SeatViews(HashSet<Guid> connected) =>
        Seats.ToDictionary(pair => pair.Key, pair => new SeatView(pair.Value.Label,
            pair.Value.PlayerId is { } id ? "seat-" + Convert.ToHexStringLower(SHA256.HashData(id.ToByteArray())) : null,
            pair.Value.Nickname,
            pair.Value.PlayerId is { } player && connected.Contains(player)));

    public static RoomState Create(CreateRoom request, PackageDef package, ScenarioDef scenario, string code, CampaignStory? story)
    {
        var campaign = request.Mode == "campaign";
        var map = package.Maps.Single(map => map.Id == scenario.MapId);
        var board = new BoardState(map with { Edges = [.. map.Edges] }, 1, campaign ? "p2" : "p1")
        {
            SkirmishReadySeats = !campaign && !request.FreeSetup
                && (scenario.SkirmishMissionDecks is not null || scenario.HasSkirmishZones()) ? [] : null,
            Zones = CreateZones(),
            Trackers = [.. ModePreset.Trackers(request.Mode), .. SkirmishTrackers.For(scenario)],
            SkirmishScenarioId = !campaign && scenario.SkirmishMissionDecks is not null ? scenario.Id : null,
            Tokens = ScenarioTokens(package, scenario), TokenPools = SkirmishTokens.Pools(scenario)
        };

        DoorObjects.Initialize(board, scenario.Doors ?? []);
        var room = new RoomState(NewId(), code, request.Name.Trim(), request.Mode, package, scenario.Id, DateTimeOffset.UtcNow,
            new()
            {
                ["p1"] = new(story is null ? campaign ? "指挥官" : "红方" : ContentName.Display(story.Book.Sides.P1.Name, story.Book.Sides.P1.NameZh)),
                ["p2"] = new(story is null ? campaign ? "英雄方" : "蓝方" : ContentName.Display(story.Book.Sides.P2.Name, story.Book.Sides.P2.NameZh))
            }, board)
        {
            FreeSetup = !campaign && request.FreeSetup,
            CampaignId = request.CampaignId,
            MissionId = story is null ? null : request.MissionId,
            CampaignTaskStatus = request.CampaignId is null ? null : ActiveTask
        };
        return story is null ? room : room.WithOwners(story.Players);
    }

    // 选任务和撤销都从同一份桌面快照恢复场景，避免地图已换、规则来源仍指向旧任务。
    internal RoomState WithBoard(BoardState board) =>
        this with { Board = board, ScenarioId = board.SkirmishScenarioId ?? ScenarioId };

    internal static List<TokenView> ScenarioTokens(PackageDef package, ScenarioDef scenario, RuleBatchContext? rules = null)
    {
        var definitions = package.Tokens.ToDictionary(token => token.Id);
        var placements = scenario.Tokens.Where(token => token.Audience is null or "all").ToArray();
        var tokens = placements.Select(token =>
        {
            var definition = definitions[token.DefId];
            var label = ScenarioToken.Label(definition, token.Name, token.NameZh);
            var instance = new TokenView(NewId(), definition.Id, label, definition.Color, token.X, token.Y, token.FaceUp ?? true, token.Zone)
            {
                BackImage = definition.BackImage,
                BackColor = definition.BackColor
            };
            return AttackableOptions.Initialize(instance, AttackableOptions.Read(token.Attackable, definition.Attackable));
        }).ToList();
        LinkAttackTargets(placements, tokens);
        tokens.AddRange(SkirmishTokens.PlaceRandom(package, scenario, rules));
        return tokens;
    }

    internal static void LinkAttackTargets(ScenarioToken[] placements, List<TokenView> tokens)
    {
        // 初始摆放顺序与实例一一对应。绑定实例后，即使同名标记重放也不继承旧目标格。
        for (var i = 0; i < placements.Length; i++)
            if (placements[i].AttackTargetRef is { } reference)
            {
                var target = Array.FindIndex(placements, t => t.Ref == reference);
                tokens[i] = tokens[i] with { AttackTargetId = tokens[target].Id };
            }
    }

    internal static List<ZoneState> CreateZones() =>
        (from seat in new[] { "p1", "p2" }
         from zone in new[] { ("deck", "牌库", "none"), ("hand", "手牌", "owner"),
             ("discard", "弃牌堆", "all"), ("play", "场上", "all") }
         select new ZoneState($"{seat}-{zone.Item1}", seat, zone.Item1, zone.Item2, zone.Item3, [])).ToList();

    public static string NewId() => ReplayRandom.NewInstanceId();
}

internal sealed record CreateRoom(string Name, string Mode, string? PackageId, string? ScenarioId,
    string? CampaignId = null, string? MissionId = null, int? Version = null, bool FreeSetup = false);
internal sealed record UndoSnapshot(
    string BatchId, long Seq, BoardState Board, string? Audience = null, OwnedCard? DiscardedAgenda = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuleBatch? PendingBatch { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Seat { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UndoId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanReselect { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BoardState? ScoreBaseline { get; init; }

    [JsonIgnore]
    public string TargetId => UndoId ?? (string.IsNullOrEmpty(BatchId) ? $"legacy-{Seq}" : BatchId);

    public UndoTargetView ViewFor(string seat) => Seat is not null && StoryVisibility.Allows(Audience, seat)
        ? new(TargetId, Seat, BatchId, Seq)
        : new(TargetId);
}
internal sealed record RequestReplay(string Id, Guid PlayerId, TableResult Result);
internal sealed record RoomSummary(
    string RoomId, string Code, string Name, string Mode, string PackageId,
    Dictionary<string, SeatView> Seats, DateTimeOffset UpdatedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CampaignId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CampaignTaskStatus,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Finished);
