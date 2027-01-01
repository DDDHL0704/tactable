using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record AttackWeapon(string CardId, string OwnedCardId, string Label, CardWeaponDef Profile, string? DefId = null)
{
    private const string TraitPrefix = "trait:";

    internal int? BaseMeleeReach => Profile.Attack.Type == "melee" ? Profile.Attack.Reach ?? 1 : null;

    public static bool IsTraitSelector(string? selector) => selector?.StartsWith(TraitPrefix, StringComparison.Ordinal) == true;

    public bool Matches(string? selector) => selector is not null && IsTraitSelector(selector)
        ? Profile.Traits?.Contains(selector[TraitPrefix.Length..], StringComparer.Ordinal) == true
        : selector is null || selector == Profile.Attack.Type || selector == DefId || selector == CardId;
}
internal sealed record RangedPosition(Cell? Attacker, Cell? Defender, int Accuracy)
{
    internal string Label =>
        (Attacker is { } from ? $"攻击方借位 {CellLabel.For(from.X, from.Y)}，" : "")
        + (Defender is { } to ? $"目标借位 {CellLabel.For(to.X, to.Y)}，" : "")
        + $"距离 {Accuracy:+0;-0;0}";
}

internal sealed record AttackPosition(AttackTarget Target, Cell? Cell, int Distance, string? TargetInstanceId = null)
{
    public Cell? TargetOrigin { get; init; }
    public int? TargetWidth { get; init; }
    public bool SightWaived { get; init; }
    public RangedPosition? Borrowed { get; init; }
    internal string PositionLabel => Borrowed is null ? "" : $"（{Borrowed.Label}）";
}
internal sealed record AttackCandidate(AttackTarget Target, string Label, AttackPosition[] Positions, string? Reason);

internal sealed partial class BoardActions
{
    private bool MatchesWeapon(AttackWeapon weapon, string? selector) => selector == "attack.weapon"
        ? board.Attack?.Weapon?.CardId == weapon.CardId
        : weapon.Matches(selector);

    // 效果指定的攻击控制方保存在 AttackState.Seat。棋子仍属于原阵营。
    private bool ControlsHostileAttacker(FigureView attacker) =>
        attacker.Owner is "p1" or "p2" && seat != attacker.Owner;

    private bool IsHostileAttackTarget(FigureView attacker, FigureView target) => target.Id != attacker.Id
        && FigureRules.CanBeAttackTarget(board, target, attacker.Owner)
        && (target.Owner == "neutral" || (ControlsHostileAttacker(attacker)
            ? target.Owner is "p1" or "p2" : target.Owner != attacker.Owner));

    private FigureView RequireAttacker(string id, bool continuingAttack = false)
    {
        var attacker = Find(board.Figures.Where(figure => StoryVisibility.CanSeeGroup(board, figure.GroupId, seat)),
            id, figure => figure.Id, "攻击棋子");
        if (attacker.Owner != seat && !(continuingAttack
            && board.Attack is { } attack && attack.AttackerId == id && attack.Seat == seat))
            throw new OperationError("只能用自己的棋子攻击");
        if (!IsAttackFigure(attacker))
            throw new OperationError("攻击棋子不在场");
        if (FigureConditionHooks.AttackBlocked(room.Package, board, attacker) is { } blocked)
            throw new OperationError(blocked);
        return attacker;
    }

    private UnitDef AttackFace(FigureView figure) =>
        FigureRules.CurrentFace(Find(room.Package.Units, figure.UnitDefId, unit => unit.Id, "单位"), figure.IsWounded);

    internal string? UnitAttackType(FigureView figure)
    {
        // 无攻击的单位仍须填类型占位，只有实际骰池才代表单位有这种攻击。
        var attack = AttackFace(figure).Attack;
        return attack.Dice.Length > 0 || attack.DiceChoice is not null ? attack.Type : null;
    }

    internal bool HasAttackType(FigureView figure, string type) =>
        UnitAttackType(figure) == type
        || CarriedWeapons(figure).Any(weapon => weapon.Profile.Attack.Type == type);

    private ScenarioDef? AttackScenario =>
        room.Package.Scenarios.FirstOrDefault(scenario => scenario.Id == room.ScenarioId);

