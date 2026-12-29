using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules;

public sealed record DamageChance(int Value, double P);
public sealed record AttackOdds(double Hit, double FullDodge, double AccuracyMean, double SurgeMean,
    double DamageRolledMean, double BlockMean, double DamageMean, DamageChance[] Damage, double? Defeat);

internal sealed class AttackForecast(AttackModifiers modifiers, int? need, bool forcedMiss, SurgeAbility[] abilities)
{
    // 同一批涌动的可选花法只取决于可用点数。合并相同结果，不枚举购买顺序。
    private readonly Dictionary<int, AttackModifiers[]> purchases = [];

    private AttackModifiers[] Purchases(int budget)
    {
        if (purchases.TryGetValue(budget, out var cached))
            return cached;
        var states = new HashSet<(int Spent, AttackModifiers Bonus)> { (0, new()) };
        foreach (var ability in abilities)
        {
            var e = ability.Effects;
            if (ability.Cost <= 0 || e.Damage == 0 && e.Pierce == 0 && e.Accuracy == 0)
                continue;
            foreach (var (spent, bonus) in states.ToArray())
                for (var n = 1; n <= Math.Min(ability.MaxUses, (budget - spent) / ability.Cost); n++)
                    states.Add((spent + n * ability.Cost, bonus with
                    {
                        Damage = bonus.Damage + n * e.Damage, Pierce = bonus.Pierce + n * e.Pierce,
                        Accuracy = bonus.Accuracy + n * e.Accuracy
                    }));
        }
        return purchases[budget] = states.Select(s => s.Bonus).Distinct().ToArray();
    }

    internal (bool Hit, int Damage) Best(DieFace face)
    {
        if (forcedMiss || face.Dodge + modifiers.Dodge > 0)
            return (false, 0);
        var best = -1;
        foreach (var bonus in Purchases(Surges(face)))
        {
            if (face.Accuracy + modifiers.Accuracy + bonus.Accuracy < need)
                continue;
            best = Math.Max(best, AttackResolver.NetDamage(face.Damage + modifiers.Damage + bonus.Damage,
                face.Block + modifiers.Block, modifiers.Pierce + bonus.Pierce));
        }
        return (best >= 0, Math.Max(0, best));
    }

    private int Surges(DieFace face) =>
        Math.Max(0, face.Surge + modifiers.Surge - Math.Max(0, face.Evade + modifiers.Evade));

    internal static DieFace Add(DieFace sum, DieFace f, bool attacking) =>
        attacking
            ? sum with { Damage = sum.Damage + f.Damage, Surge = sum.Surge + f.Surge, Accuracy = sum.Accuracy + f.Accuracy }
            : sum with { Block = sum.Block + f.Block, Evade = sum.Evade + f.Evade, Dodge = sum.Dodge + f.Dodge };

    internal AttackOdds Evaluate(IEnumerable<DieFace[]> attack, IEnumerable<DieFace[]> defense, int? health)
    {
        // 每加一颗骰立即合并同值结果，保留重复骰面的权重。
        var distribution = new Dictionary<DieFace, double> { [new(0, 0, 0, 0, 0, 0, null)] = 1 };
        foreach (var (faces, attacking) in attack.Select(d => (d, true)).Concat(defense.Select(d => (d, false))))
        {
            var next = new Dictionary<DieFace, double>();
            foreach (var (sum, weight) in distribution)
                foreach (var f in faces)
                {
                    var key = Add(sum, f, attacking);
                    next[key] = next.GetValueOrDefault(key) + weight;
                }
            distribution = next;
        }

        double hit = 0, dodge = 0, accuracy = 0, surge = 0, raw = 0, block = 0, damage = 0, defeat = 0;
        var values = new SortedDictionary<int, double>();
        foreach (var (face, weight) in distribution)
        {
            var (success, net) = Best(face);
            if (success) hit += weight;
            if (face.Dodge + modifiers.Dodge > 0) dodge += weight;
            if (net >= health) defeat += weight;
            accuracy += (face.Accuracy + modifiers.Accuracy) * weight;
            surge += Surges(face) * weight;
            raw += face.Damage * weight;
            block += Math.Max(0, face.Block + modifiers.Block) * weight;
            damage += net * weight;
            values[net] = values.GetValueOrDefault(net) + weight;
        }
        var total = distribution.Values.Sum();
        return new(hit / total, dodge / total, accuracy / total, surge / total, raw / total, block / total,
            damage / total, values.Select(pair => new DamageChance(pair.Key, pair.Value / total)).ToArray(),
            health is null ? null : defeat / total);
    }
}
