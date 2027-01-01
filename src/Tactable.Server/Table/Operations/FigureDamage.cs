using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record FigureDefeatEvent(
    string FigureId, string GroupId, string Seat, FigureDefeatKind Kind, bool EndActivation, Cell? TokenDropOrigin,
    Cell[]? Cells = null, string? Audience = null, int? ActivationTokens = null, bool LastInGroup = false,
    AttackDef? Attack = null, string? SourceFigureId = null, string[]? Observers = null, string[]? Tags = null,
    string[]? Carried = null);

internal sealed record FigureConditionState
{
    public Dictionary<string, Dictionary<string, string>> Instances { get; init; } = [];
    public Dictionary<string, HashSet<string>> ImmuneByCategory { get; init; } = [];
    public HashSet<string> ImmuneFigureIds { get; init; } = [];
    public HashSet<string> DamageImmuneFigureIds { get; init; } = [];
}

internal static class FigureDamage
{
    internal const string DefeatContinuation = "figure.completeDefeat";

    internal static FigureView ApplyDamage(RuleBatchContext context, string figureId, int amount,
        string? audience = null, bool fromInteractionCheck = false, string? sourceFigureId = null,
        bool halfVictoryPoints = false, bool directDefeat = false, string? primaryAttackSeat = null,
        string attackReason = "effect", string? attackId = null, bool reported = false, DamageCause cause = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        var figure = RequireFigure(context.Board, figureId);
        if (amount == 0 || !CanSufferDamage(context.Board, figure, context.Room.Package, fromInteractionCheck, primaryAttackSeat))
            return figure;

        var suffered = CappedDamage(figure, context.Room.Package, amount);
        if (suffered > 0 && !directDefeat && !reported)
            context.Note(cause.Change(suffered, figureId, sourceFigureId) with
            {
                SourceAudience = StoryVisibility.Intersect(cause.Audience, audience)
            });
        if (suffered > 0 && audience is null)
            BoardActions.NoteAttackChange(context.Board, figureId, steps => steps with
            {
                Others = [.. steps.Others, new(figureId, GroupDisplay.InSentence(context.Room, context.Board, figure), suffered, attackReason)]
            }, attackId, secondaryOnly: true);
        return ResolveDamage(context, figure, figure with { Damage = checked(figure.Damage + suffered) },
            audience, suffered > 0 ? sourceFigureId : null, halfVictoryPoints, suffered > 0 && !directDefeat,
            primaryAttackSeat is null ? null : attackId);
    }

    internal static int SufferedDamage(BoardState board, FigureView figure, PackageDef package, int amount,
        bool fromInteractionCheck = false, string? primaryAttackSeat = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        return CanSufferDamage(board, figure, package, fromInteractionCheck, primaryAttackSeat) ? CappedDamage(figure, package, amount) : 0;
    }

    private static int CappedDamage(FigureView figure, PackageDef package, int amount) =>
        Math.Min(amount, Math.Max(0, FigureRules.CurrentHealth(figure, Unit(package, figure)) - figure.Damage));

    // 同一批操作可能先移动或负伤，再结算伤害。按此时的底座和门墙判定。
    private static bool ProtectedByHero(BoardState board, FigureView figure, PackageDef package)
    {
        if (board.Story is not { } story || story.GroupStats.GetValueOrDefault(figure.GroupId)?.ProtectedByHealthyHero != true
            || figure.X is null || figure.Y is null || figure.Defeated)
            return false;
        var geometry = TableGeometry.For(board, package);
        return board.Figures.Any(other => other.Id != figure.Id && story.HeroGroups.Contains(other.GroupId)
            && other.X is not null && other.Y is not null && !other.Defeated && !other.IsWithdrawn && !other.IsWounded
            && geometry.IsAdjacent(MeasureTarget.ForFigure(figure.Id), MeasureTarget.ForFigure(other.Id)));
    }

    internal static void NoteImmunity(RuleBatchContext context, string id, int amount, string? audience)
    {
        if (amount > 0 && context.Board.FigureConditions.DamageImmuneFigureIds.Contains(id))
            context.Note(new("ruling", id, Amount: amount, Audience: audience) { Subject = "damage", Reason = "immune" });
    }

    internal static bool CanSufferDamage(BoardState board, FigureView figure, PackageDef package,
        bool fromInteractionCheck = false, string? primaryAttackSeat = null) =>
        !figure.IsIncapacitated
        && (AllowsNeutralDamage(board, figure) || FigureRules.AllowsNeutralAttack(board, figure, primaryAttackSeat))
        && !board.FigureConditions.DamageImmuneFigureIds.Contains(figure.Id)
        && (fromInteractionCheck || AllowsOrdinaryDamage(board, figure))
        && !ProtectedByHero(board, figure, package);

