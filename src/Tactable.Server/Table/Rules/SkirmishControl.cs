using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules;

internal static class SkirmishControl
{
    internal static SkirmishControlRule? Rule(RoomState room, BoardState board) => room.Mode == "skirmish"
        ? room.Package.Scenarios.Single(s => s.Id == (board.SkirmishScenarioId ?? room.ScenarioId)).SkirmishControl
        : null;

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
        if (!board.SkirmishSetupCompleted || Rule(rules.Room, board) is not { } rule)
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
            var score = board.Trackers.FindIndex(t => t.Id == $"vp-{seat}");
            var tracker = board.Trackers[score];
            board.Trackers[score] = ModePreset.WithTrackerValue(tracker, (long)tracker.Value + points);
            rules.Log("skirmish.score", $"{rules.Room.Seats[seat].Label} 控制{token.Label}，获得 {points} 胜利点");
        }
    }
}
