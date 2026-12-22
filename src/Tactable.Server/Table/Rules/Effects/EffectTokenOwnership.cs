using System.Text.Json;
using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    // 标记已经离场，响应需要的内容都记在窗口里。剧本房间另有自己的标记移除事件。
    internal static void TokenDestroyed(RuleBatchContext rules, TokenView token, string seat, string? figureId, int damage)
    {
        if (rules.Room.Mode == "skirmish" && rules.Story is null)
            Enqueue(rules, RuleTiming.TokenDestroyed, $"token:{token.Id}", new(seat, figureId, Values: Fields(
                ("destroyed.tokenDefId", token.DefId), ("destroyed.owner", token.Owner), ("destroyed.seat", seat),
                ("destroyed.figure", figureId), ("destroyed.space", $"cell:{token.X}:{token.Y}"), ("destroyed.damage", damage))));
    }
}

internal sealed partial class EffectExecution
{
    private string? TokenOwner(string? side) => side switch
    {
        "owner" => Seat,
        "opponent" => EffectRuntime.Opponent(Seat),
        _ => null
    };

    // 原地换成另一种标记或换归属。携带关系和位置不变，换定义时按新定义重置生命。
    private void ChangeToken()
    {
        if (Target(legal: item => Board.Tokens.Any(token => token.Id == item.Id)) is not { } target)
            return;
        var index = Board.Tokens.FindIndex(token => token.Id == target.Id);
        var token = Board.Tokens[index];
        if (ArgText("tokenDefId") is { } defId && defId != token.DefId)
        {
            var definition = rules.Room.Package.Tokens.Single(item => item.Id == defId);
            token = AttackableOptions.Initialize(token with
            {
                DefId = defId, Label = ContentName.Display(definition.Name, definition.NameZh), Color = definition.Color,
                BackImage = definition.BackImage, BackColor = definition.BackColor, Terrain = definition.Terrain
            }, definition.Attackable);
        }
        if (ArgText("owner") is { } side)
            token = token with { Owner = TokenOwner(side) };
        if (token == Board.Tokens[index])
            return;
        var previous = Board.Tokens[index];
        Board.Tokens[index] = token;
        rules.Log("token.change", previous.Label == token.Label ? $"{token.Label} 换了归属"
            : $"{previous.Label} 换成 {token.Label}", Audience);
        state.Changed = true;
    }
}