    private ScenarioAttackOverride? ScenarioAttack(FigureView attacker) =>
        AttackScenario?.AttackOverrides?
            .LastOrDefault(rule => rule.UnitDefId == attacker.UnitDefId
                // 徒手只在手上没有可用武器时生效。装备被收走时用它，拿回来后自动换回武器。
                && (!rule.Unarmed || FigureDamage.IsHero(room, board, attacker) && !CarriedWeapons(attacker).Any())
                && (rule.Seat is null || rule.Seat == attacker.Owner)
                && (rule.Tracker is null || board.Trackers.Any(tracker => tracker.Id == rule.Tracker.Id
                    && tracker.Owner is null && tracker.Value == rule.Tracker.Value)));

    internal AttackDef CurrentAttackDefinition(FigureView attacker)
    {
        var attack = CurrentAttack.EffectAttack ?? CurrentAttack.AttackOverride?.Attack
            ?? (CurrentAttack.Weapon is { } weapon
                ? weapon.Profile.Attack with { Type = CurrentAttack.WeaponAttackType ?? weapon.Profile.Attack.Type }
                : AttackFace(attacker).Attack);
        if (CurrentAttack.BaseAttackDice is { } baseDice)
            attack = attack with { Dice = baseDice, DiceChoice = CurrentAttack.DiceChoice };
        else if (CurrentAttack.DiceChoice is { } diceChoice)
            attack = attack with { DiceChoice = diceChoice };
        return CurrentAttack.ModifiedReach is { } reach ? attack with { Reach = reach } : attack;
    }

    internal string AttackLabel(FigureView attacker) => ScenarioAttack(attacker)?.Unarmed == true ? "徒手攻击" : "攻击";

    private static AttackWeapon RequireWeapon(AttackWeapon[] weapons, string cardId) =>
        weapons.SingleOrDefault(weapon => weapon.CardId == cardId)
            ?? throw new OperationError("这件武器不可用于本次攻击");

