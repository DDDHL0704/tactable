using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

// 翻标记和随机堆。剧本桌面有自己的翻面动作和可见范围，这里只处理没有剧本的桌面。
internal sealed partial class EffectExecution
{
    private bool OnSide(EffectTarget target, string side) =>
        Board.Tokens.Find(token => token.Id == target.Id) is { } token && token.FaceUp == (side == "front");

    private void FlipToken()
    {
        if (Board.Story is not null)
            return;
        var side = ArgText("side");
        var target = Target(legal: item => item.Kind == "token" && (side is null || !OnSide(item, side)),
            optional: Read<bool>("optional"));
        if (target is null)
            return;
        var index = Board.Tokens.FindIndex(token => token.Id == target.Id);
        var token = Board.Tokens[index];
        // 效果翻回背面时没有人能单独偷看，双面标记本来就公开。
        Board.Tokens[index] = TokenFaces.Turn(token, !token.FaceUp, null);
        rules.Log("token.flip", $"{EffectLabel}，{token.Label}（{CellLabel.For(token.X, token.Y)}）翻到{(token.FaceUp ? "背面" : "正面")}");
        state.Changed = true;
    }

    private void DrawPoolToken()
    {
        var id = ArgText("pool")!;
        if (Board.TokenPools?.GetValueOrDefault(id) is not { } pool)
            return;
        var dark = Enumerable.Range(0, pool.Length).Where(i => !pool[i].FaceUp).ToArray();
        if (dark.Length == 0)
        {
            rules.Log("token.pool", $"{EffectLabel}，「{PoolName(id)}」没有可翻的暗面标记");
            return;
        }

        var chosen = dark[ReplayRandom.GetInt32(dark.Length)];
        var drawn = pool[chosen] with { FaceUp = true };
        // 先抽再处理原来亮着的，刚翻回去的标记这次抽不到。
        var previous = ArgText("previous");
        Board.TokenPools[id] = pool.Select((token, i) => i == chosen ? drawn
                : previous == "hide" ? token with { FaceUp = false } : token)
            .Where((token, i) => i == chosen || previous != "discard" || !token.FaceUp).ToArray();
        var definition = rules.Room.Package.Tokens.Single(token => token.Id == drawn.DefId);
        rules.Log("token.pool", $"{EffectLabel}，从「{PoolName(id)}」翻开{ContentName.Display(definition.Name, definition.NameZh)}");
        state.Changed = true;
        if (Read<Dictionary<string, EffectOp[]>>("cases")?.GetValueOrDefault(drawn.DefId) is { } operations)
            Insert(operations);
    }

    private void HidePoolTokens()
    {
        var id = ArgText("pool")!;
        if (Board.TokenPools?.GetValueOrDefault(id) is not { } pool || !pool.Any(token => token.FaceUp))
            return;
        Board.TokenPools[id] = pool.Select(token => token with { FaceUp = false }).ToArray();
        rules.Log("token.pool", $"{EffectLabel}，「{PoolName(id)}」全部翻回背面");
        state.Changed = true;
    }

    private bool PoolShows(string pool, string defId) =>
        Board.TokenPools?.GetValueOrDefault(pool)?.Any(token => token.FaceUp && token.DefId == defId) == true;

    private string PoolName(string id) => SkirmishControl.Scenario(rules.Room, Board)?.TokenPools?.FirstOrDefault(pool => pool.Id == id)
        is { } pool ? ContentName.Display(pool.Name, pool.NameZh) : id;

    // 本方开局选的是场景里哪一个部署区。先手轮换不改变归属。
    private bool SelectedZone(string zone) =>
        rules.Room.Mode == "skirmish" && (Board.SkirmishZonesSwapped ? EffectRuntime.Opponent(Seat) : Seat) == zone;
}
