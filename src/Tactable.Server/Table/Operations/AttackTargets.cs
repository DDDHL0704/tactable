using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record AttackWeapon(string CardId, string OwnedCardId, string Label, CardWeaponDef Profile, string? DefId = null)
{
    public bool Matches(string? selector) => selector is null || selector == Profile.Attack.Type
        || selector == DefId || selector == CardId;
}
internal sealed record AttackPosition(AttackTarget Target, Cell? Cell, int Distance, string? TargetInstanceId = null);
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
        CurrentAttack.EffectAttack ?? CurrentAttack.AttackOverride?.Attack
        ?? CurrentAttack.Weapon?.Profile.Attack ?? AttackFace(attacker).Attack;

    internal string AttackLabel(FigureView attacker) => ScenarioAttack(attacker)?.Unarmed == true ? "徒手攻击" : "攻击";

    private IEnumerable<AttackWeapon> CarriedWeapons(FigureView attacker)
    {
        var group = board.Groups.Find(item => item.Id == attacker.GroupId);
        var heroId = group?.HeroId ?? board.Story?.HeroIdsByGroup.GetValueOrDefault(attacker.GroupId);
        if (heroId is null || !FigureDamage.IsHero(room, board, attacker))
            yield break;
        var zone = board.Zones.Find(item => item.Id == $"p2-hero-{heroId}" && !item.Disabled);
        if (zone is null)
            yield break;

        foreach (var card in zone.Cards)
        {
            if (!card.FaceUp || card.Disabled || card.OwnedCardId is not { } ownedId)
                continue;
            var definition = room.Package.Cards.FirstOrDefault(item => item.Id == card.DefId);
            if (definition?.Weapon is { } profile)
                yield return new(card.Id, ownedId, ContentName.Display(definition.Name, definition.NameZh), profile, definition.Id);
        }
    }

    internal (string[] Targets, AttackWeaponOption[]? Weapons) AttackOptions(
        FigureView attacker, AttackTarget? required = null, AttackDef? effectAttack = null, string? weaponSelector = null)
    {
        if (!IsAttackFigure(attacker))
            return ([], null);
        var geometry = TableGeometry.For(board, room.Package, attacker);
        var profile = ScenarioAttack(attacker);
        var weapons = effectAttack is null && profile is null
            ? CarriedWeapons(attacker).ToArray()
            : [];
        if (weapons.Length > 0)
        {
            var options = weapons.Where(weapon => weapon.Matches(weaponSelector))
                .Select(weapon => new AttackWeaponOption(weapon.CardId, weapon.Label,
                    Targets(weapon.Profile.Attack, weapon))).ToArray();
            return (options.SelectMany(weapon => weapon.TargetIds).Distinct().ToArray(), options);
        }
        var attack = effectAttack ?? profile?.Attack ?? AttackFace(attacker).Attack;
        return (weaponSelector is null || weaponSelector == attack.Type ? Targets(attack) : [], null);

        string[] Targets(AttackDef attack, AttackWeapon? weapon = null) =>
            AvailableAttackTargets(geometry, attacker, attack, figuresOnly: profile?.Unarmed == true, weapon: weapon)
                .Where(candidate => candidate.Positions.Length > 0 && (required is null || candidate.Target == required))
                .Select(candidate => candidate.Target.Id).ToArray();
    }

    private AttackCandidate AssessTarget(BoardGeometry geometry, FigureView attacker, AttackDef attack, AttackTarget target,
        bool figuresOnly = false, AttackWeapon? weapon = null)
    {
        if (figuresOnly && target.Kind != "figure")
            return new(target, string.Empty, [], "徒手攻击只能指定敌对棋子");
        var candidate = AssessGeometry(geometry, attacker, attack, target, weapon);
        return candidate.Positions.Length > 0 && EffectRuntime.BlocksAttackTarget(room, board, attacker, attack.Type, candidate, weapon)
            ? candidate with { Positions = [], Reason = "攻击者的效果禁止选择该目标" }
            : candidate;
    }

    private AttackCandidate AssessGeometry(BoardGeometry geometry, FigureView attacker, AttackDef attack,
        AttackTarget target, AttackWeapon? weapon)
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
            if (positions.Length == 0 && ranged && figure.Owner != attacker.Owner
                && EffectRuntime.AllowsAttackTargetAdjacentToVisibleSpace(room, board, attacker, attack.Type,
                    new(target, GroupDisplay.Figure(board, figure), [], null), weapon))
                positions = AttackPositionsAdjacentToVisibleSpace(geometry, attacker, target, cells);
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
        return new(target, label, [new(target, null, distance, state!.InstanceId)], null);
    }

    private IEnumerable<AttackCandidate> AvailableAttackTargets(BoardGeometry geometry, FigureView attacker,
        AttackDef attack, AttackTarget? excluded = null, bool figuresOnly = false, AttackWeapon? weapon = null)
    {
        foreach (var figure in board.Figures)
            if (figure.Owner != attacker.Owner && CanBeAttacked(figure) && figure.Id != excluded?.Id
                && StoryVisibility.CanSeeGroup(board, figure.GroupId, seat))
                yield return AssessTarget(geometry, attacker, attack, new("figure", figure.Id), weapon: weapon);

        if (figuresOnly)
            yield break;

        foreach (var token in board.Tokens)
            if (token.Health.HasValue && (excluded?.Kind != "token" || token.Id != excluded.Id)
                && (board.Story is null || StoryVisibility.CanSeeToken(board.Story, token.Id, seat)))
                yield return AssessTarget(geometry, attacker, attack, new("token", token.Id), weapon: weapon);

        var doors = DoorObjects.Groups(room, board);
        foreach (var (id, state) in board.DoorObjects)
            if (state.Health.HasValue && (excluded?.Kind != "door" || id != excluded.Id)
                && DoorObjects.Find(board, doors, id) is { } door && !DoorObjects.IsOpen(board, door))
                yield return AssessTarget(geometry, attacker, attack, new("door", id), weapon: weapon);
    }

    private IEnumerable<Cell> AttackCells(FigureView figure)
    {
        if (figure.X is not { } left || figure.Y is not { } top)
            yield break;

        for (var y = top; y < Math.Min(top + figure.H, board.Map.Height); y++)
            for (var x = left; x < Math.Min(left + figure.W, board.Map.Width); x++)
                yield return new(x, y);
    }

    private IEnumerable<Cell> VisibleEmptySpaces(BoardGeometry geometry, FigureView attacker)
    {
        var from = MeasureTarget.ForFigure(attacker.Id);
        for (var y = 0; y < board.Map.Height; y++)
            for (var x = 0; x < board.Map.Width; x++)
            {
                var cell = new Cell(x, y);
                if (board.Figures.Any(figure => figure.X is { } left && figure.Y is { } top
                    && cell.X >= left && cell.X < left + figure.W
                    && cell.Y >= top && cell.Y < top + figure.H))
                    continue;
                if (geometry.Measure(from, MeasureTarget.At(cell)).Los)
                    yield return cell;
            }
    }

    private AttackPosition[] AttackPositionsAdjacentToVisibleSpace(BoardGeometry geometry,
        FigureView attacker, AttackTarget target, Cell[] targetCells)
    {
        var from = MeasureTarget.ForFigure(attacker.Id);
        var visibleSpaces = VisibleEmptySpaces(geometry, attacker).ToArray();
        var positions = new List<AttackPosition>();
        foreach (var cell in targetCells)
        {
            int? shortestDistance = null;
            foreach (var space in visibleSpaces)
            {
                if (!geometry.IsAdjacent(MeasureTarget.At(space), MeasureTarget.ForFigureCell(target.Id, cell))
                    || geometry.Distance(from, MeasureTarget.At(space)) is not { } approachDistance)
                    continue;
                var distance = approachDistance + 1;
                if (shortestDistance is null || distance < shortestDistance)
                    shortestDistance = distance;
            }

            if (shortestDistance is { } distanceToTarget)
                positions.Add(new(target, cell, distanceToTarget));
        }

        return positions.ToArray();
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
