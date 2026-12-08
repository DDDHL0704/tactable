using System.Security.Cryptography;
using Tactable.Server.Content;
using Tactable.Geometry;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private const int DiceLimit = 100;
    private const int RollLimit = 20;

    private string CreateRoll(bool attack)
    {
        var label = input.OptionalText("label");
        FigureView? attacker = null;
        FigureView? target = null;
        AttackMeasure? measure = null;
        RollDie[] dice;
        if (attack)
        {
            attacker = Find(board.Figures, input.Text("attackerFigureId"), figure => figure.Id, "攻击棋子");
            target = Find(board.Figures, input.Text("targetFigureId"), figure => figure.Id, "目标棋子");
            var unit = Find(room.Package.Units, attacker.UnitDefId, def => def.Id, "单位");
            var geometry = TableGeometry.For(board, room.Package.Settings?.Geometry);
            var measured = geometry.Measure(MeasureTarget.ForFigure(attacker.Id), MeasureTarget.ForFigure(target.Id));
            measure = new(measured.Distance, measured.Los, unit.Attack.Type == "ranged");
            dice = [.. Cast("attackDice", "attack"), .. Cast("defenseDice", "defense")];
            label ??= $"{attacker.Label} 攻击 {target.Label}";
        }
        else
        {
            dice = Cast("dice", "free");
        }

        CheckDiceCount(dice.Length);
        var roll = WithTally(new(RoomState.NewId(), room.Seq + 1, seat, attack ? "attack" : "free",
            label, attacker?.Id, target?.Id, measure, dice, new(0, 0, 0, 0, 0, 0, 0, []), null, false));
        board.Rolls.Add(roll);
        if (board.Rolls.Count > RollLimit)
            board.Rolls.RemoveAt(0);
        return $"掷骰{(label is null ? "" : $"（{label}）")}，{DiceText(dice)}";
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
            Adjust("surgeSpent", previous.SurgeSpent), note is null ? previous.Notes : [.. previous.Notes, note]);
        board.Rolls[index] = WithTally(roll with { Modifiers = modifiers });
        return $"修正 {RollLabel(roll)}，伤害 {modifiers.Damage}，涌动 {modifiers.Surge}，精度 {modifiers.Accuracy}，"
            + $"格挡 {modifiers.Block}，闪避 {modifiers.Evade}，穿透 {modifiers.Pierce}，已花涌动 {modifiers.SurgeSpent}"
            + (note is null ? "" : $"，{note}");
    }

    private string ApplyAttack()
    {
        var index = EditableRollIndex();
        var roll = board.Rolls[index];
        if (roll.Tally is not { } tally)
            throw new OperationError("请选择一次攻击掷骰");
        var figureIndex = Index(board.Figures, roll.TargetFigureId!, figure => figure.Id, "目标棋子");
        var figure = board.Figures[figureIndex];
        var damage = tally.Hit == false ? 0 : tally.NetDamage;
        board.Figures[figureIndex] = figure with { Damage = checked(figure.Damage + damage) };
        board.Rolls[index] = roll with { Applied = true };
        return $"结算 {RollLabel(roll)}，{figure.Label} 增加 {damage} 点伤害";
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
        var dodge = defense.Sum(face => face.Dodge);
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
        var def = Definition(id);
        return new(id, pool, RandomNumberGenerator.GetInt32(def.Faces.Length));
    }

    private DieDef Definition(string id) => Find(room.Package.Dice, id, die => die.Id, "骰子");
    private DieFace Face(RollDie die) => Definition(die.DieId).Faces[die.Face];

    private string DiceText(RollDie[] dice) => dice.Length == 0 ? "无骰子" :
        string.Join("、", dice.Select(die =>
        {
            var def = Definition(die.DieId);
            return $"{ContentName.Display(def.Name, def.NameZh)} 第 {die.Face + 1} 面";
        }));

    private static string RollLabel(RollView roll) => roll.Label ?? $"第 {roll.Seq} 步掷骰";
    private int Adjust(string field, int previous) => checked(previous + (input.OptionalInt(field) ?? 0));

    private static void CheckDiceCount(int count)
    {
        if (count is < 1 or > DiceLimit)
            throw new OperationError($"骰数须为 1 到 {DiceLimit}");
    }
}
