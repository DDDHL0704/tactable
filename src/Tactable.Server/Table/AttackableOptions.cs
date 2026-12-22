using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal static class AttackableOptions
{
    public static bool Valid(JsonElement value, HashSet<string> dice)
    {
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return true;
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("health", out var health)
            || health.ValueKind != JsonValueKind.Number || !health.TryGetInt32(out var amount) || amount <= 0)
            return false;

        try
        {
            return Valid(Read(value, null), dice);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool Valid(AttackableDef? value, HashSet<string> dice)
    {
        if (value is null)
            return true;
        if (value.Health <= 0 || value.AttackerSeats?.All(StoryValidation.IsSeat) == false
            || value.IgnoreFigureBlockerSeat is { } seat && !StoryValidation.IsSeat(seat))
            return false;
        if (value.Defense is not { } defense)
            return true;
        return defense.AdjacentHeroTest is (null or "strength" or "insight" or "tech")
            && defense.Block >= 0 && defense.Dice?.All(dice.Contains) != false
            && (defense.ThreatResponse is null or { Cost: > 0, Block: > 0 })
            && (defense.AdjacentBlock is null || defense.AdjacentBlock is { Block: > 0 } adjacent
                && StoryValidation.IsSeat(adjacent.Seat) && (long)defense.Block + adjacent.Block <= int.MaxValue);
    }

    public static AttackableDef? Read(JsonElement value, AttackableDef? fallback) => value.ValueKind switch
    {
        JsonValueKind.Undefined => fallback,
        JsonValueKind.Null => null,
        _ => value.Deserialize<AttackableDef>(Database.Json)
    };

    public static (int? Health, ObjectAttackRules? Rules) Update(JsonElement value, int? health, ObjectAttackRules? rules)
    {
        if (value.ValueKind == JsonValueKind.Undefined)
            return (health, rules);
        if (Read(value, null) is not { } definition)
            return (null, null);

        // 只改生命的动作会保留当前攻击规则。
        var updated = definition with
        {
            RetainOnDefeat = value.TryGetProperty("retainOnDefeat", out _) ? definition.RetainOnDefeat : rules?.RetainOnDefeat == true,
            IgnoreFigureBlockers = value.TryGetProperty("ignoreFigureBlockers", out _)
                ? definition.IgnoreFigureBlockers : rules?.IgnoreFigureBlockers == true,
            IgnoreFigureBlockerSeat = value.TryGetProperty("ignoreFigureBlockerSeat", out _)
                ? definition.IgnoreFigureBlockerSeat : rules?.IgnoreFigureBlockerSeat,
            HeroAttackersOnly = value.TryGetProperty("heroAttackersOnly", out _)
                ? definition.HeroAttackersOnly : rules?.HeroAttackersOnly == true,
            AttackerSeats = value.TryGetProperty("attackerSeats", out _) ? definition.AttackerSeats : rules?.AttackerSeats,
            Defense = value.TryGetProperty("defense", out _) ? definition.Defense : rules?.Defense
        };
        return (updated.Health, Rules(updated));
    }

    public static bool Same(AttackableDef? first, AttackableDef? second) =>
        first?.Health == second?.Health
        && (first?.RetainOnDefeat == true) == (second?.RetainOnDefeat == true)
        && (first?.IgnoreFigureBlockers == true) == (second?.IgnoreFigureBlockers == true)
        && first?.IgnoreFigureBlockerSeat == second?.IgnoreFigureBlockerSeat
        && (first?.HeroAttackersOnly == true) == (second?.HeroAttackersOnly == true)
        && (first?.AttackerSeats is { } seats
            ? second?.AttackerSeats is { } other && seats.ToHashSet().SetEquals(other)
            : second?.AttackerSeats is null)
        && (first?.Defense?.Block ?? 0) == (second?.Defense?.Block ?? 0)
        && (first?.Defense?.Dice ?? []).SequenceEqual(second?.Defense?.Dice ?? [])
        && first?.Defense?.AdjacentHeroTest == second?.Defense?.AdjacentHeroTest
        && first?.Defense?.AdjacentBlock == second?.Defense?.AdjacentBlock
        && first?.Defense?.ThreatResponse == second?.Defense?.ThreatResponse;

    public static ObjectAttackRules? Rules(ObjectAttackRules? definition) =>
        definition is null or { AttackerSeats: null, HeroAttackersOnly: false, Defense: null, RetainOnDefeat: false, IgnoreFigureBlockers: false, IgnoreFigureBlockerSeat: null } ? null
            : new() { AttackerSeats = definition.AttackerSeats, HeroAttackersOnly = definition.HeroAttackersOnly,
                Defense = definition.Defense,
                RetainOnDefeat = definition.RetainOnDefeat, IgnoreFigureBlockers = definition.IgnoreFigureBlockers,
                IgnoreFigureBlockerSeat = definition.IgnoreFigureBlockerSeat };

    public static bool IsIncapacitated(ObjectAttackRules? rules, int? health, int damage) =>
        rules?.RetainOnDefeat == true && damage >= health;

    public static TokenView Initialize(TokenView token, AttackableDef? definition) =>
        token with { Health = definition?.Health, Damage = definition is null ? null : 0, AttackRules = Rules(definition) };
}
