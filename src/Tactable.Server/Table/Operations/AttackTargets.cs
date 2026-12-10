using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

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
        if (FigureConditionHooks.AttackBlocked(room.Package, attacker) is { } blocked)
            throw new OperationError(blocked);
        return attacker;
    }

    private UnitDef AttackFace(FigureView figure) =>
        FigureRules.CurrentFace(Find(room.Package.Units, figure.UnitDefId, unit => unit.Id, "单位"), figure.IsWounded);

    private ScenarioDef? AttackScenario =>
        room.Package.Scenarios.FirstOrDefault(scenario => scenario.Id == room.ScenarioId);

    private ScenarioAttackOverride? ScenarioAttack(FigureView attacker) =>
        AttackScenario?.AttackOverrides?
            .LastOrDefault(rule => rule.UnitDefId == attacker.UnitDefId
                && (!rule.Unarmed || FigureDamage.IsHero(room, board, attacker))
                && (rule.Seat is null || rule.Seat == attacker.Owner)
                && (rule.Tracker is null || board.Trackers.Any(tracker => tracker.Id == rule.Tracker.Id
                    && tracker.Owner is null && tracker.Value == rule.Tracker.Value)));

    private AttackDef CurrentAttackDefinition(FigureView attacker) =>
        CurrentAttack.EffectAttack ?? CurrentAttack.AttackOverride?.Attack ?? AttackFace(attacker).Attack;

    internal string AttackLabel(FigureView attacker) => ScenarioAttack(attacker)?.Unarmed == true ? "徒手攻击" : "攻击";

    internal string[] AttackTargetIds(FigureView attacker, AttackTarget? required = null, AttackDef? effectAttack = null)
    {
        if (!IsAttackFigure(attacker))
            return [];
        var geometry = TableGeometry.For(board, room.Package, attacker);
        var profile = ScenarioAttack(attacker);
        var attack = effectAttack ?? profile?.Attack ?? AttackFace(attacker).Attack;
        return AvailableAttackTargets(geometry, attacker, attack, figuresOnly: profile?.Unarmed == true)
            .Where(candidate => candidate.Positions.Length > 0 && (required is null || candidate.Target == required))
            .Select(candidate => candidate.Target.Id).ToArray();
    }

    private AttackCandidate AssessTarget(BoardGeometry geometry, FigureView attacker, AttackDef attack, AttackTarget target,
        bool figuresOnly = false)
    {
        if (figuresOnly && target.Kind != "figure")
            return new(target, string.Empty, [], "徒手攻击只能指定敌对棋子");
        var candidate = AssessGeometry(geometry, attacker, attack, target);
        return candidate.Positions.Length > 0 && EffectRuntime.BlocksAttackTarget(room, board, geometry, attacker, attack.Type, candidate)
            ? candidate with { Positions = [], Reason = "攻击者的效果禁止选择该目标" }
            : candidate;
    }

    private AttackCandidate AssessGeometry(BoardGeometry geometry, FigureView attacker, AttackDef attack, AttackTarget target)
    {
        var from = new Figure(attacker.Id, attacker.Owner, []);
        var ranged = attack.Type == "ranged";
        var reach = attack.Reach ?? 1;
        if (target.Kind == "figure")
        {
            var figure = Find(board.Figures.Where(figure => StoryVisibility.CanSeeGroup(board, figure.GroupId, seat)),
                target.Id, figure => figure.Id, "目标棋子");
            if (!IsAttackFigure(figure))
                return new(target, GroupDisplay.Figure(board, figure), [], "目标棋子不在场");
            if (figure.IsIncapacitated)
                return new(target, GroupDisplay.Figure(board, figure), [], "不能攻击失去行动能力的棋子");

            var cells = AttackCells(figure).ToArray();
            var candidates = cells.Select((cell, index) => new TargetCandidate(index.ToString(),
                MeasureTarget.ForFigureCell(figure.Id, cell), figure.Owner));
            var assessments = Targeting.Evaluate(geometry, from, candidates, ranged, reach);
            var positions = assessments.Select((assessment, index) => (assessment, cell: cells[index]))
                .Where(item => item.assessment.IsLegal)
                .Select(item => new AttackPosition(target, item.cell, item.assessment.Distance!.Value)).ToArray();
            return new(target, GroupDisplay.Figure(board, figure), positions, assessments.FirstOrDefault()?.Reason ?? "目标棋子不在场");
        }

        var (token, door, state) = RequireObject(target, closedDoor: true);
        var label = token is not null ? TokenLabel(token) : DoorLabel.For(board.Map, door!);
        if (!CanAttackObject(token?.AttackRules ?? state?.AttackRules, attacker.Owner))
            return new(target, label, [], ObjectAttackerBlocked);

        if (token is not null)
        {
            var cell = new Cell(token.X, token.Y);
            if (TableGeometry.TokenTerrain(board, room.Package, token) is "#")
                geometry = TableGeometry.For(board, room.Package, attacker, ignoredTokenId: token.Id);
            var assessment = Targeting.Evaluate(geometry, from,
                [new(target.Id, MeasureTarget.At(cell))], ranged, reach).Single();
            var positions = assessment.IsLegal ? new[] { new AttackPosition(target, cell, assessment.Distance!.Value) } : [];
            return new(target, label, positions, assessment.Reason);
        }

        // 门在边上，沿用手动攻击的边测量，不能用门另一侧的格代替。
        var measure = MeasureDoor(geometry, attacker, door!, ranged);
        if (!measure.Los || measure.Distance is not { } distance)
            return new(target, label, [], "对门没有视线");
        if (!ranged && distance > reach)
            return new(target, label, [], reach == 1 ? "目标不相邻" : "目标超出近战范围");
        return new(target, label, [new(target, null, distance)], null);
    }

    private IEnumerable<AttackCandidate> AvailableAttackTargets(BoardGeometry geometry, FigureView attacker,
        AttackDef attack, AttackTarget? excluded = null, bool figuresOnly = false)
    {
        foreach (var figure in board.Figures)
            if (figure.Owner != attacker.Owner && CanBeAttacked(figure) && figure.Id != excluded?.Id
                && StoryVisibility.CanSeeGroup(board, figure.GroupId, seat))
                yield return AssessTarget(geometry, attacker, attack, new("figure", figure.Id));

        if (figuresOnly)
            yield break;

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

    private static bool CanBeAttacked(FigureView figure) =>
        IsAttackFigure(figure) && !figure.IsIncapacitated;

    private static string TargetChoiceLabel(AttackCandidate candidate) =>
        candidate.Positions[0].Cell is { } cell ? $"{candidate.Label}（{cell.X}，{cell.Y}）" : candidate.Label;

    private string? AttackAudience(string attackerId, AttackTarget target) =>
        !StoryVisibility.CanSeeFigure(board, attackerId, null)
        || target.Kind == "figure" && !StoryVisibility.CanSeeFigure(board, target.Id, null)
            ? "p1" : ObjectAudience(board, target);
}
