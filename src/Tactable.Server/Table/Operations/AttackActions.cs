using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed record AttackState(string Id, long Seq, string Seat, string AttackerId)
{
    public AttackPosition? Position { get; init; }
    public AttackCandidate[] Candidates { get; init; } = [];
    public byte[] Seed { get; init; } = [];
    public bool TargetStillLegal { get; init; } = true;
    public int Rerolls { get; init; }
    public SurgeDef[] Surges { get; init; } = [];
    public string[] Purchases { get; init; } = [];
    public string[] AttackConditionsToRemove { get; init; } = [];
    public string[] DefenseConditionsToRemove { get; init; } = [];
}

internal sealed partial class BoardActions
{
    private static readonly SurgeDef HeroStrainRecovery = new(1, 0, 0, null)
    {
        RecoverStrain = 1, TextZh = "恢复 1 点疲劳"
    };

    private const string AttackTargetChoice = "attack.target";
    private const string AttackCellChoice = "attack.cell";
    private const string RerollChoice = "attack.reroll";
    private const string SurgeChoice = "surge";
    private const string CleaveChoice = "attack.cleave";
    private const string Pass = "finish";

    internal static void RegisterAttack(RuleHooks hooks)
    {
        // 流水线在同一时点的房间和座位效果运行后继续。待选会自动暂停剩余队列。
        hooks.Register(RuleTiming.AttackDeclare, RuleHookScope.P2, int.MaxValue, "attack.pipeline.prepare",
            (rules, trigger) => ResumeAttack(rules, trigger)?.RollAttack(rules));
        hooks.Register(RuleTiming.AttackRoll, RuleHookScope.P2, int.MaxValue, "attack.pipeline.resolve",
            (rules, trigger) => ResumeAttack(rules, trigger)?.ContinueAfterRoll(rules));
        hooks.RegisterChoice(AttackTargetChoice, (rules, option, _) =>
        {
            var actions = ResumeAttack(rules);
            actions.ChoosePosition(rules, actions.CurrentAttack.Candidates[ChoiceIndex(option)]);
        });
        hooks.RegisterChoice(AttackCellChoice, (rules, option, _) =>
        {
            var actions = ResumeAttack(rules);
            actions.SelectPosition(rules, actions.CurrentAttack.Candidates.Single().Positions[ChoiceIndex(option)]);
        });
        hooks.RegisterChoice(RerollChoice, (rules, option, _) => ResumeAttack(rules).ResolveReroll(rules, option));
        hooks.RegisterChoice(SurgeChoice, (rules, option, _) => ResumeAttack(rules).ResolveSurge(rules, option));
        hooks.RegisterChoice(CleaveChoice, (rules, option, _) => ResumeAttack(rules).ResolveCleave(rules, option));
    }

    private static BoardActions ResumeAttack(RuleBatchContext rules) =>
        new(rules.Room, rules.Board, rules.Board.Attack!.Seat, default);

    private static BoardActions? ResumeAttack(RuleBatchContext rules, RuleTrigger trigger) =>
        trigger.Key == rules.Board.Attack?.Id ? ResumeAttack(rules) : null;

    private AttackState CurrentAttack => board.Attack!;

    private string DeclareAttack(RuleBatchContext rules)
    {
        if (board.Phase != BoardState.ActivationPhase)
            throw new OperationError("只能在激活阶段攻击");
        var attacker = RequireAttacker(input.Text("attackerFigureId"));
        var attack = AttackFace(attacker).Attack;
        var geometry = TableGeometry.For(board, room.Package.Settings?.Geometry);
        var candidates = input.Property("target").ValueKind == JsonValueKind.Undefined
            ? AvailableAttackTargets(geometry, attacker, attack).Where(candidate => candidate.Positions.Length > 0).ToArray()
            : [AssessTarget(geometry, attacker, attack, AttackTarget.Read(input))];
        if (candidates.Length == 0)
            throw new OperationError("没有合法的攻击目标");

        board.Attack = new(RoomState.NewId(), room.Seq + 1, seat, attacker.Id) { Candidates = candidates };
        if (candidates.Length == 1)
        {
            CardAudience = AttackAudience(attacker.Id, candidates[0].Target);
            ChoosePosition(rules, candidates[0]);
        }
        else
        {
            if (!StoryVisibility.CanSeeFigure(board, attacker.Id, null))
                CardAudience = "p1";
            rules.Ask(seat, AttackTargetChoice, "请选择攻击目标",
                candidates.Select((candidate, index) => Option(index, TargetChoiceLabel(candidate))).ToArray(), AttackTargetChoice);
        }
        return "宣告自动攻击";
    }

    private void ChoosePosition(RuleBatchContext rules, AttackCandidate candidate)
    {
        if (candidate.Positions.Length == 0)
            throw new OperationError(candidate.Reason!);
        if (candidate.Positions.Length == 1)
        {
            SelectPosition(rules, candidate.Positions[0]);
            return;
        }

        board.Attack = CurrentAttack with { Candidates = [candidate] };
        rules.Ask(seat, AttackCellChoice, "请选择目标的一个占格",
            candidate.Positions.Select((position, index) =>
                Option(index, $"坐标（{position.Cell!.Value.X}，{position.Cell.Value.Y}），距离 {position.Distance}"))
            .ToArray(), AttackCellChoice);
    }