    internal static bool AllowsOrdinaryDamage(BoardState board, FigureView figure) =>
        board.Story?.GroupStats.GetValueOrDefault(figure.GroupId)?.InteractionDamageOnly != true;

    internal static bool AllowsNeutralDamage(BoardState board, FigureView figure) =>
        figure.Owner != "neutral"
        || board.Story?.GroupStats.GetValueOrDefault(figure.GroupId)?.AllowNeutralDamage == true;

    internal static bool AllowsDamageRecovery(RoomState room, BoardState board, FigureView figure, string? cardDefId = null) =>
        board.Story?.GroupStats.GetValueOrDefault(figure.GroupId)?.NoDamageRecovery != true
        && !(HeroRecoveryLimit(room, board, figure) is { } limit && !limit.CardDefIds.Contains(cardDefId))
        && !EffectRuntime.DamageRecoveryBlocked(room, board, figure);

    private static StoryDamageRecoveryLimit? HeroRecoveryLimit(RoomState room, BoardState board, FigureView figure) =>
        board.Story?.HeroGroups.Contains(figure.GroupId) == true
        && room.Package.Scenarios.FirstOrDefault(item => item.Id == room.ScenarioId)?.Script?.HeroDamageRecoveryLimit is { } limit
        && board.Round > limit.ThroughRound ? limit : null;

    // cardDefId 填治疗来自哪张牌。有的任务后期只有指定的牌还能给英雄治伤。
    internal static FigureView RecoverDamage(RuleBatchContext context, string figureId, int amount, string? cardDefId = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        var figure = RequireFigure(context.Board, figureId);
        var recovered = AllowsDamageRecovery(context.Room, context.Board, figure, cardDefId)
            ? Store(context.Board, figure with { Damage = Math.Max(0, figure.Damage - amount) }) : figure;
        context.NoteFigure(figure, recovered);
        return recovered;
    }

    internal static FigureView RestoreHeroFace(RuleBatchContext context, FigureView figure, int? remainingHealth,
        string? audience)
    {
        var unit = Unit(context.Room.Package, figure);
        // 保留负伤前随棋子携带的生命加成，换回健康面的基础生命。
        var bonus = checked(FigureRules.CurrentHealth(figure, unit) - FigureRules.CurrentFace(unit, true).Health);
        var health = checked(unit.Health + bonus);
        if (health <= 0)
            throw new OperationError("英雄健康面生命上限必须大于零");

        var healthy = figure with
        {
            Health = figure.Health is null ? null : health,
            Flags = new Dictionary<string, bool>(figure.Flags) { ["wounded"] = false }
        };
        var restored = Store(context.Board, healthy with
        {
            Strain = Math.Min(figure.Strain, Endurance(context.Room, context.Board, healthy) ?? figure.Strain)
        });
        return remainingHealth is { } limitHealth && limitHealth < health
            ? ApplyDamage(context, restored.Id, health - limitHealth, audience)
            : restored;
    }

    internal static void RecoverFromStory(BoardState board, FigureView figure)
    {
        // 剧情明确要求恢复，普通治疗仍不作用于失能棋子。
        if (figure.IsIncapacitated)
        {
            var flags = new Dictionary<string, bool>(figure.Flags);
            flags.Remove("incapacitated");
            figure = figure with { Flags = flags };
            ActionEngine.SetActivationLimits(board, figure, null);
        }
        Store(board, figure with { Damage = 0 });
    }

    internal static FigureView AdjustFromStory(RuleBatchContext context, FigureView figure, int damage, int strain,
        string[] added, string[] removed, string? audience)
    {
        var board = context.Board;
        var room = context.Room;
        var before = figure;
        DamageCause cause = new("rule");
        if (!figure.IsIncapacitated)
        {
            var damageImmune = board.FigureConditions.DamageImmuneFigureIds.Contains(figure.Id);
            // 同一次剧本调整的伤害与溢出疲劳在同一面结算，只检查一次击败。
            var adjustment = damage < 0
                ? (AllowsDamageRecovery(room, board, figure) ? damage : 0)
                : SufferedDamage(board, figure, room.Package, damage);
            figure = figure with { Damage = Math.Max(0, figure.Damage + adjustment) };
            if (strain > 0)
            {
                var beforeStrain = figure.Damage;
                figure = ChangeStrain(room, board, figure, StrainMode.Suffer, strain,
                    damageImmune ? 0 : SufferedDamage(board, figure, room.Package, int.MaxValue), context, audience);
                // 剧本直接扣血与疲劳溢出合记时，不能给整笔标一个来路。
                if (figure.Damage > beforeStrain && Endurance(room, board, figure) is not null)
                    cause = beforeStrain > before.Damage ? default : new("overflow");
            }
            else if (strain < 0)
                figure = figure with { Strain = Endurance(room, board, figure) is { } limit
                    ? Math.Max(0, Math.Min(figure.Strain, limit) + strain) : 0 };
        }

        figure = ResolveStrain(context, before, figure, audience);
        var conditions = Conditions(board, figure);
        if (!figure.IsIncapacitated)
            foreach (var id in added.Where(id => !ConditionBlocked(room, board, figure, id)))
                conditions = ConditionEngine.Add(conditions, new(id, RoomState.NewId()));
        figure = SetConditions(board, figure, conditions.Where(condition => !removed.Contains(condition.Id)
            || FigureConditionHooks.Retained(board, room.Package, figure, condition.Id)).ToArray());
        context.NoteFigure(before, figure, audience, cause: cause);
        if (figure.Damage > before.Damage || damage > 0 && CanSufferDamage(board, figure, room.Package))
            ResolveDamage(context, before, figure, audience);
        // 按本次调整后的数值记账，避免击败翻面清零被写成恢复。
        return figure;
    }

