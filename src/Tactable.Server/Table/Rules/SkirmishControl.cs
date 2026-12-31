using Tactable.Server.Content;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static class SkirmishControl
{
    internal static ScenarioDef? Scenario(RoomState room, BoardState board) => room.Mode == "skirmish"
        ? room.Package.Scenarios.FirstOrDefault(s => s.Id == (board.SkirmishScenarioId ?? room.ScenarioId))
        : null;

    internal static SkirmishControlRule? Rule(RoomState room, BoardState board) =>
        Scenario(room, board)?.SkirmishControl;

    internal static IEnumerable<ScenarioZone> Zones(ScenarioDef scenario, BoardState board, string seat)
    {
        if (board.SkirmishZonesSwapped)
            seat = EffectRuntime.Opponent(seat);
        return scenario.Zones.Where(zone => zone.Seat == seat);
    }

    internal static bool InZone(ScenarioDef scenario, BoardState board, FigureView figure, string seat)
    {
        var zones = Zones(scenario, board, seat);
        return BoardActions.OccupiedCells(board, figure).Any(cell =>
            zones.Any(zone => zone.Cells.Any(point => point is [var x, var y] && x == cell.X && y == cell.Y)));
    }

    private static IEnumerable<TokenView> Cargo(BoardState board, FigureView figure, SkirmishDeliveryRule rule) =>
        board.Tokens.Where(token => token.DefId == rule.TokenDefId
            && board.Interaction.Carriers.GetValueOrDefault(token.Id) == figure.Id);

    internal static int DeliveryPenalty(RoomState room, BoardState board, FigureView figure) =>
        board.Interaction.Carriers.Count > 0 && Scenario(room, board)?.SkirmishDelivery is { } rule
            && Cargo(board, figure, rule).Any() ? rule.SpeedPenalty : 0;

    private static void ScoreDeliveries(RuleBatchContext rules, ScenarioDef scenario, SkirmishDeliveryRule rule)
    {
        var board = rules.Board;
        // 按携带者计分。同一枚棋子带回多个标记时一起交付，速度也只减一次。
        foreach (var figure in board.Figures.Where(EffectRuntime.InPlay))
        {
            var cargo = Cargo(board, figure, rule).ToArray();
            if (cargo.Length == 0 || !InZone(scenario, board, figure, figure.Owner))
                continue;
            var actions = new BoardActions(rules.Room, board, figure.Owner, default);
            foreach (var token in cargo)
                actions.RemoveBoardToken(token);
            Award(rules, figure.Owner, rule.Points, $"交付 {cargo.Length} 枚{cargo[0].Label}");
        }
    }

    internal static void Award(RuleBatchContext rules, string seat, int points, string reason)
    {
        var board = rules.Board;
        var score = board.Trackers.FindIndex(t => t.Id == $"vp-{seat}");
        ModePreset.SetTracker(rules.Room, board, score, (long)board.Trackers[score].Value + points, rules, reason);
        rules.Log("skirmish.score", $"{rules.Room.Seats[seat].Label} {reason}，获得 {points} 胜利分");
    }

    internal static void Setup(RuleBatchContext rules)
    {
        var board = rules.Board;
        if (Rule(rules.Room, board)?.Markers is not { } supply)
            return;
        // 只在开局分配一次，轮末交换先手不交换标记。
        foreach (var seat in new[] { "p1", "p2" })
        {
            var label = seat == board.Initiative ? supply.InitiativeLabel : supply.OpponentLabel;
            board.Trackers.Add(new($"control-{seat}", label, seat, supply.Count));
            rules.Log("skirmish.control", $"{rules.Room.Seats[seat].Label} 领取 {supply.Count} 枚{label}");
        }
    }

    internal static void Score(RuleBatchContext rules)
    {
        var board = rules.Board;
        if (!board.SkirmishSetupCompleted || Scenario(rules.Room, board) is not { } scenario)
            return;
        if (scenario.SkirmishDelivery is { } delivery)
        {
            ScoreDeliveries(rules, scenario, delivery);
            rules.SettleScore();
            if (board.SkirmishResult is not null)
                return;
        }
        if (scenario.SkirmishControl is not { } rule)
            return;

        board.ControlFlips.Clear();
        var geometry = TableGeometry.For(board, rules.Room.Package);
        for (var i = 0; i < board.Tokens.Count; i++)
        {
            var token = board.Tokens[i];
            if (token.DefId != rule.TokenDefId || !token.FaceUp && rule.BackPoints is null
                || TableGeometry.TokenController(rules.Room, board, token, geometry) is not { } seat)
                continue;

            if (rule.Markers is not null)
            {
                var id = $"control-{seat}";
                var index = board.Trackers.FindIndex(t => t.Id == id);
                if (index < 0 || board.Trackers[index].Value <= 0 || InstanceMarkers.Count(token.Markers, id) > 0)
                    continue;
                var supply = board.Trackers[index];
                board.Trackers[index] = supply with { Value = supply.Value - 1 };
                board.Tokens[i] = token with { Markers = InstanceMarkers.Change(token.Markers, id, supply.Name, 1) };
            }

            var points = token.FaceUp ? rule.Points : rule.BackPoints!.Value;
            Award(rules, seat, points, $"控制{token.Label}");
        }
    }
}
