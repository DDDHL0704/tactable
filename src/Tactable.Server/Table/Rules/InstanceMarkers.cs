namespace Tactable.Server.Table.Rules;

internal static class InstanceMarkers
{
    internal const int PowerLimit = 2;
    internal const int MaximumPowerLimit = 32;
    internal static readonly (string Id, string Label, string Field, string ResultLabel)[] Power =
    [
        ("power.damage", "伤害强化标记", "damage", "伤害"),
        ("power.surge", "涌动强化标记", "surge", "涌动"),
        ("power.block", "格挡强化标记", "block", "格挡"),
        ("power.evade", "闪避强化标记", "evade", "闪避")
    ];

    internal static bool IsPower(string id) => Power.Any(marker => marker.Id == id);
    internal static int Count(InstanceMarkerView[]? markers, string id) =>
        markers?.FirstOrDefault(marker => marker.Id == id)?.Count ?? 0;

    internal static string Label(InstanceMarkerView[]? markers, string id, string? label = null) =>
        Power.FirstOrDefault(marker => marker.Id == id).Label
            ?? markers?.FirstOrDefault(marker => marker.Id == id)?.Label ?? label ?? id;

    internal static InstanceMarkerView[] Change(InstanceMarkerView[]? markers, string id, string label, int delta)
    {
        var result = (long)Count(markers, id) + delta;
        if (result > int.MaxValue)
            throw new OperationError("标记数量超出可记录范围");
        var other = (markers ?? []).Where(marker => marker.Id != id);
        return (result > 0 ? other.Append(new(id, label, (int)result)) : other)
            .OrderBy(marker => marker.Id, StringComparer.Ordinal).ToArray();
    }
}