    internal static FigureView ChangeStrain(RuleBatchContext context, string figureId, StrainMode mode, int amount) =>
        ChangeStrain(context, figureId, mode, amount, out _);

    internal static FigureView ChangeStrain(RuleBatchContext context, string figureId, StrainMode mode, int amount,
        out int damageSuffered, string? audience = null, string? sourceFigureId = null, string? conditionId = null,
        DamageCause cause = default)
    {
        var figure = RequireFigure(context.Board, figureId);
        damageSuffered = 0;
        if (figure.IsIncapacitated)
            return figure;
        var damageCapacity = mode == StrainMode.Suffer ? SufferedDamage(context.Board, figure, context.Room.Package, int.MaxValue) : (int?)null;
        var changed = ChangeStrain(context.Room, context.Board, figure, mode, amount, damageCapacity, context, audience);
        changed = ResolveStrain(context, figure, changed, audience);
        if (changed.Damage > figure.Damage)
        {
            if (conditionId is not null)
                cause = new("condition", conditionId);
            else if (cause.Reason != "condition" && Endurance(context.Room, context.Board, figure) is not null)
                cause = new("overflow", Audience: cause.Audience);
        }
        context.NoteFigure(figure, changed, audience, sourceFigureId, conditionId, cause: cause);
        // 负伤或击败会重置棋子的伤害，先保留本次实际承受量。
        damageSuffered = Math.Max(0, changed.Damage - figure.Damage);
        return damageSuffered > 0 ? ResolveDamage(context, figure, changed, audience, sourceFigureId) : Store(context.Board, changed);
    }

    // 规则参考手册第 23 页。支付也算承受，转为伤害的部分不算。翻面前按本次实际增加量响应一次。
    private static FigureView ResolveStrain(RuleBatchContext context, FigureView before, FigureView after, string? audience)
    {
        var amount = after.Strain - before.Strain;
        if (amount <= 0)
            return after;
        var visibility = StoryVisibility.Intersect(audience, Audience(context.Board, before.Id));
        EffectRuntime.Enqueue(context, RuleTiming.FigureStrainSuffered, $"strain:{RoomState.NewId()}",
            new(before.Owner, before.Id, Values: EffectRuntime.Fields(("strain.figure", before.Id),
                ("strain.amount", amount), ("strain.audience", visibility))));
        return CampaignSupply.StoreStrain(context.Room, context.Board, context, before, after);
    }

    // 只算承受这些疲劳会转成多少伤害，不改局面。
    internal static int StrainDamage(RoomState room, BoardState board, FigureView figure, int amount) =>
        ChangeStrain(room, board, figure, StrainMode.Suffer, amount,
            SufferedDamage(board, figure, room.Package, int.MaxValue)).Damage - figure.Damage;

    // 手动修正保留待确认流程。规则效果走带批次的重载。
    internal static FigureView AdjustStrain(RoomState room, BoardState board, RuleBatchContext? rules,
        FigureView figure, StrainMode mode, int amount)
    {
        var damageCapacity = mode == StrainMode.Suffer ? SufferedDamage(board, figure, room.Package, int.MaxValue) : (int?)null;
        var changed = ChangeStrain(room, board, figure, mode, amount, damageCapacity, rules);
        return Store(board, CampaignSupply.StoreStrain(room, board, rules, figure, changed));
    }

    internal static string NoEnduranceText(int amount) => $"没有耐力，{amount} 点疲劳按伤害算";

