using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using static Tactable.Server.Content.PackageValidation;

namespace Tactable.Server.Content;

internal sealed partial class EffectValidation
{
    // 区域编号写错时效果会静默选不到东西，导入时就指出来。有剧本的场景另有阶段区域，不在这里查。
    private static void ValidateMissionRegions(PackageDef package, EffectDef effect, string label)
    {
        if (effect.Source.Kind != "scenario"
            || package.Scenarios.First(item => item.Id == effect.Source.Ref) is not { Script: null } scenario
            || scenario.Regions is null && !scenario.HasSkirmishZones())
            return;
        var known = (scenario.Regions ?? []).Select(region => region.Id)
            .Concat(package.Maps.First(map => map.Id == scenario.MapId).TileCells?.Keys ?? Enumerable.Empty<string>())
            .Append(SkirmishRegions.OwnZone).Append(SkirmishRegions.OpponentZone).ToHashSet(StringComparer.Ordinal);
        foreach (var id in RegionIds(JsonSerializer.SerializeToElement(effect, Database.Json)))
            Require(known.Contains(id), $"{label}引用的区域 {id} 不存在");
    }

    private static IEnumerable<string> RegionIds(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
            return value.EnumerateArray().SelectMany(RegionIds);
        if (value.ValueKind != JsonValueKind.Object)
            return [];
        string? Field(string name) => value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() : null;
        var ids = new[] { Field("regionId"), Field("kind") == "region" ? Field("selector") : null,
            Field("type") == "regionControlled" ? Field("ref") : null };
        return ids.OfType<string>().Concat(value.EnumerateObject().SelectMany(item => RegionIds(item.Value)));
    }
}
