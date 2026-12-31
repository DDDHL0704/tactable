using System.Security.Cryptography;
using Tactable.Server.Content;
using Tactable.Server.Table.Rules;
using Tactable.Geometry;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private const int DiceLimit = 100;

    private string CreateRoll(bool attack)
    {
        var label = input.OptionalText("label");
        FigureView? attacker = null;
        string? weaponCardId = null;
        AttackTarget? target = null;
        string? instanceId = null;
        string? targetLabel = null;
        string? audience = null;
        var legacy = false;
        Cell? targetCell = null;
        AttackMeasure? measure = null;
        RollDie[] dice;
        if (attack)
        {
            attacker = Find(board.Figures, input.Text("attackerFigureId"), figure => figure.Id, "攻击棋子");
            if (attacker.IsWithdrawn)
                throw new OperationError("英雄已退出任务");
            legacy = input.Property("target").ValueKind == System.Text.Json.JsonValueKind.Undefined;
            if (!legacy && input.Property("targetFigureId").ValueKind != System.Text.Json.JsonValueKind.Undefined)
                throw new OperationError("一次只能指定一个攻击目标");
            target = legacy ? new("figure", input.Text("targetFigureId")) : AttackTarget.Read(input);
            CheckDeclaration(attacker, target);
            if (DeploymentAttackBlock(attacker, target) is { } blocked)
                throw new OperationError(blocked);
            var unit = Find(room.Package.Units, attacker.UnitDefId, def => def.Id, "单位");
            var geometry = TableGeometry.For(board, room.Package, attacker);
            var scenario = ScenarioAttack(attacker);
            var attackDef = scenario?.Attack ?? (attacker.IsWounded ? unit.Wounded?.Attack : null) ?? unit.Attack;
            AttackWeapon[] weapons = scenario is null ? CarriedWeapons(attacker).ToArray() : [];
            var weapon = input.OptionalText("weaponCardId") is { } cardId
                ? RequireWeapon(weapons, cardId)
                : weapons.Length == 1 ? weapons[0] : null;
            weaponCardId = weapon?.CardId;
            // 同类武器可以共用测量规则，但不能猜是哪一张牌。
            if (weapon is not null)
                attackDef = weapon.Profile.Attack;
            else if (weapons.Length > 1 && weapons.All(w => w.Profile.Attack.Type == weapons[0].Profile.Attack.Type))
                attackDef = weapons[0].Profile.Attack;
            var ranged = attackDef.Type == "ranged";
            var from = MeasureTarget.ForFigure(attacker.Id);
            if (target.Kind == "figure")
            {
                var figure = Find(board.Figures, target.Id, figure => figure.Id, "目标棋子");
                // 仅保留未部署棋子的自由记账。在场目标即使用旧参数掷骰，也要记录为正式目标。
                legacy = legacy && !IsAttackFigure(figure);
                CheckManualTarget(figure, legacy);
                var measured = geometry.Measure(from, MeasureTarget.ForFigure(figure.Id));
                measure = new(measured.Distance, measured.Los, ranged);
                targetLabel = GroupDisplay.InSentence(room, board, figure);
            }
            else
            {
                var (token, door, state) = RequireObject(target, closedDoor: true);
                if (token?.IsIncapacitated == true || state?.IsIncapacitated == true)
                    throw new OperationError(ObjectIncapacitated);
                var attackRules = token?.AttackRules ?? state?.AttackRules;
                var sight = ObjectSight(attackRules);
                if (!CanAttackObject(attackRules, attacker))
                    throw new OperationError(ObjectAttackerBlocked);
                instanceId = state?.InstanceId;
                audience = ObjectAudience(board, target);
                targetLabel = token is not null ? TokenLabel(RevealObject(token, rules)) : DoorLabel.For(board.Map, door!);
                if (token is not null)
                {
                    var options = AttackParts(token).Select(part =>
                    {
                        var map = TokenGeometry(geometry, attacker, part);
                        var cell = new Cell(part.X, part.Y);
                        var to = TableGeometry.ObjectSightEndpoint(room, board, part);
                        return (cell, result: new AttackMeasure(map.Distance(from, to),
                            sight.CanSee(map, from, to, ignoreTargetOccupants: true), ranged));
                    }).ToArray();
                    var chosen = options.OrderByDescending(o => o.result.Los)
                        .ThenBy(o => o.result.Distance ?? int.MaxValue).First();
                    measure = chosen.result;
                    if (options.Length > 1)
                        targetCell = chosen.cell;
                }
                else
                    measure = MeasureDoor(geometry, attacker, door!, ranged, sight);
                // 带暗面的目标使用公开标签，避免自定义标题把正面写进公开日志。
                if (token is { FaceUp: false })
                    label = null;
            }
            dice = [.. Cast("attackDice", "attack"), .. Cast("defenseDice", "defense")];
            label ??= $"{GroupDisplay.InSentence(room, board, attacker)}攻击 {targetLabel}";
        }
        else
        {
            dice = Cast("dice", "free");
        }

        CheckDiceCount(dice.Length);
        var roll = WithTally(new(RoomState.NewId(), room.Seq + 1, seat, attack ? "attack" : "free",
            label, attacker?.Id, target?.Kind == "figure" ? target.Id : null, measure, dice,
            new(0, 0, 0, 0, 0, 0, 0, []), null, false)
        {
            WeaponCardId = weaponCardId,
            Target = legacy ? null : target, TargetCell = targetCell, TargetInstanceId = instanceId, TargetAudience = audience,
            TargetLabel = targetLabel, TargetMultiCell = target is not null && TargetOccupiesMultipleCells(target)
        });
        if (attack)
            RecordAttackRoll(roll);
        else
            board.RecordRoll(roll);
        return $"掷骰{(label is null ? "" : $"（{label}）")}，{DiceText(dice)}";
    }

    private void RecordAttackRoll(RollView roll, RuleBatchContext? rules = null)
    {
        // 两种掷骰入口都在实际产生攻击掷骰后记录，其他棋子的插入攻击不计。
        if (board.Activation?.FigureId is { } activeFigureId && activeFigureId == roll.AttackerFigureId)
        {
            var targets = board.ActionState.AttackedFigureIds;
            if (roll.TargetFigureId is { } target && targets?.Contains(target) != true)
                targets = [.. targets ?? [], target];
            board.ActionState = board.ActionState with { HasAttacked = true, AttackedFigureIds = targets };
        }
        board.RecordRoll(roll, rules);
    }

    private string Reroll()
    {
        var index = EditableRollIndex();
        var roll = board.Rolls[index];
        var dieIndex = DieIndex(roll);
        var previous = roll.Dice[dieIndex];
        var next = CastDie(previous.DieId, previous.Pool) with { Rerolled = true };
        roll.Dice[dieIndex] = next;
        board.Rolls[index] = WithTally(roll);
        if (rules is not null)
            OfferRerollResponse(rules, roll, seat, [dieIndex]);
        return $"重掷 {RollLabel(roll)} 的第 {dieIndex + 1} 颗骰，{DiceText([previous])} → {DiceText([next])}";
    }

    private string AddDice()
    {
        var index = EditableRollIndex();
        var roll = board.Rolls[index];
        var pool = input.Text("pool");
        if (roll.Kind == "free" ? pool != "free" : pool is not ("attack" or "defense"))
            throw new OperationError("骰池无效");
        var added = Cast("dice", pool);
        CheckDiceCount(roll.Dice.Length + added.Length);
        if (added.Length == 0)
            throw new OperationError("请加入至少一颗骰");
        board.Rolls[index] = WithTally(roll with { Dice = [.. roll.Dice, .. added] });
        return $"给 {RollLabel(roll)} 加骰，{DiceText(added)}";
    }

    private string RemoveDie()
    {
        var index = EditableRollIndex();
        var roll = board.Rolls[index];
        var dieIndex = DieIndex(roll);
        board.Rolls[index] = WithTally(roll with
        {
            Dice = roll.Dice.Where((_, position) => position != dieIndex).ToArray()
        });
        return $"从 {RollLabel(roll)} 移除第 {dieIndex + 1} 颗骰，{DiceText([roll.Dice[dieIndex]])}";
    }

    private string ModifyRoll()
    {
        var index = EditableRollIndex();
        var roll = board.Rolls[index];
        var previous = roll.Modifiers;
        var note = input.OptionalText("note");
        var modifiers = new RollModifiers(
            Adjust("damage", previous.Damage), Adjust("surge", previous.Surge),
            Adjust("accuracy", previous.Accuracy), Adjust("block", previous.Block),
            Adjust("evade", previous.Evade), Adjust("pierce", previous.Pierce),
            Adjust("surgeSpent", previous.SurgeSpent), note is null ? previous.Notes : [.. previous.Notes, note],
            Adjust("dodge", previous.Dodge));
        board.Rolls[index] = WithTally(roll with { Modifiers = modifiers });
        return $"修正 {RollLabel(roll)}，伤害 {modifiers.Damage}，电 {modifiers.Surge}，距离 {modifiers.Accuracy}，"
            + $"格挡 {modifiers.Block}，抗电 {modifiers.Evade}，穿透 {modifiers.Pierce}，已花电 {modifiers.SurgeSpent}"
            + (modifiers.Dodge == 0 ? "" : $"，大防御 {modifiers.Dodge}")
            + (note is null ? "" : $"，{note}");
    }

    private static void CheckManualTarget(FigureView figure, bool allowReserve)
    {
        if (figure.IsWithdrawn || figure.Defeated || !allowReserve && !IsAttackFigure(figure))
            throw new OperationError("目标棋子不在场");
        if (figure.IsIncapacitated)
            throw new OperationError("目标已失去行动能力，换个目标");
    }

    private string ApplyAttack()
    {
        var index = EditableRollIndex();
        var roll = board.Rolls[index];
        if (roll.Tally is not { } tally)
            throw new OperationError("请选择一次攻击掷骰");
        var damage = tally.Hit == false ? 0 : tally.NetDamage;
        string label;
        var deferred = false;
        if (roll.TargetFigureId is { } figureId)
        {
            var figureIndex = Index(board.Figures, figureId, figure => figure.Id, "目标棋子");
            var figure = board.Figures[figureIndex];
            CheckManualTarget(figure, allowReserve: roll.Target is null);
            var attackerSeat = board.Figures.Find(f => f.Id == roll.AttackerFigureId)?.Owner;
            if (!FigureRules.CanBeAttackTarget(board, figure, attackerSeat))
                throw new OperationError("任务未允许攻击中立棋子");
            if (!FigureDamage.CanSufferDamage(board, figure, room.Package, primaryAttackSeat: attackerSeat))
            {
                if (rules is not null)
                    FigureDamage.NoteImmunity(rules, figure.Id, damage, roll.TargetAudience);
                damage = 0;
            }
            board.Figures[figureIndex] = figure with { Damage = checked(figure.Damage + damage) };
            label = GroupDisplay.InSentence(room, board, figure);
        }
        else
        {
            var target = roll.Target!;
            var (token, door, state) = RequireObject(target);
            if (state is not null && state.InstanceId != roll.TargetInstanceId)
                throw new OperationError("攻击目标已被替换");
            if (token?.IsIncapacitated == true || state?.IsIncapacitated == true)
                throw new OperationError(ObjectIncapacitated);
            if (!CanAttackObject(token?.AttackRules ?? state?.AttackRules,
                    board.Figures.Find(figure => figure.Id == roll.AttackerFigureId)))
                throw new OperationError(ObjectAttackerBlocked);
            label = token is not null ? TokenLabel(token) : DoorLabel.For(board.Map, door!);
            if (rules is null)
                ChangeDamage(token, door, state, damage);
            else
            {
                var before = damage;
                damage = ApplyObjectAttackDamage(rules, target, damage, "attack", roll.TargetAudience, roll.AttackerFigureId);
                deferred = before > 0 && damage == 0 && (token?.AttackRules ?? state?.AttackRules)?.Defense?.AdjacentHeroTest is not null;
            }
        }

        board.Rolls[index] = roll with { Applied = true };
        if (deferred)
            return $"结算 {RollLabel(roll)}，{label} 先进行减伤检定";
        return $"结算 {RollLabel(roll)}，{label} 增加 {damage} 点伤害";
    }

    private RollView WithTally(RollView roll)
    {
        if (roll.Kind == "free")
            return roll;

        var attack = roll.Dice.Where(die => die.Pool == "attack").Select(Face).ToArray();
        var defense = roll.Dice.Where(die => die.Pool == "defense").Select(Face).ToArray();
        var mod = roll.Modifiers;
        var damage = checked(attack.Sum(face => face.Damage) + mod.Damage);
        var surge = checked(attack.Sum(face => face.Surge) + mod.Surge);
        var accuracy = checked(attack.Sum(face => face.Accuracy) + mod.Accuracy);
        var block = checked(defense.Sum(face => face.Block) + mod.Block);
        var evade = checked(defense.Sum(face => face.Evade) + mod.Evade);
        var dodge = Math.Max(0, checked(defense.Sum(face => face.Dodge) + mod.Dodge));
        var netSurge = checked(Math.Max(0, surge - evade) - mod.SurgeSpent);
        var netBlock = checked(Math.Max(0, block - mod.Pierce));
        var netDamage = checked(Math.Max(0, damage - netBlock));
        var measure = roll.Measure!;
        bool? hit = dodge > 0 ? false : measure.Distance is not { } distance
            ? null : !measure.Ranged || accuracy >= distance;
        return roll with { Tally = new(damage, surge, accuracy, block, evade, dodge, netSurge, netDamage, hit) };
    }

    private int EditableRollIndex()
    {
        var index = Index(board.Rolls, input.Text("rollId"), roll => roll.Id, "掷骰");
        if (board.Rolls[index].Automatic)
            throw new OperationError("自动攻击由规则批次结算");
        if (board.Rolls[index].Applied)
            throw new OperationError("这次攻击已结算");
        return index;
    }

    private int DieIndex(RollView roll)
    {
        var index = input.Int("dieIndex");
        return index >= 0 && index < roll.Dice.Length ? index : throw new OperationError("骰子序号无效");
    }

    private RollDie[] Cast(string key, string pool)
    {
        var ids = input.TextArray(key) ?? throw OperationInput.Missing(key);
        if (ids.Length > DiceLimit)
            throw new OperationError($"一次最多掷 {DiceLimit} 颗骰");
        return ids.Select(id => CastDie(id, pool)).ToArray();
    }

    private RollDie CastDie(string id, string pool)
    {
        var stream = pool is "free" or "test" ? pool : "combat";
        return new(id, pool, room.Next(board, stream + ":" + id, Definition(id).Faces.Length));
    }

    private DieDef Definition(string id) => Find(room.Package.Dice, id, die => die.Id, "骰子");
    // 移除结果保留实体骰面、序号和重掷次数，固定修正仍单独计入。
    private DieFace Face(RollDie die) => die.ResultRemoved ? new(0, 0, 0, 0, 0, 0, null) : Definition(die.DieId).Faces[die.Face];

    private string DiceText(RollDie[] dice, bool showResult = false) => dice.Length == 0 ? "无骰子" :
        string.Join("、", dice.Select(die =>
        {
            var def = Definition(die.DieId);
            var label = $"{ContentName.Display(def.Name, def.NameZh)} 第 {die.Face + 1} 面";
            if (!showResult)
                return label;

            var face = def.Faces[die.Face];
            (int Count, string Name)[] values =
            [
                (face.Damage, "伤害"), (face.Surge, "电"), (face.Accuracy, "距离"),
                (face.Block, "格挡"), (face.Evade, "抗电"), (face.Dodge, "大防御")
            ];
            var results = values.Where(value => value.Count != 0).Select(value => $"{value.Name} {value.Count}").ToArray();
            return $"{label}（{(results.Length == 0 ? "空白" : string.Join("、", results))}）";
        }));

    private static string RollLabel(RollView roll) => roll.Label ?? $"第 {roll.Seq} 步掷骰";
    private int Adjust(string field, int previous) => checked(previous + (input.OptionalInt(field) ?? 0));

    private static void CheckDiceCount(int count)
    {
        if (count is < 1 or > DiceLimit)
            throw new OperationError($"骰数须为 1 到 {DiceLimit}");
    }
}
