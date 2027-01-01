using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private Cell[]? BlastDoorCells(AttackTarget target) =>
        target.Kind == "door" && DoorObjects.Find(board, DoorObjects.Groups(room, board), target.Id) is { } door
            ? DoorObjects.Cells(board, door) : null;

    private void FinishAttack(RuleBatchContext rules, AttackResolution resolution)
    {
        var state = CurrentAttack;
        var roll = CurrentAttackRoll;
        var target = state.Position!.Target;
        var attacker = board.Figures.Find(figure => figure.Id == state.AttackerId);
        var outcome = resolution.Outcome!;
        var audience = roll.TargetAudience;
        var harmed = HarmsPrimary(outcome);
        if (outcome.Damage > 0 && !harmed)
            outcome = outcome with { Blast = null, Cleave = null };
        // 主伤害可能直接拆掉门。保留完整门边，供花电时和攻击后的爆炸共用。
        var doorCells = BlastDoorCells(target);
        var blast = outcome.Blast is null ? [] : BlastTargets(target, state.Position.Cell, 1, doorCells: doorCells).ToArray();
        // 主伤害可能让目标离场。两次花电时都要保留命中格作为测距端点的资格。
        var mobileOrigin = target.Kind == "figure" && state.Position.Cell is { } hitCell
            && board.Figures.Find(f => f.Id == target.Id) is { } defender && Occupies(defender, hitCell)
            && (EffectRuntime.IsMobile(board, defender) || ActionEngine.IsMassive(room, defender));

        // 旧批次的专注已在掷骰时弃置，空快照只处理当前的隐匿。
        var conditions = state.AttackConditions ?? new(new(ConditionRollRole.Attack), []);
        FigureConditionHooks.ResolveRoll(rules, state.AttackerId, conditions, audience);

        if (attacker is not null && IsAttackFigure(attacker))
            outcome = RecoverFromAttack(rules, attacker.Id, outcome, audience);
        var damagedFigures = new HashSet<string>();
        // 受伤可能让英雄翻面、物件消失。只在结算主目标时读一次当时的剩余生命。
        var life = target.Kind == "token" && board.Tokens.Find(item => item.Id == target.Id) is { } token
            && !CanReportLife(token, audience) ? null : HealthOf(target)?.Left;
        var damageSuffered = 0;
        var summary = AttackResolver.Describe(outcome, resolution.Surges);
        if (outcome.Damage > 0)
        {
            if (state.DamageReplacement is { } resource)
                rules.Note(new("ruling", FigureId: target.Kind == "figure" ? target.Id : null,
                    DoorId: target.Kind == "door" ? target.Id : null, TokenId: target.Kind == "token" ? target.Id : null,
                    Amount: outcome.Damage, Audience: audience)
                {
                    Subject = "damage", Reason = "replace", ToResource = resource, SourceLabel = state.DamageReplacementLabel
                });
            damageSuffered = state.DamageReplacement switch
            {
                "zero" => 0,
                "strain" => ApplyAttackStrain(rules, target, outcome.Damage, audience),
                _ when state.GuardedDamage is { } amount => ApplyObjectAttackDamage(rules, target, amount, "attack",
                    StoryVisibility.Intersect(audience, AttackAudience(state.AttackerId, target)), state.AttackerId, state.Id, guarded: true),
                _ => ApplyAttackDamage(rules, target, outcome.Damage, "attack", audience, damagedFigures, state.Id)
            };
            // 换目标时还未掷骰。只有新目标确实承伤才报告转移，连线两端都要可见。
            if (damageSuffered > 0 && state.DamageReplacement is null
                && state.RedirectedFrom is { Kind: "figure" } original && original != target)
                rules.Note(new("ruling", original.Id, Amount: damageSuffered,
                    Audience: StoryVisibility.Intersect(audience, AttackAudience(state.AttackerId, target)))
                {
                    Subject = "damage", Reason = "redirect", ToTarget = target
                });
            if (state.DamageReplacement is { } replacement)
            {
                if (damageSuffered > 0)
                    damagedFigures.Add(target.Id);
                var detail = replacement == "zero"
                    ? $"主目标的 {outcome.Damage} 点攻击伤害改为 0。"
                    : $"主目标的 {outcome.Damage} 点攻击伤害改为疲劳。";
                UpdateAttackRoll(roll with { AttackDetails = [.. roll.AttackDetails ?? [], detail] });
                summary = AttackResolver.Describe(outcome with
                {
                    Damage = damageSuffered,
                    Conditions = damageSuffered > 0 ? outcome.Conditions : []
                }, resolution.Surges);
            }
        }
        var cleaveTargets = harmed && !state.SuppressedKeywords.Contains("cleave")
            ? CleaveCandidates().Select(candidate => candidate.Target).ToHashSet() : [];
        if (harmed)
            ApplyEffectAreaDamage(rules, audience, damagedFigures, cleaveTargets, mobileOrigin, doorCells);
        if (outcome.Blast is { } explosion)
            foreach (var adjacent in blast)
                ApplyAttackDamage(rules, adjacent, explosion.DamagePerTarget, "blast", audience, damagedFigures);
        var cleaveAmounts = state.CleaveAmounts(outcome);
        for (var i = 0; harmed && i < state.CleaveChoices.Length; i++)
            if (state.CleaveChoices[i] is { } cleave)
                ApplyAttackDamage(rules, cleave, cleaveAmounts[i], "cleave", audience, damagedFigures);

        // 击败替代可能暂停并在续跑时触发其他击败事件，先保存攻击的收尾数据。
        rules.Story?.AfterOperation(rules.BeforeUnrecordedChanges(room.Board), seat);
        var window = AttackWindow();
        window.Values!.Add("attack.blastAllowed", JsonSerializer.SerializeToElement(
            harmed && !state.SuppressedKeywords.Contains("blast")));
        if (doorCells is not null)
            window.Values.Add("attack.doorCells", JsonSerializer.SerializeToElement(doorCells, Database.Json));
        if (mobileOrigin)
            window.Values.Add("attack.mobileBlastOrigin", JsonSerializer.SerializeToElement(true));
        // 攻击收尾后不再有武器和攻击位置，后置顺劈沿用本次结算的合法副目标。
        window.Values.Add("attack.cleaveCandidates", JsonSerializer.SerializeToElement(
            cleaveTargets.Where(item => item.Kind == "figure").Select(item => item.Id).ToArray()));
        window.Values.Add("attack.blast", JsonSerializer.SerializeToElement(outcome.Blast?.DamagePerTarget ?? 0));
        window.Values.Add("attack.damageSuffered", JsonSerializer.SerializeToElement(damageSuffered));
        window.Values.Add("attack.damagedFigures", JsonSerializer.SerializeToElement(damagedFigures));
        board.Attack = CurrentAttack with { Completion = new(damageSuffered, audience,
            outcome.Conditions.ToArray(), window, summary,
            BattleReport.Attack(roll, outcome, rules.HasInterruptedAttack || board.ActionState.IsInsertedAction,
                state.DamageReplacement, damageSuffered, life)) };
    }

    // 规则参考手册第 7、8 页。爆破和顺劈都要求主目标实际受到伤害。顺劈先选目标再统一结算，所以按替代后的结果预先算出来。
    private bool HarmsPrimary(AttackOutcome outcome)
    {
        var target = CurrentAttack.Position!.Target;
        if (outcome.Damage <= 0 || CurrentAttack.DamageReplacement == "zero")
            return false;
        if (target.Kind != "figure")
            return CurrentAttack.DamageReplacement is null && CurrentAttack.GuardedDamage != 0;
        return board.Figures.Find(figure => figure.Id == target.Id) is { } figure && CanBeAttacked(figure)
            && (CurrentAttack.DamageReplacement == "strain"
                ? FigureDamage.StrainDamage(room, board, figure, outcome.Damage)
                : FigureDamage.SufferedDamage(board, figure, room.Package, outcome.Damage,
                    primaryAttackSeat: AttackingSeat)) > 0;
    }

    private string? AttackingSeat => board.Figures.Find(f => f.Id == CurrentAttack.AttackerId)?.Owner;

    internal static bool CompleteAttack(RuleBatchContext rules)
    {
        if (rules.Board.Attack?.Completion is not { } completion)
            return false;
        ResumeAttack(rules).ApplyAttackCompletion(rules, completion);
        return true;
    }

    private void ApplyAttackCompletion(RuleBatchContext rules, AttackCompletion completion)
    {
        var state = CurrentAttack;
        var roll = CurrentAttackRoll;
        var target = state.Position!.Target;
        var audience = completion.Audience;
        var targetConditionsApplied = new List<string>();
        // 同一次花电可以同时给双方状态，取一次，再按实际接收者分开结算。
        var deferred = TakeAttackOutputs(rules, "attackCondition");
        if (completion.DamageSuffered > 0)
        {
            if (target.Kind == "figure" && board.Figures.Find(figure => figure.Id == target.Id) is { } defender
                && CanBeAttacked(defender) && FigureRules.CanBeTargeted(board, defender))
            {
                targetConditionsApplied.AddRange(ApplyDeferredAttackConditions(rules, defender, audience, deferred));
                targetConditionsApplied.AddRange(AddAttackConditions(FigureDamage.RequireFigure(board, defender.Id),
                    AttackConditionTarget.Defender));
            }
            if (board.Figures.Find(figure => figure.Id == state.AttackerId) is { } attacker && CanBeAttacked(attacker))
            {
                ApplyDeferredAttackConditions(rules, attacker, audience, deferred);
                AddAttackConditions(FigureDamage.RequireFigure(board, attacker.Id), AttackConditionTarget.Attacker);
            }
        }

        var actual = $"主目标实际受到 {completion.DamageSuffered} 点伤害。";
        string[] details = [.. roll.AttackDetails ?? [], actual];
        UpdateAttackRoll(roll with
        {
            Applied = true, Seed = Convert.ToHexStringLower(state.Seed), AttackDetails = details,
            DamageSuffered = completion.DamageSuffered
        });
        rules.Log(RuleTiming.AttackAfter, $"{roll.Label}，{completion.Summary} {string.Join(" ", details)}", audience,
            kind: "attack.result", rollId: roll.Id, summary: completion.Report,
            changes: state.DamageReplacement == "strain" ? rules.TakeChanges(target.Id) : null);
        var values = new Dictionary<string, JsonElement>(completion.Window.Values!);
        values["attack.target.conditionsApplied"] = JsonSerializer.SerializeToElement(targetConditionsApplied.Distinct().ToArray());
        FinishAttackWindow(rules, state.Id, completion.Window with { Values = values }, audience);

        string[] AddAttackConditions(FigureView figure, AttackConditionTarget recipient) =>
            AddConditionsFromAttack(rules, figure, completion.Conditions.Where(condition => condition.Target == recipient)
                .Select(condition => condition.Id), audience);
    }

    private void FinishAttackWindow(RuleBatchContext rules, string attackId, EffectWindow window, string? audience)
    {
        var state = CurrentAttack;
        EffectRuntime.CaptureNestedAttackResult(rules, state, window, audience);
        // 后置窗口和子攻击可以各自暂停，随本次攻击保存标记。
        window = window with { AttackFlags = state.Flags, Commands = state.Commands };
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, attackId, window);
        var purchaseIcons = state.SurgePurchaseIcons;
        // 旧存档可能在花费后暂停。原攻击仍在时可以从已定骰面补齐。
        if (purchaseIcons is null && state.Purchases.Any(option => state.ContentSurges?.ContainsKey(option) == true))
            purchaseIcons = SnapshotAttackDieIcons();
        board.Attack = null;

        // 从已保存的购买顺序恢复，每次购买使用独立的队列键。
        for (var index = 0; index < state.Purchases.Length; index++)
        {
            var option = state.Purchases[index];
            if (state.ContentSurges?.GetValueOrDefault(option) is not { } effectId)
                continue;
            var values = new Dictionary<string, JsonElement>(window.Values!)
            {
                ["attack.surgeCost"] = JsonSerializer.SerializeToElement(state.Surges[ChoiceIndex(option)].Cost)
            };
            foreach (var (key, value) in purchaseIcons!)
                values.Add(key, value);
            EffectRuntime.Enqueue(rules, RuleTiming.AttackSurgeAfter, $"{attackId}:surgeAfter:{index + 1}",
                window with { PurchasedEffectId = effectId, Values = values });
        }
    }

    internal IEnumerable<AttackTarget> BlastTargets(AttackTarget center, Cell? cell, int radius,
        string? excludedId = null, bool includeCenter = false, bool mobileOrigin = false, Cell[]? doorCells = null)
    {
        if (center.Kind == "door" && doorCells is not null)
        {
            // 只算和门共边的格子。跨多格的棋子或物件只受伤一次。
            foreach (var figure in board.Figures)
                if (figure.Id != excludedId && CanBeAttacked(figure) && FigureDamage.AllowsNeutralDamage(board, figure)
                    && StoryVisibility.CanSeeGroup(board, figure.GroupId, seat)
                    && doorCells.Any(c => Occupies(figure, c)))
                    yield return new("figure", figure.Id);
            foreach (var token in board.Tokens)
                if (token.Health.HasValue && !token.IsIncapacitated
                    && (board.Story is null || StoryVisibility.CanSeeToken(board.Story, token.Id, seat))
                    && AttackParts(token).Any(part => doorCells.Contains(new Cell(part.X, part.Y))))
                    yield return new("token", token.Id);
            yield break;
        }
        if (cell is null)
            yield break;

        var centerTokenId = center.Kind == "token" ? center.Id : null;
        var originId = centerTokenId is not null && board.Tokens.Find(t => t.Id == centerTokenId) is { } source
            ? AttackParts(source).FirstOrDefault(t => t.X == cell.Value.X && t.Y == cell.Value.Y)?.Id : centerTokenId;
        var geometry = TableGeometry.For(board, room.Package, ignoredTokenId: originId);
        // 只给被选中的占格保留棋子身份，沿途阻挡地形照常生效。
        var origin = mobileOrigin ? MeasureTarget.ForMobileObject(cell.Value)
            : center.Kind == "figure" && board.Figures.Any(f => f.Id == center.Id && Occupies(f, cell.Value))
            ? MeasureTarget.ForFigureCell(center.Id, cell.Value) : MeasureTarget.At(cell.Value);
        foreach (var figure in board.Figures)
            if (figure.Id != excludedId && (includeCenter || center.Kind != "figure" || figure.Id != center.Id)
                && CanBeAttacked(figure) && FigureDamage.AllowsNeutralDamage(board, figure)
                && StoryVisibility.CanSeeGroup(board, figure.GroupId, seat)
                && (centerTokenId is not null && Occupies(figure, cell.Value)
                    || InRange(geometry, MeasureTarget.ForFigure(figure.Id))))
                yield return new("figure", figure.Id);

        foreach (var token in board.Tokens)
        {
            if ((!includeCenter && token.Id == centerTokenId) || !token.Health.HasValue || token.IsIncapacitated
                || board.Story is not null && !StoryVisibility.CanSeeToken(board.Story, token.Id, seat))
                continue;
            foreach (var part in AttackParts(token))
            {
                var tokenCell = new Cell(part.X, part.Y);
                var targetGeometry = TableGeometry.TokenTerrain(board, room.Package, part) == "#"
                    ? TableGeometry.For(board, room.Package, ignoredTokenId: originId, ignoredTargetTokenId: part.Id)
                    : geometry;
                if (center.Kind == "figure" && tokenCell == cell.Value || InRange(targetGeometry, MeasureTarget.At(tokenCell)))
                {
                    yield return new("token", token.Id);
                    break;
                }
            }
        }

        var doors = DoorObjects.Groups(room, board);
        foreach (var (id, state) in board.DoorObjects)
            if (state.Health.HasValue && !state.IsIncapacitated && DoorObjects.Find(board, doors, id) is { } door
                && !DoorObjects.IsOpen(board, door) && DoorObjects.Cells(board, door).Any(InDoorRange))
                yield return new("door", id);

        bool InRange(BoardGeometry targetGeometry, MeasureTarget target) =>
            targetGeometry.IsWithin(origin, target, radius)
                && (includeCenter || !targetGeometry.IsWithin(origin, target, 0) || center.Kind != "space" && radius > 1);

        // 门在边上。数到与门共边的格后，再数一步到门。
        bool InDoorRange(Cell doorCell) => doorCell == cell.Value || radius > 1
            && geometry.Distance(origin, MeasureTarget.At(doorCell)) is { } distance && distance < radius;
    }

    private static string SecondaryReason(string kind) => kind is "blast" or "cleave" ? kind : "effect";

    private static string DamageLabel(string kind) => kind switch
    {
        "attack" => "攻击",
        "blast" => "爆炸",
        "cleave" => "顺劈",
        "area" => "范围",
        "effect" => "效果",
        _ => kind // 旧存档里待检定的物件伤害保存的是文字。
    };

    internal void ApplyEffectBlast(AttackTarget center, Cell? cell, int radius, int damage, string? audience,
        string? excludedId, bool includeCenter, string? sourceFigureId, string kind = "blast", bool mobileOrigin = false,
        FigureView? footprint = null, Cell[]? doorCells = null, string? attackId = null, DamageCause cause = default)
    {
        if (cell is null && doorCells is null || damage <= 0)
            return;
        // 所有占格共用一次伤害。先合并目标，再结算，避免前一个目标离场改变后续范围。
        var targets = footprint is null
            ? BlastTargets(center, cell, radius, excludedId, includeCenter, mobileOrigin, doorCells)
            : OccupiedCells(board, footprint).SelectMany(origin =>
                BlastTargets(center, origin, radius, excludedId, includeCenter, mobileOrigin)).Distinct();
        foreach (var target in targets.ToArray())
            ApplyAreaTargetDamage(target, damage, audience, sourceFigureId, kind, attackId, cause);
    }

    internal void ApplyAreaTargetDamage(AttackTarget target, int damage, string? audience, string? sourceFigureId,
        string kind, string? attackId, DamageCause cause)
    {
        if (target.Kind == "figure")
            ApplyEffectFigureDamage(target.Id, damage, audience, sourceFigureId, kind, attackId, cause);
        else
            ApplyObjectAttackDamage(rules!, target, damage, kind,
                StoryVisibility.Intersect(audience, ObjectAudience(board, target)), sourceFigureId, attackId: attackId, cause: cause);
    }

    internal void ApplyEffectFigureDamage(string figureId, int damage, string? audience, string? sourceFigureId,
        string kind, string? attackId, DamageCause cause)
    {
        if (damage <= 0 || board.Figures.Find(figure => figure.Id == figureId) is not { } figure || !CanBeAttacked(figure))
            return;
        var suffered = FigureDamage.SufferedDamage(board, figure, room.Package, damage);
        if (suffered == 0)
            return;
        var targetAudience = StoryVisibility.Intersect(audience, FigureDamage.Audience(board, figure.Id));
        var name = GroupDisplay.InSentence(room, board, figure);
        rules!.Log("attack.damage", $"{name}受到 {suffered} 点{DamageLabel(kind)}伤害", targetAudience,
            summary: name + BattleReport.Damage(BattleReport.Remaining(figure, FigureDamage.Unit(room.Package, figure)), suffered,
                kind == "attack" ? null : DamageLabel(kind)),
            changes: [cause.Change(suffered, figure.Id, sourceFigureId)]);
        FigureDamage.ApplyDamage(rules, figure.Id, suffered, targetAudience, sourceFigureId: sourceFigureId,
            attackReason: SecondaryReason(kind), attackId: attackId, reported: true);
    }

    private void ApplyEffectAreaDamage(RuleBatchContext rules, string? audience, HashSet<string> damagedFigures,
        HashSet<AttackTarget> cleaveTargets, bool mobileOrigin, Cell[]? doorCells)
    {
        var position = CurrentAttack.Position!;
        foreach (var output in TakeAttackOutputs(rules, "blast", "cleave"))
        {
            if (CurrentAttack.SuppressedKeywords.Contains(output.Type))
                continue;
            var args = output.Arguments;
            var id = args["targetId"].GetString()!;
            var damage = args["amount"].GetInt32();
            if (damage == 0)
                continue;
            if (output.Type == "cleave")
            {
                var target = new AttackTarget("figure", id);
                if (cleaveTargets.Contains(target))
                    ApplyAttackDamage(rules, target, damage, "cleave", audience, damagedFigures,
                        sourceAudience: output.DamageSourceAudience);
                continue;
            }

            var (center, cell) = id == position.Target.Id ? (position.Target, position.Cell)
                : board.Figures.Find(figure => figure.Id == id) is { X: { } x, Y: { } y } ? (new AttackTarget("figure", id), new Cell(x, y))
                : (new AttackTarget("token", id), args.TryGetValue("targetCell", out var rawCell) ? rawCell.Deserialize<Cell>(Database.Json) : (Cell?)null);
            foreach (var target in BlastTargets(center, cell, args["radius"].GetInt32(),
                         mobileOrigin: center == position.Target && mobileOrigin, doorCells: doorCells).ToArray())
                ApplyAttackDamage(rules, target, damage, "blast", audience, damagedFigures,
                    sourceAudience: output.DamageSourceAudience);
        }
    }

    private string[] ApplyDeferredAttackConditions(RuleBatchContext rules, FigureView figure, string? audience,
        EffectOutput[] deferred)
    {
        var applied = new List<string>();
        foreach (var output in deferred)
        {
            var args = output.Arguments;
            if (args["targetId"].GetString() != figure.Id)
                continue;
            var id = args["conditionId"].GetString()!;
            if (CurrentAttack.SuppressedKeywords.Contains($"condition.{id}"))
                continue;
            var before = FigureDamage.Conditions(board, figure);
            var after = FigureDamage.AddCondition(rules, figure.Id, id);
            if (after.Conditions.Contains(id) && before.All(item => item.Id != id))
            {
                FigureConditionHooks.NotifyConditionChange(rules, after, id, applied: true, CurrentAttack.AttackerId);
                if (args["scope"].GetString() is { } scope && args["period"].GetString() is { } period)
                {
                    var added = FigureDamage.Conditions(board, after).Single(item => item.Id == id);
                    board.Effects.TimedConditions.Add(new(figure.Id, added.InstanceId, scope, period));
                }
                applied.Add(id);
                rules.Log("attack.condition", $"{GroupDisplay.InSentence(room, board, figure)}获得 {ConditionNames([id])}", audience,
                    changes: rules.TakeChanges(figure.Id));
            }
            figure = after;
        }
        return applied.ToArray();
    }

    private static FigureView ApplyAttackRecovery(RuleBatchContext rules, FigureView figure, int damage, int strain)
    {
        var next = FigureDamage.RecoverDamage(rules, figure.Id, damage);
        if (strain > 0 && FigureDamage.Endurance(rules.Room, rules.Board, figure) is not null)
            next = FigureDamage.ChangeStrain(rules, figure.Id, StrainMode.Recover, strain);
        return next;
    }

    private AttackOutcome RecoverFromAttack(RuleBatchContext rules, string attackerId, AttackOutcome outcome, string? audience)
    {
        var figure = FigureDamage.RequireFigure(board, attackerId);
        var next = ApplyAttackRecovery(rules, figure, outcome.RecoverDamage, outcome.RecoverStrain);
        if (next.Damage != figure.Damage || next.Strain != figure.Strain)
        {
            var name = GroupDisplay.InSentence(room, board, figure, audience);
            var changes = rules.TakeChanges(figure.Id);
            rules.Log("attack.recover", $"{name}恢复 {figure.Damage - next.Damage} 点伤害和 {figure.Strain - next.Strain} 点疲劳", audience,
                changes: changes, summary: BattleReport.Figure(name, figure, FigureDamage.Unit(room.Package, figure),
                    changes, null, id => FigureConditionHooks.ConditionName(room.Package, id)));
        }
        // 恢复疲劳可以转为恢复伤害，结论只报实际变化。
        return outcome with { RecoverDamage = figure.Damage - next.Damage, RecoverStrain = figure.Strain - next.Strain };
    }

    private int ApplyAttackStrain(RuleBatchContext rules, AttackTarget target, int amount, string? audience)
    {
        if (board.Figures.Find(figure => figure.Id == target.Id) is not { } figure || !CanBeAttacked(figure))
            return 0;

        audience = StoryVisibility.Intersect(audience, AttackAudience(CurrentAttack.AttackerId, target));
        FigureDamage.ChangeStrain(rules, figure.Id, StrainMode.Suffer, amount, out var damageSuffered, audience,
            sourceFigureId: CurrentAttack.AttackerId);
        return damageSuffered;
    }

    private int ApplyAttackDamage(RuleBatchContext rules, AttackTarget target, int damage,
        string source, string? audience, HashSet<string> damagedFigures, string? primaryAttackId = null,
        string? sourceAudience = null)
    {
        var cause = new DamageCause(source, Audience: sourceAudience);
        audience = StoryVisibility.Intersect(audience, AttackAudience(CurrentAttack.AttackerId, target));
        if (target.Kind != "figure")
            return ApplyObjectAttackDamage(rules, target, damage, source, audience, CurrentAttack.AttackerId, primaryAttackId,
                cause: cause);

        if (board.Figures.Find(figure => figure.Id == target.Id) is not { } figure || !CanBeAttacked(figure))
            return 0;

        var primarySeat = primaryAttackId is null ? null : AttackingSeat;
        var suffered = FigureDamage.SufferedDamage(board, figure, room.Package, damage, primaryAttackSeat: primarySeat);
        if (suffered == 0)
        {
            FigureDamage.NoteImmunity(rules, figure.Id, damage, audience);
            return 0;
        }

        var name = GroupDisplay.InSentence(room, board, figure, audience);
        rules.Log("attack.damage", $"{name}受到 {suffered} 点{DamageLabel(source)}伤害", audience,
            summary: name + BattleReport.Damage(BattleReport.Remaining(figure, FigureDamage.Unit(room.Package, figure)), suffered,
                source == "attack" ? null : DamageLabel(source)),
            kind: primaryAttackId is null ? null : "attack.primary", rollId: primaryAttackId,
            changes: [cause.Change(suffered, figure.Id, CurrentAttack.AttackerId)]);
        damagedFigures.Add(figure.Id);
        FigureDamage.ApplyDamage(rules, figure.Id, suffered, audience, sourceFigureId: CurrentAttack.AttackerId,
            primaryAttackSeat: primarySeat, attackReason: source, attackId: primaryAttackId, reported: true);
        return suffered;
    }

    private string[] AddConditionsFromAttack(RuleBatchContext rules, FigureView figure, IEnumerable<string> conditions, string? audience)
    {
        foreach (var condition in conditions.Except(figure.Conditions))
            FigureDamage.AddCondition(rules, figure.Id, condition);
        var current = board.Figures.Find(item => item.Id == figure.Id)!;
        FigureConditionHooks.NotifyConditionChanges(rules, current, figure.Conditions, current.Conditions, CurrentAttack.AttackerId);
        var added = current.Conditions.Except(figure.Conditions).ToArray();
        if (added.Length > 0)
            rules.Log("attack.condition", $"{GroupDisplay.InSentence(room, board, figure, audience)}获得 {ConditionNames(added)}", audience,
                changes: rules.TakeChanges(figure.Id));
        return added;
    }
}