    internal IEnumerable<AttackWeapon> CarriedWeapons(FigureView attacker)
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
        FigureView attacker, AttackTarget? required = null, AttackDef? effectAttack = null,
        string? weaponSelector = null, string? weaponAttackType = null, IReadOnlySet<string>? excludedTargetIds = null,
        string? excludedWeaponCardId = null, InsertedAttackModifiers? modifiers = null,
        AttackWeapon[]? borrowedWeapons = null)
    {
        if (!IsAttackFigure(attacker))
            return ([], null);
        BoardGeometry? shared = null;
        // 费用预检还没有创建攻击。用独立投影让被动射程、视线和选目标规则沿用实际攻击的来源限制。
        var targetActions = modifiers?.SuppressAttackerAbilities == true
            ? new BoardActions(room, board with
            {
                Attack = new("preview", 0, seat, attacker.Id) { SuppressAttackerAbilities = true }
            }, seat, input, rules, attackSourceEffectId)
            : this;
        var profile = borrowedWeapons is null ? ScenarioAttack(attacker) : null;
        var weapons = borrowedWeapons ?? (effectAttack is null && profile is null ? CarriedWeapons(attacker).ToArray() : []);
        if ((borrowedWeapons is not null || weaponAttackType is not null) && weapons.Length == 0)
            return ([], null);
        if (weapons.Length > 0)
        {
            var options = weapons.Where(weapon => MatchesWeapon(weapon, weaponSelector)
                    && weapon.CardId != excludedWeaponCardId)
                .Select(weapon => new AttackWeaponOption(weapon.CardId, weapon.Label,
                    Targets(WeaponAttack(weapon), weapon))).ToArray();
            return (options.SelectMany(weapon => weapon.TargetIds).Distinct().ToArray(), options);
        }
        if (weaponAttackType is not null)
            return ([], null);
        var attack = effectAttack ?? profile?.Attack ?? AttackFace(attacker).Attack;
        return (weaponSelector is null || weaponSelector == attack.Type ? Targets(attack) : [], null);

        string[] Targets(AttackDef attack, AttackWeapon? weapon = null)
        {
            // 普通近战若连底座间距都不够，不必为这个落点重建全图。能延伸、要解释原因
            // 或有可破坏的门和物件时，仍交给完整判定。
            if (!ExplainActions && attack.Type == "melee"
                && !board.Tokens.Any(t => t.Health.HasValue) && !board.DoorObjects.Values.Any(d => d.Health.HasValue)
                && !board.Figures.Any(f => CanBeAttacked(f) && !BeyondReach(attacker, f, attack.Reach ?? 1)
                    && IsHostileAttackTarget(attacker, f) && excludedTargetIds?.Contains(f.Id) != true)
                && !EffectRuntime.HasTargetPreview(room, board, RuleTiming.AttackTargeting)
                && !EffectRuntime.HasTargetPreview(room, board, RuleTiming.AttackTargetCheck, "extendAttackReach"))
                return [];

            var geometry = shared ??= TableGeometry.For(board, room.Package, attacker);
            return targetActions.AvailableAttackTargets(geometry, attacker, attack, figuresOnly: profile?.Unarmed == true, weapon: weapon,
                previewSight: true, sight: new(IgnoreFigures: modifiers?.IgnoreFigureBlockers == true,
                    FigureSightRegionId: modifiers?.FigureSightRegionId),
                suppressAbilities: modifiers?.SuppressAbilities == true, required: required)
                .Where(candidate =>
                {
                    if (candidate.Positions.Length == 0)
                    {
                        if (ExplainActions)
                            ExplainAttack(geometry, attacker, candidate);
                        return false;
                    }
                    if (excludedTargetIds?.Contains(candidate.Target.Id) == true)
                        return false;
                    if (HasAttackDice(geometry, attacker, attack, weapon, candidate, modifiers))
                        return true;
                    if (ExplainActions)
                        attackBlock = "当前没有可用的攻击骰";
                    return false;
                })
                .Select(candidate => candidate.Target.Id).ToArray();
        }

        AttackDef WeaponAttack(AttackWeapon weapon) => weaponAttackType is null ? weapon.Profile.Attack
            : weapon.Profile.Attack with { Type = weaponAttackType };
    }

    private static bool HasBaseAttackDice(AttackDef attack, InsertedAttackModifiers? modifiers) =>
        attack.Dice.Length > 0 || attack.DiceChoice is not null || modifiers?.AttackDice is { Length: > 0 };

    // 单位面板的空骰池只是占位。先看这次攻击实际使用的武器、剧本或效果，再检查能否获得骰子。
    private bool HasAttackDice(BoardGeometry geometry, FigureView attacker, AttackDef attack, AttackWeapon? weapon,
        AttackCandidate candidate, InsertedAttackModifiers? modifiers) =>
        HasBaseAttackDice(attack, modifiers)
        || modifiers?.SuppressAbilities != true && EffectRuntime.CanSupplyAttackDice(room, board, geometry,
            attacker, seat, attack.Type, candidate, weapon, attackSourceEffectId, modifiers?.SuppressAttackerAbilities == true);

    private StoryRangedAttackLink? RangedLink(FigureView attacker, AttackTarget target, StoryRangedAttackLink[] links)
    {
        Cell[] destination = target.Kind switch
        {
            "figure" when board.Figures.Find(item => item.Id == target.Id) is { } figure && CanBeAttacked(figure)
                => AttackCells(figure).ToArray(),
            "token" when board.Tokens.Find(item => item.Id == target.Id) is { } token => AttackParts(token).Select(t => new Cell(t.X, t.Y)).ToArray(),
            "door" when DoorObjects.Find(board, DoorObjects.Groups(room, board), target.Id) is { } door
                => DoorObjects.Cells(board, door),
            _ => []
        };
        var source = AttackCells(attacker).ToArray();
        var regions = StoryDeploymentCells.ResolveRegions(StoryDeploymentCells.CurrentStage(room, board), board);
        return links.FirstOrDefault(link => (link.DefenderRef is null || target.Kind == "figure")
            && Touches(link.FromRegionId, source) && Touches(link.ToRegionId, destination));

        bool Touches(string id, Cell[] cells) => regions.FirstOrDefault(region => region.Id == id)
            ?.Cells.Any(pair => cells.Contains(new Cell(pair[0], pair[1]))) == true;
    }

    private string? DeclarationBlock(FigureView attacker, string target, bool visibleOnly = false) =>
        GuardedRole(attacker, target, visibleOnly) ? "目标有相邻的健康友军保护，换个目标"
        : board.Effects.AttackProhibitions.Any(pair => pair.Matches(attacker.Id, target))
            ? "本轮不能对该棋子宣告攻击" : null;

    // 只限制宣告。顺劈、范围伤害和攻击中途换目标不重新宣告。
    private bool GuardedRole(FigureView attacker, string target, bool visibleOnly) =>
        Protector(attacker, target, visibleOnly) is not null;

    private FigureView? Protector(FigureView attacker, string target, bool visibleOnly)
    {
        if (board.Story is not { } story
            || !story.HeroRoles.Values.Any(role => role.BlockDeclarationWhenGuarded && role.FigureId == target)
            || board.Figures.Find(f => f.Id == target) is not { X: not null, Y: not null } hero
            || MissionAffiliation.Seat(room.Package, attacker) is not "p1"
            || MissionAffiliation.Seat(room.Package, hero) is not "p2")
            return null;
        var geometry = TableGeometry.For(board, room.Package, hero);
        return board.Figures.Find(other => other.Id != target && CanBeAttacked(other) && !other.IsWounded
            && (!visibleOnly || StoryVisibility.CanSeeFigure(board, other.Id, seat))
            && MissionAffiliation.Seat(room.Package, other) == "p2"
            && geometry.IsAdjacent(MeasureTarget.ForFigure(target), MeasureTarget.ForFigure(other.Id)));
    }

    private void CheckDeclaration(FigureView attacker, AttackTarget? target)
    {
        if (target is not { Kind: "figure" })
            return;
        if (DeclarationBlock(attacker, target.Id) is { } reason)
            throw new OperationError(reason);
    }

    private string? DeploymentAttackBlock(FigureView attacker, AttackTarget target)
    {
        var deployment = board.Story?.TemporaryDeployments.GetValueOrDefault(attacker.Id);
        return deployment?.AttackRestriction switch
        {
            "noneAllowed" => "该棋子本任务不能宣告攻击",
            "linkedFigureOnly" when target.Kind == "figure" && target.Id != deployment.LinkedFigureId
                => "该棋子只能攻击关联的棋子",
            _ => SkirmishCarry.AttackBlocked(room, board, attacker)
        };
    }

    private AttackCandidate AssessTarget(BoardGeometry geometry, FigureView attacker, AttackDef attack, AttackTarget target,
        bool figuresOnly = false, AttackWeapon? weapon = null, bool previewSight = false, AttackSight sight = default,
        bool ignoreRange = false, bool suppressAbilities = false)
    {
        if (DeploymentAttackBlock(attacker, target) is { } blocked)
            return new(target, "", [], blocked);

        AttackCandidate Assess(BoardActions actions, BoardGeometry map, FigureView actor) =>
            actions.AssessOnBoard(map, actor, attack, target, figuresOnly, weapon, previewSight, sight, ignoreRange, suppressAbilities);

        if (attack.Type != "ranged" || board.Story is not { } story
            || AttackScenario?.Script?.RangedAttackLinks is not { Length: > 0 } links
            || RangedLink(attacker, target, links) is not { } link)
            return Assess(this, geometry, attacker);

        var direct = link.Optional ? Assess(this, geometry, attacker) : null;
        var points = StoryMovementLinks.PublicPoints(story, board);
        if (link.AttackerRef is { } source && !points.ContainsKey(source)
            || link.DefenderRef is { } destination && !points.ContainsKey(destination))
            return direct ?? new(target, "", [], "跨区远程攻击所需的标记不在场");

        var position = new RangedPosition(link.AttackerRef is null ? null : points[link.AttackerRef],
            link.DefenderRef is null ? null : points[link.DefenderRef], link.Accuracy!.Value);
        // 只在测距和视线检查期间替换占格。伤害、费用和待选仍引用原棋子。
        var projected = board with { Figures = [.. board.Figures] };
        var actor = Project(attacker, position.Attacker);
        if (position.Defender is { } cell)
            Project(projected.Figures.Single(item => item.Id == target.Id), cell);
        var check = new BoardActions(room, projected, seat, input, rules, attackSourceEffectId);
        var alternate = Assess(check, TableGeometry.For(projected, room.Package, actor), actor);
        var choices = alternate.Positions.Select(option => option with { Borrowed = position });
        return alternate with { Positions = [.. direct?.Positions ?? [], .. choices] };

        FigureView Project(FigureView figure, Cell? point)
        {
            if (point is not { } at)
                return figure;
            var placed = figure with { X = at.X, Y = at.Y, W = 1, H = 1 };
            projected.Figures[projected.Figures.IndexOf(figure)] = placed;
            return placed;
        }
    }

    private AttackCandidate AssessOnBoard(BoardGeometry geometry, FigureView attacker, AttackDef attack, AttackTarget target,
        bool figuresOnly, AttackWeapon? weapon, bool previewSight, AttackSight sight, bool ignoreRange, bool suppressAbilities)
    {
        if (figuresOnly && target.Kind != "figure")
            return new(target, string.Empty, [], "徒手攻击只能指定敌对棋子");
        sight = CurrentAttackSight(geometry, attacker, attack, target, weapon, sight, suppressAbilities);
        var candidate = AssessGeometry(geometry, attacker, attack, target, weapon, sight, ignoreRange, suppressAbilities);
        if (!suppressAbilities && previewSight && EffectRuntime.HasTargetPreview(room, board, RuleTiming.AttackTargeting))
        {
            candidate = PreviewAttackReach(geometry, attacker, attack, candidate, weapon, sight);
            candidate = PreviewAttackSight(geometry, attacker, attack, candidate, weapon, sight);
        }
        return !suppressAbilities && candidate.Positions.Length > 0 && EffectRuntime.HasTargetPreview(room, board, RuleTiming.AttackTargetCheck)
            && EffectRuntime.HasPassiveAttackTargetRule(room, board, geometry, attacker, seat, attack.Type,
                candidate, weapon, "blockAttackTarget", attackSourceEffectId)
            ? candidate with { Positions = [], Reason = "攻击者的效果禁止选择该目标" }
            : candidate;
    }

    // 本次攻击的视线经过给定格里的哪几格。只认攻击棋子的情况，隔空投影的攻击位置没有实际路线。
    internal static IReadOnlySet<Cell> AttackSightCells(RuleBatchContext rules, string? attackId, IReadOnlyCollection<Cell> cells)
    {
        var board = rules.Board;
        if (cells.Count == 0
            || board.Attack is not { Position: { Target.Kind: "figure", Cell: { } targetCell, Borrowed: null } position, Completion: null } state
            || state.Id != attackId || board.Figures.Find(figure => figure.Id == state.AttackerId) is not { } attacker)
            return new HashSet<Cell>();

        var actions = ResumeAttack(rules);
        var geometry = TableGeometry.For(board, rules.Room.Package, attacker);
        return actions.CurrentAttackSight(geometry, attacker, actions.CurrentAttackDefinition(attacker), position.Target,
                state.Weapon, state.Sight, state.SuppressAbilities)
            .CellsUnder(geometry, MeasureTarget.ForFigure(attacker.Id), MeasureTarget.ForFigureCell(position.Target.Id, targetCell), cells);
    }

    private AttackSight CurrentAttackSight(BoardGeometry geometry, FigureView attacker, AttackDef attack,
        AttackTarget target, AttackWeapon? weapon, AttackSight sight, bool suppressAbilities = false)
    {
        if (!suppressAbilities)
            sight = EffectRuntime.ObserverSight(room, board, geometry, attacker, sight,
                target.Kind == "figure" ? board.Figures.Find(f => f.Id == target.Id) : null);
        return !suppressAbilities && EffectRuntime.HasTargetPreview(room, board, RuleTiming.AttackTargetCheck)
            ? EffectRuntime.ApplyPassiveAttackSight(room, board, geometry, attacker, seat, attack.Type,
                new(target, string.Empty, [], null), weapon, sight, attackSourceEffectId)
            : sight;
    }

    private static bool BeyondReach(FigureView attacker, FigureView target, int reach) =>
        attacker.X - (target.X + target.W - 1) > reach || target.X - (attacker.X + attacker.W - 1) > reach
        || attacker.Y - (target.Y + target.H - 1) > reach || target.Y - (attacker.Y + attacker.H - 1) > reach;

    private AttackCandidate AssessGeometry(BoardGeometry geometry, FigureView attacker, AttackDef attack,
        AttackTarget target, AttackWeapon? weapon, AttackSight sight, bool ignoreRange = false,
        bool suppressAbilities = false)
    {
        var from = new Figure(attacker.Id, attacker.Owner, []);
        var ranged = attack.Type == "ranged";
        var reach = MeleeReachForTarget(geometry, attacker, attack, target, weapon, suppressAbilities);
        if (target.Kind == "figure")
        {
            var figure = Find(board.Figures.Where(figure => StoryVisibility.CanSeeGroup(board, figure.GroupId, seat)),
                target.Id, figure => figure.Id, "目标棋子");
            if (!IsAttackFigure(figure))
                return new(target, GroupDisplay.InSentence(room, board, figure), [], "目标棋子不在场");
            if (figure.IsIncapacitated)
                return new(target, GroupDisplay.InSentence(room, board, figure), [], "目标已失去行动能力，换个目标");
            if (!FigureRules.CanBeAttackTarget(board, figure, attacker.Owner))
                return new(target, GroupDisplay.InSentence(room, board, figure), [], "任务未允许攻击中立棋子");

            // 一格最多沿各轴走一步。底座间隔已经超过延伸距离时，免去逐格寻路和视线计算。
            // 可选的延伸能力仍会在 PreviewAttackReach 中按增加后的距离重查。
            if (!ranged && !ignoreRange && BeyondReach(attacker, figure, reach))
                return new(target, GroupDisplay.InSentence(room, board, figure), [],
                    reach == 1 ? Targeting.NotAdjacent : Targeting.BeyondReach);

            var cells = AttackCells(figure).ToArray();
            // 只对指定区域内的占格免查视线。距离和阵营仍按原目标判定。
            var visibleRegion = ranged && sight.FigureSightRegionId is { } regionId
                ? StoryDeploymentCells.ResolveRegions(StoryDeploymentCells.CurrentStage(room, board), board)
                    .FirstOrDefault(region => region.Id == regionId)
                : null;
            bool WaivesSight(Cell cell) => visibleRegion?.Cells.Any(pair => pair[0] == cell.X && pair[1] == cell.Y) == true;
            var candidates = cells.Select((cell, index) => new TargetCandidate(index.ToString(),
                MeasureTarget.ForFigureCell(figure.Id, cell), figure.Owner,
                InSight: WaivesSight(cell)));
            if (!IsHostileAttackTarget(attacker, figure))
                return new(target, GroupDisplay.InSentence(room, board, figure), [],
                    figure.Id == attacker.Id ? "不能攻击自己" : "目标不是敌方棋子");
            if (!suppressAbilities && EffectRuntime.BlocksFigureSight(room, board, geometry, attacker, figure))
                return new(target, GroupDisplay.InSentence(room, board, figure), [], Targeting.OutOfSight);

            var assessments = Targeting.Evaluate(geometry, from, candidates, ranged || ignoreRange, reach, sight,
                allFiguresHostile: ControlsHostileAttacker(attacker));
            var positions = assessments.Select((assessment, index) => (assessment, cell: cells[index]))
                .Where(item => item.assessment.IsLegal)
                .Select(item => new AttackPosition(target, item.cell, item.assessment.Distance!.Value)
                {
                    SightWaived = WaivesSight(item.cell)
                }).ToArray();
            var figureLabel = GroupDisplay.InSentence(room, board, figure);
            if (positions.Length < cells.Length && ranged && IsHostileAttackTarget(attacker, figure)
                && !suppressAbilities && EffectRuntime.HasTargetPreview(room, board, RuleTiming.AttackTargetCheck)
                && EffectRuntime.HasPassiveAttackTargetRule(room, board, geometry, attacker, seat, attack.Type,
                    new(target, figureLabel, [], null), weapon, "attackTargetAdjacentToVisibleSpace", attackSourceEffectId))
            {
                var indirect = assessments.Select((assessment, index) => (assessment, cell: cells[index]))
                    .Where(item => item.assessment is { Reason: Targeting.OutOfSight, Distance: not null }
                        && HasVisibleEmptyNeighbor(geometry, MeasureTarget.ForFigure(attacker.Id), sight, MeasureTarget.ForFigureCell(target.Id, item.cell)))
                    .Select(item => new AttackPosition(target, item.cell, item.assessment.Distance!.Value));
                positions = [.. positions.Concat(indirect).OrderBy(position => position.Cell!.Value.Y)
                    .ThenBy(position => position.Cell!.Value.X)];
            }
            // 大型目标移位后可能仍覆盖原格，不能仅凭宣告格判断是否需要重选。
            for (var index = 0; index < positions.Length; index++)
                positions[index] = positions[index] with { TargetOrigin = cells[0], TargetWidth = figure.W };
            return new(target, figureLabel, positions, assessments.FirstOrDefault()?.Reason ?? "目标棋子不在场");
        }

        var (token, door, state) = RequireObject(target, closedDoor: true);
        var label = token is not null ? TokenLabel(token) : DoorLabel.For(board.Map, door!);
        if (token?.IsIncapacitated == true || state?.IsIncapacitated == true)
            return new(target, label, [], ObjectIncapacitated);
        if (IsCarriedInSkirmish(target.Id))
            return new(target, label, [], "标记正被携带");
        var objectAttackRules = token?.AttackRules ?? state?.AttackRules;
        if (!CanAttackObject(objectAttackRules, attacker))
            return new(target, label, [], ObjectAttackerBlocked);
        sight = ObjectSight(objectAttackRules, sight);

        if (token is not null)
        {
            var positions = new List<AttackPosition>();
            string? reason = null;
            foreach (var part in AttackParts(token))
            {
                var cell = new Cell(part.X, part.Y);
                // 只忽略瞄准格自己的阻挡，不能穿过同一物件的其他格。
                var map = TokenGeometry(geometry, attacker, part);
                var endpoint = TableGeometry.ObjectSightEndpoint(room, board, part);
                var assessment = Targeting.Evaluate(map, from,
                    [new(target.Id, endpoint)], ranged || ignoreRange, reach, sight,
                    ignoreTargetOccupants: true).Single();
                var indirect = ranged && !suppressAbilities && assessment is { Reason: Targeting.OutOfSight, Distance: not null }
                    && EffectRuntime.HasTargetPreview(room, board, RuleTiming.AttackTargetCheck)
                    && EffectRuntime.HasPassiveAttackTargetRule(room, board, geometry, attacker, seat, attack.Type,
                        new(target, label, [], null), weapon, "attackTargetAdjacentToVisibleSpace", attackSourceEffectId)
                    && HasVisibleEmptyNeighbor(map, MeasureTarget.ForFigure(attacker.Id), sight,
                        endpoint, geometry);
                if (assessment.IsLegal || indirect)
                {
                    if (!positions.Any(p => p.Cell == cell))
                        positions.Add(new(target, cell, assessment.Distance!.Value));
                }
                else
                    reason ??= assessment.Reason;
            }
            return new(target, label, positions.ToArray(), positions.Count == 0 ? reason : null);
        }

        // 门在边上，沿用手动攻击的边测量，不能用门另一侧的格代替。
        var measure = MeasureDoor(geometry, attacker, door!, ranged, sight);
        if (!measure.Los || measure.Distance is not { } distance)
            return new(target, label, [], "看不到这扇门，换个位置再瞄准");
        if (!ranged && distance > reach)
            return new(target, label, [], reach == 1 ? Targeting.NotAdjacent : Targeting.BeyondReach);
        return new(target, label, [new(target, null, distance, state!.InstanceId)], null);
    }

    // 占格看出手时的完整目标。即使只能瞄准一格，其他公开占格也要计入。
    private bool TargetOccupiesMultipleCells(AttackTarget target) => target.Kind switch
    {
        "figure" => board.Figures.Single(f => f.Id == target.Id) is { W: > 1 } or { H: > 1 },
        "token" when board.Tokens.Find(t => t.Id == target.Id) is { } main =>
            AttackParts(main).Any(part => part.X != main.X || part.Y != main.Y),
        _ => false
    };

    // 剧本任务的携带标记各有规则，只在遭遇战里一律排除。
    private bool IsCarriedInSkirmish(string tokenId) => board.Story is null && IsCarriedToken(tokenId);

    private IEnumerable<TokenView> AttackParts(TokenView target)
    {
        yield return target;
        if (!target.FaceUp)
            yield break;
        foreach (var part in board.Tokens)
            if (part.AttackTargetId == target.Id && part.FaceUp && part.CarrierFigureId is null && part.Health is null
                && (board.Story is null || StoryVisibility.CanSeeToken(board.Story, part.Id, null)))
                yield return part;
    }

    private BoardGeometry TokenGeometry(BoardGeometry geometry, FigureView attacker, TokenView part) =>
        TableGeometry.TokenTerrain(board, room.Package, part) == "#"
            ? TableGeometry.For(board, room.Package, attacker, ignoredTokenId: part.Id) : geometry;

    private int MeleeReachForTarget(BoardGeometry geometry, FigureView attacker, AttackDef attack,
        AttackTarget target, AttackWeapon? weapon, bool suppressAbilities = false)
    {
        var reach = attack.Reach ?? 1;
        return attack.Type == "melee" && !suppressAbilities && EffectRuntime.HasTargetPreview(room, board, RuleTiming.AttackTargetCheck, "extendAttackReach")
            ? EffectRuntime.PassiveAttackReach(room, board, geometry, attacker, seat, target, weapon, reach, attackSourceEffectId)
            : reach;
    }

    private IEnumerable<AttackCandidate> AvailableAttackTargets(BoardGeometry geometry, FigureView attacker,
        AttackDef attack, AttackTarget? excluded = null, bool figuresOnly = false, AttackWeapon? weapon = null,
        bool previewSight = false, AttackSight sight = default, bool suppressAbilities = false, AttackTarget? required = null)
    {
        // 插入攻击会逐个预检目标，先排除其余对象，避免反复计算全场视线和攻击位置。
        bool Matches(string kind, string id) => required is null || (required.Kind == kind && required.Id == id);

        foreach (var figure in board.Figures)
            if (Matches("figure", figure.Id) && IsHostileAttackTarget(attacker, figure) && CanBeAttacked(figure) && figure.Id != excluded?.Id
                // 指定原目标时只是在选择顺劈对象，不会宣告新攻击。
                && (excluded is null || FigureRules.CanBeTargeted(board, figure))
                && StoryVisibility.CanSeeGroup(board, figure.GroupId, seat))
            {
                if (excluded is null && DeclarationBlock(attacker, figure.Id) is not null)
                {
                    if (ExplainActions)
                        attackBlock ??= DeclarationBlock(attacker, figure.Id, visibleOnly: true);
                    continue;
                }
                yield return AssessTarget(geometry, attacker, attack, new("figure", figure.Id), weapon: weapon,
                    previewSight: previewSight, sight: sight, suppressAbilities: suppressAbilities);
            }

        if (figuresOnly || required?.Kind == "figure")
            yield break;

        foreach (var token in board.Tokens)
            if (Matches("token", token.Id) && token.Health.HasValue && !token.IsIncapacitated && !IsCarriedInSkirmish(token.Id)
                && (excluded?.Kind != "token" || token.Id != excluded.Id)
                && (board.Story is null ? TokenFaces.CanSee(room, board, token, seat) : StoryVisibility.CanSeeToken(board.Story, token.Id, seat)))
                yield return AssessTarget(geometry, attacker, attack, new("token", token.Id), weapon: weapon,
                    previewSight: previewSight, sight: sight, suppressAbilities: suppressAbilities);

        if (required is not null && required.Kind != "door")
            yield break;

        var doors = DoorObjects.Groups(room, board);
        foreach (var (id, state) in board.DoorObjects)
            if (Matches("door", id) && state.Health.HasValue && !state.IsIncapacitated && (excluded?.Kind != "door" || id != excluded.Id)
                && DoorObjects.Find(board, doors, id) is { } door && !DoorObjects.IsOpen(board, door))
                yield return AssessTarget(geometry, attacker, attack, new("door", id), weapon: weapon,
                    previewSight: previewSight, sight: sight, suppressAbilities: suppressAbilities);
    }

    private IEnumerable<Cell> AttackCells(FigureView figure)
    {
        if (figure.X is not { } left || figure.Y is not { } top)
            yield break;

        for (var y = top; y < Math.Min(top + figure.H, board.Map.Height); y++)
            for (var x = left; x < Math.Min(left + figure.W, board.Map.Width); x++)
                yield return new(x, y);
    }

    private bool HasVisibleEmptyNeighbor(BoardGeometry geometry, MeasureTarget from, AttackSight sight,
        MeasureTarget to, BoardGeometry? sightGeometry = null)
    {
        var target = to.Cell;
        for (var y = Math.Max(0, target.Y - 1); y <= Math.Min(board.Map.Height - 1, target.Y + 1); y++)
            for (var x = Math.Max(0, target.X - 1); x <= Math.Min(board.Map.Width - 1, target.X + 1); x++)
            {
                var cell = new Cell(x, y);
                var space = MeasureTarget.At(cell);
                if (cell != target && !board.Figures.Any(figure => IsAttackFigure(figure) && Occupies(figure, cell))
                    && geometry.IsAdjacent(space, to) && sight.CanSee(sightGeometry ?? geometry, from, space))
                    return true;
            }

        return false;
    }

    private static bool IsAttackFigure(FigureView figure) =>
        StatusDeployment.IsOnMap(figure) && !figure.IsWithdrawn;

    private static bool CanBeAttacked(FigureView figure) =>
        IsAttackFigure(figure) && !figure.IsIncapacitated;

    private string TargetChoiceLabel(AttackCandidate candidate) =>
        candidate.Target.Kind switch
        {
            "token" => TokenFaces.ChoiceLabel(board, seat, candidate.Target.Id, candidate.Label),
            "figure" when board.Figures.Find(f => f.Id == candidate.Target.Id) is { } figure =>
                GroupDisplay.InSentence(room, board, figure, seat),
            _ => candidate.Label
        };

    private ChoiceOptionView TargetOption(AttackCandidate candidate, int index)
    {
        var label = TargetChoiceLabel(candidate);
        var option = candidate.Positions[0].Cell is { } cell
            ? Option(index, $"{label}（{CellLabel.For(cell.X, cell.Y)}）") with { Cell = cell }
            : Option(index, label);
        return option with { Target = candidate.Target };
    }

    private string? AttackAudience(string attackerId, AttackTarget target) =>
        !StoryVisibility.CanSeeFigure(board, attackerId, null)
        || target.Kind == "figure" && !StoryVisibility.CanSeeFigure(board, target.Id, null)
            ? "p1" : ObjectAudience(board, target);
}