    private static FigureView ChangeStrain(RoomState room, BoardState board, FigureView figure, StrainMode mode, int amount,
        int? damageCapacity, RuleBatchContext? rules = null, string? audience = null)
    {
        // 没有耐力的棋子受疲劳会直接变成伤害，剧情免疫须在换算前拦下。
        if (mode == StrainMode.Suffer && board.Story?.GroupStats.GetValueOrDefault(figure.GroupId)?.StrainImmune == true)
            return figure;
        var endurance = Endurance(room, board, figure);
        try
        {
            var changed = FigureRules.ChangeStrain(figure, endurance, mode, amount, damageCapacity);
            // 规则参考手册第 23、25 页。翻面前按实际增加的伤害记，纯预估没有批次。
            if (rules is not null && changed.Damage > figure.Damage)
            {
                var damage = changed.Damage - figure.Damage;
                var reason = endurance is null ? NoEnduranceText(damage)
                    : damage < amount ? $"疲劳已满，其中 {damage} 点改扣生命" : $"疲劳已满，{damage} 点改扣生命";
                rules.Log("figure.strain", $"{GroupDisplay.InSentence(rules.Room, board, figure)}{reason}",
                    StoryVisibility.Intersect(audience, Audience(board, figure.Id)));
            }
            if (changed.Damage < figure.Damage && !AllowsDamageRecovery(room, board, figure))
                changed = changed with { Damage = figure.Damage };
            return endurance is null ? changed with { Strain = 0 } : changed;
        }
        catch (InvalidOperationException error)
        {
            throw new OperationError(error.Message);
        }
    }

    internal static FigureView Rest(RoomState room, BoardState board, FigureView figure, bool recoverDamage)
    {
        try
        {
            return Store(board, FigureRules.Rest(figure, Endurance(room, board, figure),
                recoverDamage && AllowsDamageRecovery(room, board, figure)));
        }
        catch (InvalidOperationException error)
        {
            throw new OperationError(error.Message);
        }
    }

    internal static FigureView AddCondition(RuleBatchContext context, string figureId, string conditionId)
    {
        var figure = RequireFigure(context.Board, figureId);
        if (!context.Room.Package.Conditions.Any(condition => condition.Id == conditionId))
            throw new OperationError("找不到状态");
        if (figure.IsIncapacitated || figure.Conditions.Contains(conditionId)
            || ConditionBlocked(context.Room, context.Board, figure, conditionId))
            return figure;
        var changed = SetConditions(context.Board, figure,
            ConditionEngine.Add(Conditions(context.Board, figure), new(conditionId, RoomState.NewId())));
        context.NoteFigure(figure, changed);
        return changed;
    }

    internal static bool ConditionBlocked(RoomState room, BoardState board, FigureView figure, string conditionId) =>
        board.FigureConditions.ImmuneFigureIds.Contains(figure.Id)
        || room.Package.Conditions.FirstOrDefault(condition => condition.Id == conditionId)?.Category is { } category
            && (board.FigureConditions.ImmuneByCategory.GetValueOrDefault(category)?.Contains(figure.Id) == true
                || EffectRuntime.ConditionBlocked(room, board, figure, conditionId, category));

    internal static FigureView RemoveCondition(RuleBatchContext context, string figureId, string conditionId)
    {
        var figure = RequireFigure(context.Board, figureId);
        if (FigureConditionHooks.Retained(context.Board, context.Room.Package, figure, conditionId))
            return figure;
        var changed = SetConditions(context.Board, figure, Conditions(context.Board, figure)
            .Where(condition => condition.Id != conditionId).ToArray());
        context.NoteFigure(figure, changed);
        return changed;
    }

    private static bool HasLethalDamage(FigureView figure, PackageDef package) =>
        !figure.IsIncapacitated && package.Units.FirstOrDefault(unit => unit.Id == figure.UnitDefId) is { } unit
        && DamageEngine.IsDefeatPending(figure, unit);

    internal static bool CanConfirmDefeat(RoomState room, BoardState board, FigureView figure) =>
        HasLethalDamage(figure, room.Package) && !DefeatDeferred(room, board, figure);

    private static bool DefeatDeferred(RoomState room, BoardState board, FigureView figure) =>
        (figure.IsWounded || !IsHero(room, board, figure)) && EffectRuntime.DefeatDeferred(room, board, figure);

    internal static void RecheckHealthLoss(RuleBatchContext context, FigureView before)
    {
        var package = context.Room.Package;
        if (!HasLethalDamage(before, package)
            && context.Board.Figures.Find(item => item.Id == before.Id) is { X: not null, Y: not null } after
            && HasLethalDamage(after, package))
            ResolveDamage(context, before, after, Audience(context.Board, after.Id));
    }

    internal static void RecheckDeferredDefeat(RuleBatchContext context, string figureId)
    {
        if (context.Board.Effects.DeferredDefeats.Remove(figureId, out var deferred)
            && context.Board.Figures.Find(item => item.Id == figureId) is { X: not null, Y: not null } figure
            && HasLethalDamage(figure, context.Room.Package))
            ResolveDamage(context, figure, figure, deferred.Audience, deferred.SourceFigureId,
                deferred.HalfVictoryPoints, deferred.FromDamage, deferred.PrimaryAttackId);
    }

    internal static bool IsHero(RoomState room, BoardState board, FigureView figure) =>
        room.Mode == "campaign" && figure.Owner == "p2"
        && (board.Story?.HeroGroups.Contains(figure.GroupId) ?? Unit(room.Package, figure).Strain is not null);

