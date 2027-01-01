using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    internal static string? ObjectAudience(BoardState board, AttackTarget target) =>
        target.Kind == "token" ? board.Story?.Tokens.GetValueOrDefault(target.Id)?.Audience : null;

    private (TokenView? Token, StoryDoor? Door, DoorObject? State) RequireObject(AttackTarget target, bool closedDoor = false)
    {
        if (target.Kind == "token")
        {
            var token = board.Story is null
                ? Find(board.Tokens, target.Id, token => token.Id, "标记物")
                : StoryVisibility.RequireToken(board, target.Id, seat);
            if (token.Health is null)
                throw new OperationError("标记物不可攻击");
            return (token, null, null);
        }

        if (target.Kind != "door")
            throw new OperationError("物件目标须为标记物或门");
        var door = DoorObjects.Find(board, DoorObjects.Groups(room, board), target.Id)
            ?? throw new OperationError("找不到门");
        var state = board.DoorObjects.GetValueOrDefault(door.Id);
        if (state?.Health is null || closedDoor && DoorObjects.IsOpen(board, door))
            throw new OperationError("门不可攻击");
        return (null, door, state);
    }

    private const string ObjectAttackerBlocked = "该阵营不能攻击此物件";
    private const string ObjectIncapacitated = "物件已失去行动能力";
    private const string AttackObjectDefenseChoice = "attack.objectDefense";

    private bool CanAttackObject(ObjectAttackRules? rules, FigureView? attacker) =>
        (rules?.HeroAttackersOnly != true || attacker is not null && FigureDamage.IsHero(room, board, attacker))
        && (rules?.AttackerSeats is not { } seats || attacker is not null
            && ObjectRuleSeat(attacker) is { } seat && seats.Contains(seat));

    private string? ObjectRuleSeat(FigureView figure) =>
        board.Story is null ? figure.Owner : MissionAffiliation.Seat(room.Package, figure);

    private AttackSight ObjectSight(ObjectAttackRules? rules, AttackSight sight = default)
    {
        if (rules?.IgnoreFigureBlockers == true)
            return sight with { IgnoreFigures = true };
        if (rules?.IgnoreFigureBlockerSeat is not { } ignoredSeat || sight.IgnoreFigures)
            return sight;

        // 叠加攻击方已有的挡线例外。剧情中不参与阵营判定的棋子仍会遮挡。
        var ignored = new HashSet<string>(sight.IgnoredFigureIds ?? [], StringComparer.Ordinal);
        foreach (var figure in board.Figures)
            if (ObjectRuleSeat(figure) == ignoredSeat)
                ignored.Add(figure.Id);
        return sight with { IgnoredFigureIds = [.. ignored] };
    }

    private void OfferObjectDefense(RuleBatchContext rules)
    {
        var attack = CurrentAttack;
        if (attack.Seat == "p2" && ObjectDefenseResponse(attack.Position!) is { } response
            && board.Trackers.Any(tracker => tracker.Id == ModePreset.Threat && tracker.Value >= response.Cost))
        {
            rules.Ask("p1", AttackObjectDefenseChoice, "要不要花威胁给这次攻击加格挡？",
                [new("skip", "跳过"), new("pay", $"花{response.Cost}威胁加{response.Block}格挡")],
                AttackObjectDefenseChoice, JsonSerializer.SerializeToElement(response, Database.Json), resumeSeat: attack.Seat,
                source: ChoiceSource.Mission(room));
            return;
        }
        OfferAttackPowerMarker(rules, defending: false);
    }

    private ObjectDefenseThreatResponse? ObjectDefenseResponse(AttackPosition position)
    {
        var target = position.Target;
        return target.Kind switch
        {
            "token" when board.Tokens.Find(token => token.Id == target.Id) is { Health: not null, IsIncapacitated: false } token
                => token.AttackRules?.Defense?.ThreatResponse,
            "door" when board.DoorObjects.GetValueOrDefault(target.Id) is { Health: not null, IsIncapacitated: false } state
                && state.InstanceId == position.TargetInstanceId && state.AttackRules?.Defense?.ThreatResponse is { } response
                && DoorObjects.Find(board, DoorObjects.Groups(room, board), target.Id) is { } door && !DoorObjects.IsOpen(board, door)
                => response,
            _ => null
        };
    }

    private void ResolveObjectDefense(RuleBatchContext rules, string option, ObjectDefenseThreatResponse response)
    {
        if (option == "pay")
        {
            var index = board.Trackers.FindIndex(tracker => tracker.Id == ModePreset.Threat && tracker.Value >= response.Cost);
            if (index < 0)
                throw new OperationError("没有足够的威胁进行响应");
            var previous = board.Trackers[index].Value;
            var updated = ModePreset.SetTracker(room, board, index, previous - response.Cost, rules, "物件防御");
            var attack = CurrentAttack;
            rules.EffectOutputs.Add(new(attack.Id, "modifyRoll",
                EffectRuntime.Fields(("roll", "current"), ("field", "block"), ("delta", response.Block)), attack.Id, "p1")
                { PublicRollValue = true });
            rules.Log(AttackObjectDefenseChoice,
                $"花费 {response.Cost} 威胁，{previous} → {updated.Value}，本次攻击 +{response.Block}【格挡】。",
                AttackAudience(attack.AttackerId, attack.Position!.Target));
        }
        OfferAttackPowerMarker(rules, defending: false);
    }

    private (int Block, string[] Dice) ObjectDefense(BoardGeometry geometry, AttackTarget target)
    {
        var (token, door, state) = RequireObject(target, closedDoor: true);
        var defense = (token?.AttackRules ?? state?.AttackRules)?.Defense;
        if (defense is null)
            return (0, []);

        var block = defense.Block;
        if (defense.AdjacentBlock is { } bonus)
        {
            var doorCells = door is null ? [] : DoorObjects.Cells(board, door);
            var guards = board.Figures.Where(figure => ObjectRuleSeat(figure) == bonus.Seat && IsAttackFigure(figure)
                && StoryVisibility.CanSeeGroup(board, figure.GroupId, seat)
                && (token is not null
                    ? AttackParts(token).Any(part =>
                        bonus.IncludeSameSpace && Occupies(figure, new(part.X, part.Y))
                        || geometry.IsAdjacent(MeasureTarget.At(new(part.X, part.Y)), MeasureTarget.ForFigure(figure.Id)))
                    : doorCells.Any(cell => Occupies(figure, cell))));
            var count = bonus.PerFigure ? guards.Count() : guards.Take(1).Count();
            block = (int)Math.Min(int.MaxValue, block + (long)count * bonus.Block);
        }
        return (block, defense.Dice ?? []);
    }

    private string AdjustObject()
    {
        var target = AttackTarget.Read(input);
        var (token, door, state) = RequireObject(target);
        var damage = input.Int("damage");
        var previous = token?.Damage ?? state?.Damage ?? 0;
        var current = NewDamage(previous, damage);
        if (previous == current)
            throw new NoChangeError();
        var label = ChangeDamage(token, door, state, damage);
        if (token is not null && !CanReportLife(token, ObjectAudience(board, target)))
            return $"调整 {label} 的伤害";
        if (rules is not null)
        {
            var health = (token?.Health ?? state!.Health)!.Value;
            var before = Math.Max(0, health - previous);
            var after = Math.Max(0, health - current);
            rules.Note(new(current > previous ? "damage" : "heal", TokenId: token?.Id, DoorId: door?.Id,
                Amount: Math.Abs(current - previous)) { HpBefore = before, HpAfter = after });
            rules.CorrectionSummary = $"调整 {label}，" + BattleReport.Resource("生命", before, after);
        }
        return $"调整 {label} 的伤害，{previous} → {current}";
    }

    private string ChangeDamage(TokenView? token, StoryDoor? door, DoorObject? state, int delta)
    {
        if (token is not null)
        {
            board.Tokens[board.Tokens.IndexOf(token)] = token with { Damage = NewDamage(token.Damage ?? 0, delta) };
            return TokenLabel(token);
        }

        board.DoorObjects[door!.Id] = state! with { Damage = NewDamage(state.Damage, delta) };
        return DoorLabel.ForLog(room, board, door);
    }

    private static int NewDamage(int previous, int delta) => checked((int)Math.Max(0, previous + (long)delta));
    private string TokenLabel(TokenView token) => TokenFaces.PublicLabel(room, board, token);

    // 标记可见不代表正面可见。生命可能暴露暗面，须让该条战报的所有读者都能看到。
    private bool CanReportLife(TokenView token, string? audience) =>
        TokenFaces.CanSee(room, board, token, null)
        || !StoryVisibility.Allows(audience, null)
            && (!StoryVisibility.Allows(audience, "p1") || TokenFaces.CanSee(room, board, token, "p1"))
            && (!StoryVisibility.Allows(audience, "p2") || TokenFaces.CanSee(room, board, token, "p2"));

    // 只在目标已确定或确实要结算正伤害时调用。预览候选和手动修正不能探明暗面。
    private TokenView RevealObject(TokenView token, RuleBatchContext? context)
    {
        if (token.FaceUp || board.Story?.Tokens.GetValueOrDefault(token.Id) is not { RevealOnAttackOrDamage: true } info)
            return token;

        var revealed = token with { FaceUp = true };
        board.Tokens[board.Tokens.IndexOf(token)] = revealed;
        context?.Log("token.reveal", $"揭示标记物 {revealed.Label}", info.Audience);
        return revealed;
    }

    internal int DamageEffectDoor(AttackTarget target, int damage, string? audience, string? attackId, DamageCause cause) =>
        ApplyObjectAttackDamage(rules!, target, damage, "effect", audience, attackId: attackId, cause: cause);

    private int ApplyObjectAttackDamage(RuleBatchContext rules, AttackTarget target, int damage,
        string source, string? audience, string? sourceFigureId = null, string? primaryAttackId = null,
        bool guarded = false, string? attackId = null, DamageCause cause = default)
    {
        if (damage <= 0)
            return 0;

        // 同次攻击可能重复结算范围伤害，已移除或失能的物件不再受伤。
        var token = target.Kind == "token" ? board.Tokens.Find(item => item.Id == target.Id) : null;
        var state = target.Kind == "door" ? board.DoorObjects.GetValueOrDefault(target.Id) : null;
        if ((token?.Health ?? state?.Health) is not { } health || token?.IsIncapacitated == true || state?.IsIncapacitated == true)
            return 0;
        var door = state is null ? null : DoorObjects.Find(board, DoorObjects.Groups(room, board), target.Id);
        attackId ??= board.Attack?.Id;
        if (!guarded && (token?.AttackRules ?? state?.AttackRules)?.Defense?.AdjacentHeroTest is { } attribute
            && QueueObjectGuard(rules, token, door, target, damage, source, audience, sourceFigureId, primaryAttackId, attribute, attackId, cause))
            return 0;
        if (token is not null)
            token = RevealObject(token, rules);
        var label = token is not null ? TokenLabel(token) : DoorLabel.ForLog(room, board, door!);
        var previous = token?.Damage ?? state?.Damage ?? 0;
        var retain = (token?.AttackRules ?? state?.AttackRules)?.RetainOnDefeat == true;
        var actual = Math.Min(damage, health - previous);
        // 代表棋子的标记按剩余生命记实伤。普通可摧毁物件仍报告全部伤害。
        if (retain || token is not null && room.Package.Tokens.Any(def => def.Id == token.DefId && def.CountsAsFigure))
            damage = actual;
        if (cause.Reason is null && source is "attack" or "blast" or "cleave")
            cause = new(source);
        rules.Log("attack.damage", $"{label} 受到 {damage} 点{DamageLabel(source)}伤害", audience,
            kind: primaryAttackId is null ? null : "attack.primary", rollId: primaryAttackId,
            summary: token is null || CanReportLife(token, audience)
                ? label + BattleReport.Damage(health - previous, damage,
                source == "attack" ? null : DamageLabel(source)) : null,
            changes: actual > 0 ? [cause.Change(actual, source: sourceFigureId,
                tokenId: token?.Id, doorId: door?.Id)] : null);
        NoteObjectDamage(target, token, label, damage, SecondaryReason(source), audience, attackId);
        if (retain || previous + (long)damage < health)
        {
            ChangeDamage(token, door, state, damage);
            return damage;
        }

        NoteTargetOutcome(board, primaryAttackId, "defeated", audience);
        if (token is not null)
        {
            var faces = LogChange.TokenFaceAudience(board, token);
            if (rules.Story is { } story)
                story.RemoveStoryToken(token, "destroyed", seat);
            else
                RemoveBoardToken(token);
            rules.Log("token.remove", $"摧毁标记物 {label}", audience,
                changes: [new("token.destroy", TokenId: token.Id, SourceFigureId: sourceFigureId) { FaceAudience = faces }]);
            SkirmishHazards.AwardDefeat(rules, token, sourceFigureId);
            EffectRuntime.TokenDestroyed(rules, token, board.Figures.Find(figure => figure.Id == sourceFigureId)?.Owner ?? seat,
                sourceFigureId, health - previous);
        }
        else
        {
            RemoveDoor(door!);
            rules.Story?.Opened(door!.Id);
            rules.Log("door.destroy", $"摧毁{label}", audience,
                changes: [new("door.destroy", DoorId: target.Id, SourceFigureId: sourceFigureId)]);
        }
        return damage;
    }

    private string DestroyDoor()
    {
        var target = AttackTarget.Read(input);
        if (target.Kind != "door")
            throw new OperationError("摧毁门需要指定门");
        var (_, door, _) = RequireObject(target);
        var label = DoorLabel.ForLog(room, board, door!);
        RemoveDoor(door!);
        return $"摧毁{label}";
    }

    private void RemoveDoor(StoryDoor door) => DoorObjects.Remove(board, door);

    private static bool Occupies(FigureView figure, Cell cell) => !figure.Defeated && figure.X is { } x && figure.Y is { } y
        && cell.X >= x && cell.X - x < figure.W && cell.Y >= y && cell.Y - y < figure.H;

    private AttackMeasure MeasureDoor(BoardGeometry geometry, FigureView attacker, StoryDoor door, bool ranged,
        AttackSight sight = default)
    {
        var adjacent = DoorObjects.Cells(board, door);

        // 和门共边时直接测门，避免按同格目标测出距离 0 且无视线。
        if (adjacent.Any(cell => Occupies(attacker, cell)))
            return new(1, true, ranged);
        var from = MeasureTarget.ForFigure(attacker.Id);
        // 远程攻门只能选门边空格。忽略沿途棋子遮挡的能力不会腾空被占的目标格。
        var nearest = adjacent.Where(cell => !ranged || !board.Figures.Any(figure =>
                IsAttackFigure(figure) && Occupies(figure, cell)))
            .Where(cell => sight.CanSee(geometry, from, MeasureTarget.At(cell), ignoreTargetOccupants: true))
            .Select(cell => geometry.Distance(from, MeasureTarget.At(cell)))
            .Where(distance => distance is not null).Min();
        // 近战从攻击者数到门边格，再跨一步到门。贴门已在上面处理。
        return new(ranged ? nearest : nearest + 1, nearest is not null, ranged);
    }
}