    private void SelectPosition(RuleBatchContext rules, AttackPosition position)
    {
        board.Attack = CurrentAttack with { Position = position, Candidates = [] };
        rules.Enqueue(RuleTiming.AttackDeclare, CurrentAttack.Id, AttackTrigger());
    }

    private JsonElement AttackTrigger() => JsonSerializer.SerializeToElement(new
    {
        rollId = CurrentAttack.Id,
        attackerFigureId = CurrentAttack.AttackerId,
        target = CurrentAttack.Position!.Target,
        targetCell = CurrentAttack.Position.Cell,
        seat
    }, Database.Json);

    private void RollAttack(RuleBatchContext rules)
    {
        var state = CurrentAttack;
        var attacker = RequireAttacker(state.AttackerId);
        var attackFace = AttackFace(attacker);
        var position = state.Position!;
        var target = position.Target;
        var assessed = AssessTarget(TableGeometry.For(board, room.Package.Settings?.Geometry), attacker, attackFace.Attack, target);
        var currentPosition = assessed.Positions.FirstOrDefault(candidate => candidate.Cell == position.Cell);
        if (currentPosition is null)
            throw new OperationError(assessed.Reason ?? "指定占格已不能攻击");
        var defender = target.Kind == "figure" ? board.Figures.Single(figure => figure.Id == target.Id) : null;
        var offense = AttackConditions(attacker);
        var defense = defender is null ? [] : AttackConditions(defender);
        var attackDice = attackFace.Attack.Dice;
        var defenseDice = defender is null ? [] : AttackFace(defender).Defense;
        var focusDie = FocusDie(attackFace.Attack);
        var focused = focusDie is not null && offense.Any(condition => condition.CanonicalId == ConditionEngine.Focused);
        if (focused)
            attackDice = [.. attackDice, focusDie!];

        CheckDiceCount(attackDice.Length + defenseDice.Length);
        var seed = RandomNumberGenerator.GetBytes(32);
        var dice = attackDice.Select((id, index) => CastAttackDie(id, "attack", seed, index))
            .Concat(defenseDice.Select((id, index) => CastAttackDie(id, "defense", seed, attackDice.Length + index))).ToArray();
        var modifiers = new RollModifiers(0,
            offense.Count(condition => condition.CanonicalId == ConditionEngine.Hidden) - offense.Count(condition => condition.CanonicalId == ConditionEngine.Weakened),
            -2 * defense.Count(condition => condition.CanonicalId == ConditionEngine.Hidden),
            0, -defense.Count(condition => condition.CanonicalId == ConditionEngine.Weakened), 0, 0, []);
        var audience = AttackAudience(attacker.Id, target);
        var label = $"{attacker.Label} 攻击 {assessed.Label}";
        var roll = new RollView(state.Id, state.Seq, seat, "attack", label, attacker.Id, defender?.Id,
            new(currentPosition.Distance, true, attackFace.Attack.Type == "ranged"), dice, modifiers, null, false)
        {
            Automatic = true, Target = target, TargetCell = position.Cell, TargetAudience = audience,
            TargetInstanceId = target.Kind == "door" ? board.DoorObjects[target.Id].InstanceId : null
        };
        board.Attack = state with
        {
            Position = currentPosition, Seed = seed, Rerolls = attackFace.Attack.Rerolls,
            Surges = FigureDamage.IsHero(room, board, attacker)
                ? [.. attackFace.Surges, HeroStrainRecovery] : attackFace.Surges,
            AttackConditionsToRemove = offense.Where(condition => condition.CanonicalId == ConditionEngine.Hidden).Select(condition => condition.Id).ToArray(),
            DefenseConditionsToRemove = defense.Where(condition => condition.CanonicalId == ConditionEngine.Hidden).Select(condition => condition.Id).ToArray()
        };
        AddRoll(roll);
        rules.Log(RuleTiming.AttackRoll, $"{label}，攻击骰 {DiceText(dice.Where(die => die.Pool == "attack").ToArray())}，"
            + $"防御骰 {DiceText(dice.Where(die => die.Pool == "defense").ToArray())}", audience);
        if (focused)
            RemoveAttackConditions(rules, attacker, offense.Where(condition => condition.CanonicalId == ConditionEngine.Focused)
                .Select(condition => condition.Id).ToArray(), audience);
        rules.Enqueue(RuleTiming.AttackRoll, state.Id, AttackTrigger());
    }

    private string? FocusDie(AttackDef attack) => attack.FocusDie
        ?? room.Package.Dice.FirstOrDefault(die => die.Pool == "attack" && (die.Id == "green" || die.Color == "green"))?.Id;

    private RollDie CastAttackDie(string id, string pool, byte[] seed, int draw)
    {
        // 同一种子和抽取序号总是给出同一个骰面。种子只在结算后公开。
        Span<byte> counter = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(counter, draw);
        var hash = HMACSHA256.HashData(seed, counter);
        var face = BinaryPrimitives.ReadUInt64LittleEndian(hash) % (ulong)Definition(id).Faces.Length;
        return new(id, pool, (int)face);
    }

    private static ChoiceOptionView Option(int index, string label) => new(index.ToString(CultureInfo.InvariantCulture), label);
    private static int ChoiceIndex(string option) => int.Parse(option, CultureInfo.InvariantCulture);
}