    internal static int? Endurance(RoomState room, BoardState board, FigureView figure)
    {
        if (FigureRules.Endurance(figure, Unit(room.Package, figure), IsHero(room, board, figure)) is not { } endurance)
            return null;
        if (figure.IsWounded)
        {
            var bonus = CampaignSupply.Bonuses(room, board, figure).Sum(item => (long)item.WoundedEndurance);
            endurance = (int)Math.Min(int.MaxValue, endurance + bonus);
        }
        return EffectRuntime.AdjustStat(board, figure.Id, "strain", endurance);
    }

    internal static string? Audience(BoardState board, string figureId) =>
        StoryVisibility.CanSeeFigure(board, figureId, null) ? null : "p1";

    private static FigureView ResolveDamage(RuleBatchContext context, FigureView before, FigureView after,
        string? audience = null, string? sourceFigureId = null, bool halfVictoryPoints = false,
        bool? fromDamage = null, string? primaryAttackId = null)
    {
        // 直接击败也借用满伤流程。只有实际承受致命伤害才提供手牌响应。
        var suffered = fromDamage ?? after.Damage > before.Damage;
        var increased = suffered && after.Damage > before.Damage;
        if (increased)
            BoardActions.QueueDamageDrop(context, before, after.Damage - before.Damage);
        Store(context.Board, after);
        // 只算这一次实际增加的伤害。致命时先响应受伤，再进入击败流程。
        if (increased)
            EffectRuntime.Enqueue(context, RuleTiming.FigureDamageSuffered, $"damage:{RoomState.NewId()}",
                new(before.Owner, before.Id, Values: EffectRuntime.Fields(("damage.figure", before.Id),
                    ("damage.figure.owner", before.Owner),
                    ("damage.amount", after.Damage - before.Damage),
                    ("damage.audience", StoryVisibility.Intersect(audience, Audience(context.Board, before.Id))))));
        if (!HasLethalDamage(after, context.Room.Package) || context.PendingDefeats.Contains(after.Id))
            return after;

        var deferred = context.Board.Effects.DeferredDefeats;
        if (DefeatDeferred(context.Room, context.Board, after))
        {
            if (increased && !deferred.ContainsKey(after.Id))
                context.Note(new("ruling", after.Id, Audience: audience)
                {
                    Subject = "defeat", Reason = "defer", Until = "activationEnd"
                });
            // 记住致命伤害的来源，激活结束时沿用同一次击败的归属。
            if (after.Damage > before.Damage)
                deferred[after.Id] = new(audience, sourceFigureId, halfVictoryPoints, suffered, primaryAttackId);
            else
                deferred.TryAdd(after.Id, new(audience, sourceFigureId, halfVictoryPoints, suffered, primaryAttackId));
            return after;
        }
        deferred.Remove(after.Id);
        if (context.Room.Mode == "skirmish")
            context.RecordLethalDamage(after.Id);
        // 英雄第一次被击败只翻到负伤面，用单独的时点，免得只针对退场的替代效果提前生效。
        var timing = after.IsWounded || !IsHero(context.Room, context.Board, after)
            ? RuleTiming.FigureBeforeDefeat : RuleTiming.FigureBeforeWound;
        var visibility = StoryVisibility.Intersect(audience, Audience(context.Board, after.Id));
        // 记录造成最后一点伤害的来源，待选和重连后仍用这枚棋子。
        var window = new EffectWindow(visibility ?? after.Owner, FigureId: after.Id,
            Values: EffectRuntime.Fields(("defeat.audience", visibility), ("defeat.source", sourceFigureId),
                ("defeat.halfVictoryPoints", halfVictoryPoints), ("defeat.fromDamage", suffered),
                ("defeat.attackId", primaryAttackId)));
        if (context.Enqueue(timing, $"defeat:{after.Id}:{RoomState.NewId()}",
            JsonSerializer.SerializeToElement(window, Database.Json), DefeatContinuation))
        {
            context.PendingDefeats.Add(after.Id);
            return after;
        }
        return Defeat(context, after, audience, sourceFigureId, halfVictoryPoints, primaryAttackId);
    }

