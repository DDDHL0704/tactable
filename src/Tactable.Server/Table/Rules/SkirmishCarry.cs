using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

// 任务里“可以拾取某物”的规则。同一种标记在别的任务里可能不能拾取，所以写在场景上，不写在标记定义上。
internal static class SkirmishCarry
{
    internal static SkirmishCarryRule? Rule(RoomState room, BoardState board, string? tokenDefId) =>
        tokenDefId is null ? null : Rules(room, board).FirstOrDefault(rule => rule.TokenDefIds.Contains(tokenDefId));

    private static SkirmishCarryRule[] Rules(RoomState room, BoardState board) =>
        SkirmishControl.Scenario(room, board)?.Carry ?? [];

    internal static IEnumerable<TokenView> Carried(BoardState board, string figureId, string[]? tokenDefIds) =>
        board.Interaction.Carriers.Count == 0 ? []
            : board.Tokens.Where(token => board.Interaction.Carriers.GetValueOrDefault(token.Id) == figureId
                && (tokenDefIds is null || token.DefId is { } defId && tokenDefIds.Contains(defId)));

    // 上限按整条规则数。几种标记写在一条规则里时，合起来不能超过上限。
    internal static string? Unavailable(BoardState board, SkirmishCarryRule rule, FigureView figure, TokenView token)
    {
        if (rule.TokenOwner == "owner" && token.Owner != figure.Owner)
            return "只能拾取属于本方的标记";
        if (rule.TokenOwner == "opponent" && token.Owner != EffectRuntime.Opponent(figure.Owner))
            return "只能拾取属于对方的标记";
        if (rule.BaseSize is { } size && (figure.W != size.W || figure.H != size.H))
            return "这枚棋子的体型不能拾取这种标记";
        return rule.Limit is { } limit && Carried(board, figure.Id, rule.TokenDefIds).Count() >= limit
            ? $"每枚棋子最多携带 {limit} 个这种标记" : null;
    }

    // 只隔一条不可通行的边或一个角时，这种标记不算在旁边。一般规则里照样相邻，所以只在拾取时另查。
    internal static bool AcrossImpassable(RoomState room, BoardState board, SkirmishCarryRule rule, FigureView figure, TokenView token)
    {
        if (!rule.BlockedByImpassable)
            return false;
        var cell = new Cell(token.X, token.Y);
        var cells = BoardActions.OccupiedCells(board, figure);
        var geometry = TableGeometry.For(board, room.Package, figure);
        return geometry.IsAdjacent(MeasureTarget.ForFigure(figure.Id), MeasureTarget.At(cell))
            && !geometry.StepNeighbors(cell).Any(cells.Contains);
    }

    internal static string? AttackBlocked(RoomState room, BoardState board, FigureView figure)
    {
        if (board.Interaction.Carriers.Count == 0)
            return null;
        var token = Rules(room, board).Where(rule => rule.NoAttackBaseSize is { } size && figure.W == size.W && figure.H == size.H)
            .SelectMany(rule => Carried(board, figure.Id, rule.TokenDefIds)).FirstOrDefault();
        return token is null ? null : $"携带{token.Label}时不能攻击";
    }

    internal static bool DeniesVictory(RoomState room, BoardState board, string seat) => board.Interaction.Carriers.Count > 0
        && Rules(room, board).Where(rule => rule.DenyOpponentVictory).Any(rule => board.Figures.Any(figure =>
            figure.Owner != seat && EffectRuntime.InPlay(figure) && Carried(board, figure.Id, rule.TokenDefIds).Any()));

    internal static int Speed(RoomState room, BoardState board, FigureView figure) =>
        Bonus(room, board, figure.Id, rule => rule.Speed);

    internal static int Health(RoomState room, BoardState board, string figureId) =>
        Bonus(room, board, figureId, rule => rule.Health);

    // 一条规则默认只加一次，多带几个不叠加。写了 stack 的按个数加。
    private static int Bonus(RoomState room, BoardState board, string figureId, Func<SkirmishCarryRule, int> value) =>
        board.Interaction.Carriers.Count == 0 ? 0
            : Rules(room, board).Where(rule => value(rule) != 0).Sum(rule =>
            {
                var count = Carried(board, figureId, rule.TokenDefIds).Count();
                return value(rule) * (rule.Stack ? count : Math.Min(count, 1));
            });

    // 拾取后失去移动点，不够就全部失去。没在激活的棋子没有移动点可失去。
    internal static void LoseMovement(RuleBatchContext rules, FigureView figure, TokenView token)
    {
        var board = rules.Board;
        if (Rule(rules.Room, board, token.DefId) is not { MovementLoss: > 0 } rule || board.Activation?.FigureId != figure.Id)
            return;
        var lost = Math.Min(rule.MovementLoss, board.ActionState.MovementPoints);
        if (lost <= 0)
            return;
        board.ActionState = board.ActionState with { MovementPoints = board.ActionState.MovementPoints - lost };
        rules.Log("token.pickup", $"{GroupDisplay.InSentence(rules.Room, board, figure)}因拾取标记失去 {lost} 点移动", FigureDamage.Audience(board, figure.Id));
    }

    // 拾取、转交、掉落和移除都可能改变生命。统一在每步结算后核对，失去加成后伤害够了就按现有流程击败。
    internal static void RefreshHealth(RuleBatchContext rules)
    {
        var board = rules.Board;
        if (!Rules(rules.Room, board).Any(rule => rule.Health != 0))
            return;
        foreach (var before in board.Figures.Where(figure => EffectRuntime.InPlay(figure)
            && (figure.EffectHealthDelta != 0 || Health(rules.Room, board, figure.Id) != 0)).ToArray())
        {
            EffectRuntime.RefreshHealth(rules.Room, board, before.Id);
            FigureDamage.RecheckHealthLoss(rules, before);
        }
    }

    internal static bool Valid(ScenarioDef scenario, HashSet<string> tokenDefIds) => scenario.Carry is not { } rules
        || scenario.Script is null && rules.Length > 0
            && rules.All(rule => rule is { TokenDefIds.Length: > 0, Limit: null or > 0, MovementLoss: >= 0, BaseSize: null or { W: > 0, H: > 0 },
                    NoAttackBaseSize: null or { W: > 0, H: > 0 },
                    TokenOwner: null or "owner" or "opponent" }
                && rule.TokenDefIds.All(tokenDefIds.Contains))
            && rules.SelectMany(rule => rule.TokenDefIds).ToArray() is var ids && ids.Distinct().Count() == ids.Length
            && !ids.Contains(scenario.SkirmishControl?.TokenDefId);
}
