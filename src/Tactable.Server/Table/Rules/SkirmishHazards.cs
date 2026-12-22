using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static class SkirmishHazards
{
    internal const string Damage = "skirmish.hazardDamage";
    internal const string Reposition = "skirmish.hazardAction";
    private const string Destination = "skirmish.hazardCell";

    private static SkirmishHazardRule? Rule(RuleBatchContext rules) =>
        rules.Board.SkirmishSetupCompleted
            ? SkirmishControl.Scenario(rules.Room, rules.Board)?.SkirmishHazard : null;

    internal static void Register(RuleHooks hooks)
    {
        hooks.RegisterContinuation(Damage, (rules, _) => ResolveDamage(rules));
        hooks.RegisterContinuation(Reposition, (rules, _) => OfferAction(rules));
        hooks.RegisterChoice(Reposition, (rules, option, _) =>
        {
            if (option == "deploy")
                AskDestination(rules, []);
            else if (option == "move")
                AskDestination(rules, Tokens(rules).Select(t => t.Id).ToArray());
        });
        hooks.RegisterChoice(Destination, ResolveDestination);
    }

    internal static void AwardDefeat(RuleBatchContext rules, TokenView token, string? sourceFigureId)
    {
        if (sourceFigureId is null || Rule(rules) is not { } rule || token.DefId != rule.TokenDefId
            || rules.Board.Figures.Find(f => f.Id == sourceFigureId) is not { Owner: "p1" or "p2" } figure)
            return;
        SkirmishControl.Award(rules, figure.Owner, rule.DefeatPoints, $"摧毁{token.Label}");
    }

    internal static void Queue(RuleBatchContext rules)
    {
        if (Rule(rules) is not null)
            rules.EnqueueContinuation(Damage, JsonSerializer.SerializeToElement(true));
    }

    private static TokenView[] Tokens(RuleBatchContext rules)
    {
        var id = Rule(rules)!.TokenDefId;
        return rules.Board.Tokens.Where(t => t.DefId == id && t.FaceUp && !t.IsIncapacitated
            && !rules.Board.Interaction.Carriers.ContainsKey(t.Id)).ToArray();
    }

    private static void ResolveDamage(RuleBatchContext rules)
    {
        var board = rules.Board;
        var rule = Rule(rules)!;
        var geometry = TableGeometry.For(board, rules.Room.Package);
        var candidates = board.Figures.Where(f => EffectRuntime.InPlay(f) && !f.IsIncapacitated).ToArray();
        // 同一轮先按原站位取并列最近者的并集，击败离场不能让后面的标记改选目标。
        var affected = new HashSet<string>();
        foreach (var token in Tokens(rules))
        {
            var from = TableGeometry.TokenEndpoint(rules.Room, board, token);
            var closest = int.MaxValue;
            var targets = new List<string>();
            foreach (var figure in candidates)
            {
                var to = MeasureTarget.ForFigure(figure.Id);
                if (geometry.Distance(from, to) is not { } distance || distance > closest
                    || distance != 0 && !geometry.HasSight(from, to))
                    continue;
                if (distance < closest)
                    targets.Clear();
                closest = distance;
                targets.Add(figure.Id);
            }
            affected.UnionWith(targets);
        }
        foreach (var figure in candidates.Where(f => affected.Contains(f.Id)))
        {
            var after = FigureDamage.ApplyDamage(rules, figure.Id, rule.Damage);
            if (after.Damage > figure.Damage)
                rules.Log(Damage, $"{GroupDisplay.Figure(board, figure)} 受到 {after.Damage - figure.Damage} 点轮末伤害");
        }
        rules.EnqueueContinuation(Reposition, JsonSerializer.SerializeToElement(true));
    }

    private static void OfferAction(RuleBatchContext rules)
    {
        var rule = Rule(rules)!;
        var definition = rules.Room.Package.Tokens.Single(t => t.Id == rule.TokenDefId);
        var label = ContentName.Display(definition.Name, definition.NameZh);
        var canDeploy = Destinations(rules, []).Any();
        var canMove = Tokens(rules).Length > 0;
        if (!canDeploy && !canMove)
            return;
        ChoiceOptionView move = canMove
            ? new("move", $"每枚{label}移动至多 {rule.Movement} 格") : new("skip", "不增援");
        rules.Ask(rules.Board.Initiative, Reposition, $"选择轮末如何处理{label}",
            canDeploy ? [move, new("deploy", $"按场景指定增援格，放置一枚{label}")] : [move, new("skip", "不移动")],
            Reposition);
    }

    private static IEnumerable<Cell> Destinations(RuleBatchContext rules, string[] remaining)
    {
        var board = rules.Board;
        if (remaining.Length == 0)
        {
            // 场景没标增援区时，由先手按场景说明指定落点。
            var region = Rule(rules)!.DeployRegionId is { } id
                ? SkirmishControl.Scenario(rules.Room, board)!.Regions!.Single(r => r.Id == id) : null;
            for (var y = 0; y < board.Map.Height; y++)
                for (var x = 0; x < board.Map.Width; x++)
                    if (board.Map.Terrain[y][x] is '.' or '~'
                        && (region is null || region.Cells.Any(c => c[0] == x && c[1] == y)))
                        yield return new(x, y);
            yield break;
        }

        var token = board.Tokens.Single(t => t.Id == remaining[0]);
        var geometry = TableGeometry.For(board, rules.Room.Package);
        var start = new Cell(token.X, token.Y);
        var seen = new HashSet<Cell> { start };
        var queue = new Queue<(Cell Cell, int Steps)>();
        queue.Enqueue((start, 0));
        var limit = Rule(rules)!.Movement;
        while (queue.TryDequeue(out var item))
        {
            yield return item.Cell;
            if (item.Steps < limit)
                foreach (var next in geometry.StepNeighbors(item.Cell))
                    if (seen.Add(next))
                        queue.Enqueue((next, item.Steps + 1));
        }
    }

    private static string CellId(Cell cell) => $"cell:{cell.X}:{cell.Y}";

    private static void AskDestination(RuleBatchContext rules, string[] remaining)
    {
        var board = rules.Board;
        var token = remaining.Length == 0 ? null : board.Tokens.Single(t => t.Id == remaining[0]);
        var prompt = token is null
            ? Rule(rules)!.DeployRegionId is null ? "请按场景说明手动指定增援格" : "选择增援格"
            : $"移动{token.Label}（{CellLabel.For(token.X, token.Y)}），可留在原格";
        var options = Destinations(rules, remaining).Select(c => new ChoiceOptionView(CellId(c), CellLabel.For(c.X, c.Y))
            { Cell = c }).ToArray();
        rules.Ask(board.Initiative, Destination, prompt, options, Destination, JsonSerializer.SerializeToElement(remaining),
            movingTokenId: token?.Id);
    }

    private static void ResolveDestination(RuleBatchContext rules, string option, JsonElement? data)
    {
        var remaining = data!.Value.Deserialize<string[]>()!;
        var cell = Destinations(rules, remaining).Single(c => CellId(c) == option);
        var board = rules.Board;
        var label = CellLabel.For(cell.X, cell.Y);
        if (remaining.Length == 0)
        {
            var definition = rules.Room.Package.Tokens.Single(t => t.Id == Rule(rules)!.TokenDefId);
            var token = new TokenView(RoomState.NewId(), definition.Id, ContentName.Display(definition.Name, definition.NameZh),
                definition.Color, cell.X, cell.Y, true, null);
            board.Tokens.Add(AttackableOptions.Initialize(token, definition.Attackable));
            rules.Log(Destination, $"增援{token.Label}到{label}");
            return;
        }

        var index = board.Tokens.FindIndex(t => t.Id == remaining[0]);
        var current = board.Tokens[index];
        if (current.X != cell.X || current.Y != cell.Y)
        {
            board.Tokens[index] = current with { X = cell.X, Y = cell.Y };
            rules.Log(Destination, $"移动{current.Label}从{CellLabel.For(current.X, current.Y)}到{label}");
        }
        if (remaining.Length > 1)
            AskDestination(rules, remaining[1..]);
    }
}