    internal static void CompleteDefeat(RuleBatchContext context, RuleTrigger trigger)
    {
        var window = EffectRuntime.ReadWindow(context, trigger);
        var id = window.FigureId!;
        context.PendingDefeats.Remove(id);
        var outputs = EffectRuntime.TakeOutputs(context, trigger.Key);
        if (outputs.FirstOrDefault(output => output.Type == "replaceDefeat" &&
            EffectRuntime.Text(output.Arguments.GetValueOrDefault("targetId")) == id) is { } replacement)
        {
            if (window.Values is { } outcome && outcome.GetValueOrDefault("defeat.fromDamage").ValueKind == JsonValueKind.True)
                context.Note(new("ruling", id, Audience: EffectRuntime.Text(outcome["defeat.audience"]))
                {
                    Subject = "defeat", Reason = "replace", SourceLabel = replacement.Source?.For(null)?.Label
                });
            return;
        }

        var figure = context.Board.Figures.Find(item => item.Id == id);
        var values = window.Values!;
        if (figure is not null && CanConfirmDefeat(context.Room, context.Board, figure))
            Defeat(context, figure, EffectRuntime.Text(values["defeat.audience"]),
                EffectRuntime.Text(values.GetValueOrDefault("defeat.source")),
                values.GetValueOrDefault("defeat.halfVictoryPoints").ValueKind == JsonValueKind.True,
                EffectRuntime.Text(values.GetValueOrDefault("defeat.attackId")));
    }

