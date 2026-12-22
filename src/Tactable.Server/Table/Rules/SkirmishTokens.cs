using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules;

internal sealed record PooledToken(string DefId, bool FaceUp);

// 任务牌的随机暗放和放在一旁的随机堆。
internal static class SkirmishTokens
{
    internal static IEnumerable<TokenView> PlaceRandom(PackageDef package, ScenarioDef scenario)
    {
        foreach (var group in scenario.RandomTokens ?? [])
        {
            var faces = Shuffle(group.DefIds);
            for (var i = 0; i < group.Cells.Length; i++)
            {
                var definition = package.Tokens.Single(token => token.Id == faces[i]);
                // 组内同类，所以能不能拾取是公开的，只有具体哪一种是秘密。
                var token = new TokenView(RoomState.NewId(), definition.Id, ContentName.Display(definition.Name, definition.NameZh),
                    definition.Color, group.Cells[i][0], group.Cells[i][1], false, null)
                {
                    BackImage = definition.BackImage, BackColor = definition.BackColor,
                    Kind = definition.Kind == "objective" ? definition.Kind : null
                };
                yield return AttackableOptions.Initialize(token, definition.Attackable);
            }
        }
    }

    internal static Dictionary<string, PooledToken[]>? Pools(ScenarioDef scenario) => scenario.TokenPools?.ToDictionary(
        pool => pool.Id, pool => pool.DefIds.Select(id => new PooledToken(id, pool.FaceUpDefIds?.Contains(id) == true)).ToArray());

    internal static TokenPoolView[]? View(RoomState room)
    {
        if (room.Board.TokenPools is not { } pools || SkirmishControl.Scenario(room, room.Board)?.TokenPools is not { } definitions)
            return null;
        return definitions.Where(pool => pools.ContainsKey(pool.Id)).Select(pool => new TokenPoolView(pool.Id,
            ContentName.Display(pool.Name, pool.NameZh),
            pools[pool.Id].Where(token => token.FaceUp).Select(token => token.DefId).ToArray(),
            pools[pool.Id].Count(token => !token.FaceUp))).ToArray();
    }

    private static string[] Shuffle(string[] ids)
    {
        string[] result = [.. ids];
        for (var last = result.Length - 1; last > 0; last--)
        {
            var chosen = ReplayRandom.GetInt32(last + 1);
            (result[last], result[chosen]) = (result[chosen], result[last]);
        }
        return result;
    }
}
