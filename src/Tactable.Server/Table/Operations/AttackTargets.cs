using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed record AttackPosition(AttackTarget Target, Cell? Cell, int Distance);
internal sealed record AttackCandidate(AttackTarget Target, string Label, AttackPosition[] Positions, string? Reason);

internal sealed partial class BoardActions
{
    private FigureView RequireAttacker(string id)
    {
        var attacker = Find(board.Figures.Where(figure => StoryVisibility.CanSeeGroup(board, figure.GroupId, seat)),
            id, figure => figure.Id, "攻击棋子");
        if (attacker.Owner != seat)
            throw new OperationError("只能用自己的棋子攻击");
        if (!IsAttackFigure(attacker))
            throw new OperationError("攻击棋子不在场");
        if (AttackStunned(attacker))
            throw new OperationError("眩晕不能攻击");
        return attacker;
    }

    private UnitDef AttackFace(FigureView figure) =>
        FigureRules.CurrentFace(Find(room.Package.Units, figure.UnitDefId, unit => unit.Id, "单位"), figure.IsWounded);

    internal bool AttackStunned(FigureView figure) =>
        AttackConditions(figure).Any(condition => condition.Kind == "stunned");

    internal string[] AttackTargetIds(FigureView attacker)
    {
        if (!IsAttackFigure(attacker))
            return [];
        var geometry = TableGeometry.For(board, room.Package.Settings?.Geometry);
        return AvailableAttackTargets(geometry, attacker, AttackFace(attacker).Attack)
            .Where(candidate => candidate.Positions.Length > 0)
            .Select(candidate => candidate.Target.Id).ToArray();
    }

    private AttackCandidate AssessTarget(BoardGeometry geometry, FigureView attacker, AttackDef attack, AttackTarget target)
    {
        var from = new Figure(attacker.Id, attacker.Owner, []);
        var ranged = attack.Type == "ranged";
        var reach = attack.Reach ?? 1;
        if (target.Kind == "figure")
        {
            var figure = Find(board.Figures.Where(figure => StoryVisibility.CanSeeGroup(board, figure.GroupId, seat)),
                target.Id, figure => figure.Id, "目标棋子");
            if (!IsAttackFigure(figure))
                return new(target, figure.Label, [], "目标棋子不在场");

            var cells = AttackCells(figure).ToArray();
            var candidates = cells.Select((cell, index) => new TargetCandidate(index.ToString(),
                MeasureTarget.ForFigureCell(figure.Id, cell), figure.Owner));
            var assessments = Targeting.Evaluate(geometry, from, candidates, ranged, reach);
            var positions = assessments.Select((assessment, index) => (assessment, cell: cells[index]))
                .Where(item => item.assessment.IsLegal)
                .Select(item => new AttackPosition(target, item.cell, item.assessment.Distance!.Value)).ToArray();
            return new(target, figure.Label, positions, assessments.FirstOrDefault()?.Reason ?? "目标棋子不在场");
        }

        var (token, door, _) = RequireObject(target, closedDoor: true);
        if (token is not null)
        {
            var cell = new Cell(token.X, token.Y);
            var assessment = Targeting.Evaluate(geometry, from,
                [new(target.Id, MeasureTarget.At(cell))], ranged, reach).Single();
            var positions = assessment.IsLegal ? new[] { new AttackPosition(target, cell, assessment.Distance!.Value) } : [];
            return new(target, TokenLabel(token), positions, assessment.Reason);
        }

        // 门在边上，沿用手动攻击的边测量，不能用门另一侧的格代替。
        var measure = MeasureDoor(geometry, attacker, door!, ranged);
        var label = DoorLabel.For(board.Map, door!);
        if (!measure.Los || measure.Distance is not { } distance)
            return new(target, label, [], "对门没有视线");
        if (!ranged && distance > reach)
            return new(target, label, [], reach == 1 ? "目标不相邻" : "目标超出近战范围");
        return new(target, label, [new(target, null, distance)], null);
    }

    private IEnumerable<AttackCandidate> AvailableAttackTargets(BoardGeometry geometry, FigureView attacker,
        AttackDef attack, AttackTarget? excluded = null)
    {
        foreach (var figure in board.Figures)
            if (figure.Owner != attacker.Owner && IsAttackFigure(figure) && figure.Id != excluded?.Id
                && StoryVisibility.CanSeeGroup(board, figure.GroupId, seat))
                yield return AssessTarget(geometry, attacker, attack, new("figure", figure.Id));

        foreach (var token in board.Tokens)
            if (token.Health.HasValue && (excluded?.Kind != "token" || token.Id != excluded.Id)
                && (board.Story is null || StoryVisibility.CanSeeToken(board.Story, token.Id, seat)))
                yield return AssessTarget(geometry, attacker, attack, new("token", token.Id));

        var doors = DoorObjects.Groups(room, board);
        foreach (var (id, state) in board.DoorObjects)
            if (state.Health.HasValue && (excluded?.Kind != "door" || id != excluded.Id)
                && DoorObjects.Find(board, doors, id) is { } door && !DoorObjects.IsOpen(board, door))
                yield return AssessTarget(geometry, attacker, attack, new("door", id));
    }

    private IEnumerable<Cell> AttackCells(FigureView figure)
    {
        if (figure.X is not { } left || figure.Y is not { } top)
            yield break;

        for (var y = top; y < Math.Min(top + figure.H, board.Map.Height); y++)
            for (var x = left; x < Math.Min(left + figure.W, board.Map.Width); x++)
                yield return new(x, y);
    }

    private static bool IsAttackFigure(FigureView figure) =>
        StatusDeployment.IsOnMap(figure) && !figure.IsWithdrawn;

    private static string TargetChoiceLabel(AttackCandidate candidate) =>
        candidate.Positions[0].Cell is { } cell ? $"{candidate.Label}（{cell.X}，{cell.Y}）" : candidate.Label;

    private string? AttackAudience(string attackerId, AttackTarget target) =>
        !StoryVisibility.CanSeeFigure(board, attackerId, null)
        || target.Kind == "figure" && !StoryVisibility.CanSeeFigure(board, target.Id, null)
            ? "p1" : ObjectAudience(board, target);

    private IEnumerable<(string Id, string Kind)> AttackConditions(FigureView figure)
    {
        foreach (var id in figure.Conditions)
        {
            var definition = room.Package.Conditions.FirstOrDefault(condition => condition.Id == id);
            var kind = id switch
            {
                "stun" or "stunned" => "stunned",
                "focus" or "focused" => "focused",
                "weaken" or "weakened" => "weakened",
                "hidden" => "hidden",
                _ => (definition?.NameZh ?? definition?.Name) switch
                {
                    "眩晕" => "stunned",
                    "专注" => "focused",
                    "虚弱" => "weakened",
                    "隐匿" => "hidden",
                    _ => null
                }
            };
            if (kind is not null)
                yield return (id, kind);
        }
    }
}