    private static FigureView Defeat(RuleBatchContext context, FigureView figure, string? audience,
        string? sourceFigureId, bool halfVictoryPoints, string? primaryAttackId)
    {
        if (SetAsideInsteadOfDefeat(context.Room, context.Board, figure) is { } removed)
        {
            var carried = BoardActions.CarriedTokens(context.Board, figure.Id);
            if (carried.Length > 0)
                BoardActions.QueueCarriedDrop(context, figure, carried);
            context.Log("figure.setAside", $"{GroupDisplay.InSentence(context.Room, context.Board, figure)}放在一旁", audience);
            return removed;
        }
        var tokens = context.Board.Groups.Find(group => group.Id == figure.GroupId)?.ActivationTokens;
        // 同批次的其他击败也会移走遮挡，响应时再测会把原来看不到的棋子算进去。
        var observers = EffectRuntime.InPlay(figure)
            && context.Room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.FigureDefeated)) == true
            ? context.Board.Figures.Where(other => other.Id != figure.Id && EffectRuntime.InPlay(other)
                && EffectRuntime.CanFigureSee(context.Room, context.Board, other, figure))
                .Select(other => other.Id).ToArray()
            : null;
        var result = ResolveDefeat(context.Room, context.Board, figure);
        EnqueueDefeat(context, figure, result, audience, tokens, sourceFigureId, observers, halfVictoryPoints);
        BoardActions.NoteTargetOutcome(context.Board, primaryAttackId, result.Kind.ToString().ToLowerInvariant(),
            StoryVisibility.Intersect(audience, Audience(context.Board, figure.Id)));
        return result.Figure;
    }

    // 弃置留下可补员的空位。不能走击败流程，也不能像暂离那样扣住部署牌。
    internal static void Discard(RuleBatchContext context, FigureView figure)
    {
        var board = context.Board;
        var carried = BoardActions.CarriedTokens(board, figure.Id);
        if (carried.Length > 0)
            BoardActions.QueueCarriedDrop(context, figure, carried);
        RemoveLinkedFigures(board, figure.Id);
        board.FigureConditions.Instances.Remove(figure.Id);
        board.StoredMovementPoints.Remove(figure.Id);
        Store(board, figure with
        {
            X = null, Y = null, Damage = 0, Strain = 0, Conditions = [], Flags = [], Markers = null,
            AwaitingReinforcement = true
        });
        if (GroupAttachments.LastDefeated(board, figure.GroupId))
            GroupAttachments.Return(board, figure.GroupId, context);
        else if (GroupAttachments.OffMap(board, figure.GroupId))
            GroupAttachments.ReturnSupply(board, figure.GroupId, context);
        if (board.Activation is { } active && active.FigureId == figure.Id)
            ActionEngine.EndActivation(context, active);
    }

    // 剧本组暂离不产生击败事件。保留原组和实例，等剧本再次部署。
    internal static FigureView? SetAsideInsteadOfDefeat(RoomState room, BoardState board, FigureView figure)
    {
        if (room.Mode != "campaign" || figure.X is null || figure.Y is null
            || board.Story?.SetAsideOnDefeatGroups.Contains(figure.GroupId) != true)
            return null;
        var index = board.Groups.FindIndex(group => group.Id == figure.GroupId);
        board.Groups[index] = board.Groups[index] with { SetAside = true };
        board.FigureConditions.Instances.Remove(figure.Id);
        board.StoredMovementPoints.Remove(figure.Id);
        GroupAttachments.ReturnSupply(board, figure.GroupId);
        return Store(board, figure with
        {
            X = null, Y = null, Damage = 0, Strain = 0, Conditions = [], Flags = [], Markers = null
        });
    }

    internal static FigureDefeatResult ResolveDefeat(RoomState room, BoardState board, FigureView figure, bool? hero = null)
    {
        FigureDefeatResult result;
        try
        {
            var wounded = figure with { Flags = new Dictionary<string, bool>(figure.Flags) { ["wounded"] = true } };
            result = DamageEngine.ResolveDefeat(figure, Unit(room.Package, figure), hero ?? IsHero(room, board, figure),
                board.Activation?.FigureId, Endurance(room, board, wounded));
        }
        catch (InvalidOperationException error)
        {
            throw new OperationError(error.Message);
        }

        if (result.Kind == FigureDefeatKind.Defeated)
            result = result with { Figure = result.Figure with { Strain = 0 } };
        RemoveLinkedFigures(board, figure.Id);
        Store(board, result.Figure);
        if (result.Kind != FigureDefeatKind.Wounded)
            board.FigureConditions.Instances.Remove(figure.Id);
        if (result.DisableHero)
        {
            DisableHero(board, figure.GroupId);
        }
        if (result.Kind == FigureDefeatKind.Defeated)
            StatusDeployment.RecordDefeatedUniqueGroup(board, room.Package, figure.GroupId);
        return result;
    }

    internal static FigureDefeatResult ForceHeroDefeat(RoomState room, BoardState board, FigureView figure, bool withdraw)
    {
        var flags = new Dictionary<string, bool>(figure.Flags);
        flags.Remove("withdrawn");
        if (withdraw)
            flags["wounded"] = true;
        var damage = Math.Max(figure.Damage, FigureRules.CurrentHealth(figure, Unit(room.Package, figure)));
        return ResolveDefeat(room, board, figure with { Flags = flags, Damage = damage }, hero: true);
    }

    internal static FigureView SetDefeated(RoomState room, BoardState board, FigureView figure, bool defeated)
    {
        var changed = Store(board, figure with { Defeated = defeated, X = null, Y = null });
        if (defeated)
        {
            RemoveLinkedFigures(board, figure.Id);
            StatusDeployment.RecordDefeatedUniqueGroup(board, room.Package, figure.GroupId);
        }
        return changed;
    }

    private static void RemoveLinkedFigures(BoardState board, string defeatedId)
    {
        if (board.Story is not { } story)
            return;
        foreach (var (id, deployment) in story.TemporaryDeployments)
        {
            if (deployment.LinkedFigureId != defeatedId || board.Figures.Find(item => item.Id == id) is not { } figure
                || !story.EvacuatedFigures.Add(id))
                continue;
            // 关联结束是离场，不再次触发击败，也不把携带的物件算成交付。
            BoardActions.DropCarriedTokens(board, figure);
            GroupAttachments.Return(board, figure.GroupId);
            board.StoredMovementPoints.Remove(id);
            Store(board, figure with { X = null, Y = null, EvacuatedRound = board.Round });
            if (board.Activation?.FigureId == id)
                board.Activation = null;
        }
    }

    internal static void RepairLegacyWithdrawals(BoardState board)
    {
        if (board.Story is not { } story)
            return;
        for (var index = 0; index < board.Figures.Count; index++)
        {
            var figure = board.Figures[index];
            if (!figure.IsWithdrawn || !story.HeroGroups.Contains(figure.GroupId))
                continue;

            // 旧房间的退出操作只记录旗标。正常撤离后新发的标记要保留。
            if (!figure.Defeated || figure.X is not null || figure.Y is not null)
                board.Figures[index] = DamageEngine.RemoveFromMap(figure);
            board.FigureConditions.Instances.Remove(figure.Id);
            DisableHero(board, figure.GroupId);
            if (board.Activation?.GroupId == figure.GroupId)
                board.Activation = null;
        }
    }

    private static void DisableHero(BoardState board, string groupId)
    {
        // A 包收到事件后消费激活。这里直接清零，避免通用组更新提前清除激活。
        var index = board.Groups.FindIndex(group => group.Id == groupId);
        if (index >= 0)
            board.Groups[index] = board.Groups[index].WithActivations(0, 0);
        if (board.Story is not null)
            CampaignCards.DisableHero(board, groupId);
    }

    private static void EnqueueDefeat(RuleBatchContext context, FigureView before, FigureDefeatResult result,
        string? audience, int? activationTokens, string? sourceFigureId, string[]? observers, bool halfVictoryPoints)
    {
        if (result.Kind == FigureDefeatKind.Defeated && context.Room.Mode == "skirmish")
        {
            ActionEngine.RecordDefeat(context.Board, before.Owner);
            context.RequestScoreCheck();
        }
        var lastDefeated = result.Kind == FigureDefeatKind.Defeated && GroupAttachments.LastDefeated(context.Board, before.GroupId);
        // 只有实际造成全灭的这次击败能改分。替代击败或先失去其他组员不应影响后续计分。
        if (lastDefeated && context.Room.Mode == "skirmish")
        {
            context.DefeatPointReductions.Remove(before.GroupId);
            context.DoubleVictoryPointGroups.Remove(before.GroupId);
            if (halfVictoryPoints)
                context.HalfVictoryPointGroups.Add(before.GroupId);
            else
                context.HalfVictoryPointGroups.Remove(before.GroupId);
        }
        var release = lastDefeated || result.Kind != FigureDefeatKind.Wounded && GroupAttachments.OffMap(context.Board, before.GroupId);
        // 负伤会翻面，后续响应读的是本次击败前的单位面。
        var faceAttack = FigureRules.CurrentFace(Unit(context.Room.Package, before), before.IsWounded).Attack;
        var attack = faceAttack.Dice.Length > 0 || faceAttack.DiceChoice is not null
            ? new AttackDef(faceAttack.Type, faceAttack.Dice) { DiceChoice = faceAttack.DiceChoice }
            : null;
        var data = new FigureDefeatEvent(before.Id, before.GroupId, before.Owner, result.Kind,
            result.EndActivation, result.TokenDropOrigin, BoardActions.OccupiedCells(context.Board, before), audience,
            activationTokens, lastDefeated, attack, sourceFigureId, observers,
            context.Room.Mode == "skirmish" ? EffectRuntime.FigureTags(context.Room, context.Board, before, includeNotes: false) : null,
            // 标记会先掉到地上，后续响应读的是被击败时带着什么。
            SkirmishCarry.Carried(context.Board, before.Id, null).Select(token => token.DefId).OfType<string>().ToArray()
                is { Length: > 0 } carried ? carried : null);
        var key = $"defeat:{before.Id}:{RoomState.NewId()}";
        var queued = context.Enqueue(RuleTiming.FigureDefeated, key,
            JsonSerializer.SerializeToElement(data, Database.Json), release ? GroupAttachments.ReturnContinuation : null);
        // 离场已清空棋子的标记。剩余标记只在本次击败响应内周转。
        if (queued && result.Kind != FigureDefeatKind.Wounded)
            context.DefeatedMarkers[key] = before.Markers ?? [];
        if (release && !queued)
        {
            if (SkirmishAttachments.Transferable(context, data) is not null)
                context.EnqueueContinuation(GroupAttachments.ReturnContinuation, JsonSerializer.SerializeToElement(data, Database.Json));
            else
                GroupAttachments.AfterDefeat(context.Board, before.GroupId, result.Kind, context);
        }
        context.Log(RuleTiming.FigureDefeated, DescribeDefeat(context.Room, context.Board, result),
            StoryVisibility.Intersect(audience, Audience(context.Board, before.Id)),
            changes: [new(result.Kind == FigureDefeatKind.Wounded ? "wound" : "defeat", before.Id,
                SourceFigureId: sourceFigureId)]);
    }

    internal static string DescribeDefeat(RoomState room, BoardState board, FigureDefeatResult result) => result.Kind switch
    {
        FigureDefeatKind.Wounded => $"{GroupDisplay.InSentence(room, board, result.Figure)}负伤",
        FigureDefeatKind.Withdrawn => $"{GroupDisplay.InSentence(room, board, result.Figure)}退出",
        _ => $"击败 {GroupDisplay.InSentence(room, board, result.Figure)}，移出地图"
    };

    internal static AppliedCondition[] Conditions(BoardState board, FigureView figure)
    {
        board.FigureConditions.Instances.TryGetValue(figure.Id, out var instances);
        // 旧房间只有状态编号。用固定编号重建旧实例，重新获得时才分配新编号。
        return figure.Conditions.Select(id => new AppliedCondition(id,
            instances?.GetValueOrDefault(id) ?? $"legacy:{figure.Id}:{id}")).ToArray();
    }

    internal static FigureView SetConditions(BoardState board, FigureView figure, AppliedCondition[] conditions)
    {
        if (conditions.Length == 0)
            board.FigureConditions.Instances.Remove(figure.Id);
        else
            board.FigureConditions.Instances[figure.Id] = conditions.ToDictionary(item => item.Id, item => item.InstanceId);
        return Store(board, figure with { Conditions = conditions.Select(item => item.Id).ToArray() });
    }

    internal static FigureView RequireFigure(BoardState board, string figureId)
    {
        var figure = board.Figures.Find(item => item.Id == figureId) ?? throw new OperationError("找不到棋子");
        if (figure.IsWithdrawn)
            throw new OperationError("英雄已退出任务");
        if (figure.Defeated)
            throw new OperationError("棋子已被击败");
        return figure;
    }

    internal static UnitDef Unit(PackageDef package, FigureView figure) =>
        package.Units.FirstOrDefault(unit => unit.Id == figure.UnitDefId) ?? throw new OperationError("找不到单位");

    private static FigureView Store(BoardState board, FigureView figure)
    {
        var index = board.Figures.FindIndex(item => item.Id == figure.Id);
        if (figure.Defeated || figure.Damage < board.Figures[index].Damage)
            board.Effects.DeferredDefeats.Remove(figure.Id);
        board.Figures[index] = figure;
        return figure;
    }
}
