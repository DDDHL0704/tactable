namespace Tactable.Server.Content;

internal static partial class PackageValidation
{
    // 随机暗放和随机堆的内容本来就公开，秘密只在哪枚落到哪格。组内背面不同会直接认出来，所以要求一致。
    private static void ValidateSkirmishTokens(PackageDef package, ScenarioDef scenario, MapDef map)
    {
        var definitions = package.Tokens.ToDictionary(token => token.Id, StringComparer.Ordinal);
        bool SameBack(string[] ids) => ids.Select(id => (definitions[id].Kind, definitions[id].BackImage, definitions[id].BackColor))
            .Distinct().Count() == 1 && ids.All(id => !definitions[id].TwoSided);

        Require(scenario.Script is null || scenario.RandomTokens is null && scenario.TokenPools is null,
            $"场景 {scenario.Id} 有剧本，随机标记请用剧本动作");
        foreach (var group in scenario.RandomTokens ?? [])
            Require(group is { DefIds.Length: > 0, Cells.Length: > 0 } && group.Cells.Length <= group.DefIds.Length
                && group.DefIds.All(id => id is not null && definitions.ContainsKey(id)) && SameBack(group.DefIds)
                && group.Cells.All(cell => cell is [var x, var y] && IsPlayableCell(map, x, y)),
                $"场景 {scenario.Id} 的随机暗放无效。标记须同类、同背面、不是双面标记，枚数不少于格数，格子在地图内");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pool in scenario.TokenPools ?? [])
            Require(pool is { DefIds.Length: > 0 } && !string.IsNullOrWhiteSpace(pool.Id) && ids.Add(pool.Id)
                && !string.IsNullOrWhiteSpace(pool.Name)
                && pool.DefIds.All(id => id is not null && definitions.ContainsKey(id)) && SameBack(pool.DefIds)
                && pool.FaceUpDefIds?.All(pool.DefIds.Contains) != false,
                $"场景 {scenario.Id} 的随机堆无效。编号不能重复，标记须同类、同背面、不是双面标记，开局亮着的要在堆里");
    }
}
