using System.Text.Json;
using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private bool IsCarrying(EffectTarget target, CarryingSpec spec) => target.Figure is { } figure
        && SkirmishCarry.Carried(Board, figure.Id, spec.TokenDefIds).Count() >= (spec.MinCount ?? 1);

    private bool IsCarriedBy(EffectTarget token, string bearer)
    {
        if (!Board.Interaction.Carriers.TryGetValue(token.Id, out var figureId))
            return bearer == "none";
        return bearer switch
        {
            "owner" or "opponent" => Board.Figures.Find(figure => figure.Id == figureId)?.Owner
                == (bearer == "owner" ? Seat : EffectRuntime.Opponent(Seat)),
            "none" => false,
            _ => figureId == Reference(bearer)
        };
    }

    // 弃掉的标记离开地图。放下的标记留在棋子所在格，别人还能再拾取。
    private void ReleaseCarried(bool drop)
    {
        var defIds = Read<string[]>("tokenDefIds");
        if (FigureTarget() is not { } figure)
            return;
        var carried = SkirmishCarry.Carried(Board, figure.Id, defIds).OrderBy(token => token.Id, StringComparer.Ordinal).ToArray();
        // 同一条里的标记作用相同，不必再问弃哪一枚。
        var tokens = ArgText("count") == "all" ? carried : carried.Take(Number("count", 1, fallback: 1)).ToArray();
        if (ArgText("storeAs") is { } key)
            state.Values[key] = JsonSerializer.SerializeToElement(tokens.Length);
        if (tokens.Length == 0)
            return;
        if (drop)
            BoardActions.QueueCarriedDrop(rules, figure, tokens.Select(token => token.Id).ToArray());
        else
        {
            var actions = new BoardActions(rules.Room, Board, Seat, default);
            foreach (var token in tokens)
                actions.RemoveBoardToken(token);
            rules.Log("token.remove", $"{GroupDisplay.InSentence(rules.Room, Board, figure)}弃掉携带的 {tokens.Length} 枚{tokens[0].Label}", Audience,
                changes: tokens.Select(token => new LogChange("token.remove", TokenId: token.Id)).ToArray());
        }
        state.Changed = true;
    }

    // 不花互动，由任务直接让棋子拾取。上限和体型照样要守。
    private void PickUpToken()
    {
        var token = Board.Tokens.Find(item => item.Id == Reference(ArgText("token")));
        if (token is null || Board.Interaction.Carriers.ContainsKey(token.Id))
            return;
        var rule = SkirmishCarry.Rule(rules.Room, Board, token.DefId);
        var target = Target(legal: item => item.Figure is { } candidate
            && (rule is null || SkirmishCarry.Unavailable(Board, rule, candidate, token) is null),
            prompt: $"选择由谁拾取{token.Label}", optional: Read<bool>("optional"));
        if (target?.Figure is not { X: { } x, Y: { } y } figure)
            return;
        BoardActions.ChangeTokenCarrier(Board, token, new(token.Id, new(x, y), figure.Id));
        rules.Log("token.pickup", $"{GroupDisplay.InSentence(rules.Room, Board, figure)}拾取 {token.Label}", Audience);
        SkirmishCarry.LoseMovement(rules, figure, token);
        state.Changed = true;
    }
}
