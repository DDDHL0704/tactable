using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Geometry;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record AttackCompletion(int DamageSuffered, string? Audience,
    AttackCondition[] Conditions, EffectWindow Window, string Summary, string? Report = null);

internal sealed record AttackWeaponChoice(AttackWeapon Weapon, AttackCandidate[] Candidates);

internal sealed record AttackState(string Id, long Seq, string Seat, string AttackerId)
{
    public DieSource[] DieSources { get; init; } = [];
    public AttackBonus[] StepModifiers { get; init; } = [];
    public AttackBonus[] ResultSources { get; init; } = [];
    public string? ExtraSource { get; init; }
    public ChoiceSource? ExtraOrigin { get; init; }
    internal string? ExtraLabel => ExtraOrigin?.AttackLabel(this) ?? ExtraSource;
    public StepReroll[] StepRerolls { get; init; } = [];
    public bool NeedsConfirmation { get; init; }
    public Cell? RequestedCell { get; init; }
    public AttackWeaponChoice[]? PreviousWeapons { get; init; }
    public AttackCandidate[]? PreviousTargets { get; init; }
    public AttackSight Sight { get; init; }
    public bool DeclaredLos { get; init; } = true;
    public AttackActionCharge? ActionCharge { get; init; }
    public AttackPosition? Position { get; init; }
    public bool TargetReplaced { get; init; }
    public bool TargetReplacementIgnoreRange { get; init; }
    public AttackCandidate[] Candidates { get; init; } = [];
    public AttackWeapon? Weapon { get; init; }
    public AttackWeaponChoice[]? WeaponChoices { get; init; }
    public ScenarioAttackOverride? AttackOverride { get; init; }
    public AttackDef? EffectAttack { get; init; }
    public string? SourceEffectId { get; init; }
    public string[]? BaseAttackDice { get; init; }
    public AttackDiceChoice? DiceChoice { get; init; }
    public int? ModifiedReach { get; init; }
    public int RecoverStrain { get; init; }
    public int Cleave { get; init; }
    public int[] SeparateCleaves { get; init; } = [];
    public AttackTarget?[] CleaveChoices { get; init; } = [];

    internal int[] CleaveAmounts(AttackOutcome outcome) =>
        outcome.Cleave is { } ordinary ? [ordinary.DamagePerTarget, .. SeparateCleaves] : SeparateCleaves;

    public SurgeDef[]? EffectSurges { get; init; }
    public SurgeDef[]? AddedSurges { get; init; }
    public int AddedBlast { get; init; }
    public int? RemainingBlast { get; init; }
    public string? WeaponAttackType { get; init; }
    public string[] DefenseDice { get; init; } = [];
    public string[] AttackDice { get; init; } = [];
    public string[] ChosenDice { get; init; } = [];
    public bool RemoveAttackDie { get; init; }
    public bool ClearDefenseDice { get; init; }
    public bool SuppressAbilities { get; init; }
    public bool SuppressAttackerAbilities { get; init; }
    public int[] RemovedDefenseResults { get; init; } = [];
    public int? RemovedAttackDieIndex { get; init; }
    public byte[] Seed { get; init; } = [];
    public bool TargetStillLegal { get; init; } = true;
    public bool ForcedMiss { get; init; }
    public int? FixedAccuracy { get; init; }
    public int MinimumAccuracy { get; init; }
    public int Rerolls { get; init; }
    public SurgeDef[] Surges { get; init; } = [];
    public int SurgeUseBonus { get; init; }
    public int GrantedSurgeUses { get; init; }
    public string[] Purchases { get; init; } = [];
    // null 沿用逐项询问，空数组表示本单已花完。中途插入另一击时随外层攻击一起挂起。
    public string[]? NextSurgeIds { get; init; }
    public bool SkippedSurges { get; init; }
    public Dictionary<string, JsonElement>? SurgePurchaseIcons { get; init; }
    public string[] SuppressedKeywords { get; init; } = [];
    public AttackFlag[] Flags { get; init; } = [];
    public PlayedCommand[] Commands { get; init; } = [];
    public Dictionary<string, int> PowerMarkerPayments { get; init; } = [];
    public bool ResultsLocked { get; init; }
    public RollModifiers? EffectModifiers { get; init; }
    public Dictionary<string, int> RollConversions { get; init; } = [];
    public Dictionary<string, string>? ContentSurges { get; init; }
    // 来源公开的电能力，日志可以写名字。
    public string[] PublicContentSurges { get; init; } = [];
    public SurgeTally? ClosedSurges { get; init; }
    public int SurgeFundedDeploymentSpent { get; init; }
    public string? SurgeSources { get; init; }
    public ConditionRollSnapshot? AttackConditions { get; init; }
    public AttackCompletion? Completion { get; init; }
    public string? DamageReplacement { get; init; }
    public string? DamageReplacementLabel { get; init; }
    public AttackTarget? RedirectedFrom { get; init; }
    public int? GuardedDamage { get; init; }
}

internal sealed partial class BoardActions
{
    private static readonly SurgeDef HeroStrainRecovery = new(1, 0, 0, null)
    {
        RecoverStrain = 1, TextZh = "恢复 1 点疲劳"
    };

    private const string WeaponChoice = "attack.weapon";
    private const string PrepareAttackAfterDefeat = "attack.pipeline.prepareAfterDefeat";
    private const string OfferPowerMarkerContinuation = "attack.pipeline.offerPowerMarker";
    private const string PowerMarkerContinuation = "attack.pipeline.afterPowerMarker";
    private const string RollAttackAfterDefeat = "attack.pipeline.rollAfterDefeat";
    private const string ContinueAfterRollAfterDefeat = "attack.pipeline.continueAfterRollAfterDefeat";
    internal const string RevalidateAttackContinuation = "attack.pipeline.revalidateAfterInterrupt";
    private const string AttackTargetChoice = "attack.target";
    private const string AttackCellChoice = "attack.cell";
    private const string RerollChoice = "attack.reroll";
    internal const string AfterSurgeSpend = "attack.pipeline.spend";
    internal const string AfterSurgeResolve = "attack.pipeline.surge";
    internal const string SurgeChoice = "surge";
    private const string CleaveChoice = "attack.cleave";
    private const string Pass = "finish";

    internal static void RegisterAttack(RuleHooks hooks)
    {
        // 流水线在同一时点的房间和座位效果运行后继续。待选会自动暂停剩余队列。
        hooks.Register(RuleTiming.AttackTargeting, RuleHookScope.AfterSides, 0, "attack.pipeline.targetConfirmed",
            (rules, trigger) => ResumeAttack(rules, trigger)?.FinishAttackTargeting(rules));
        hooks.Register(RuleTiming.AttackReplaceTarget, RuleHookScope.AfterSides, 0, "attack.pipeline.beforeDeclare",
            (rules, trigger) => ResumeAttack(rules, trigger)?.EnqueueAttackWindow(rules, RuleTiming.AttackBeforeDeclare));
        hooks.Register(RuleTiming.AttackBeforeDeclare, RuleHookScope.AfterSides, 0, "attack.pipeline.declare",
            (rules, trigger) => ResumeAttack(rules, trigger)?.EnqueueAttackDeclaration(rules));
        hooks.Register(RuleTiming.AttackDeclare, RuleHookScope.AfterSides, 0, "attack.pipeline.prepare",
            (rules, trigger) => ResumeAttack(rules, trigger)?.PrepareDeclaredAttack(rules));
        hooks.RegisterContinuation(PrepareAttackAfterDefeat,
            (rules, trigger) => ResumeAttack(rules, trigger)?.PrepareDeclaredAttack(rules));
        hooks.RegisterContinuation(OfferPowerMarkerContinuation,
            (rules, trigger) => ResumeAttack(rules, trigger)?.ShowAttackPowerMarker(rules, trigger));
        hooks.RegisterContinuation(PowerMarkerContinuation,
            (rules, trigger) => ResumeAttack(rules, trigger)?.ContinueAfterPowerMarker(rules, trigger));
        hooks.RegisterContinuation(RollAttackAfterDefeat,
            (rules, trigger) => ResumeAttack(rules, trigger)?.RollAttack(rules));
        hooks.RegisterContinuation(ContinueAfterRollAfterDefeat,
            (rules, trigger) => ResumeAttack(rules, trigger)?.ContinueAfterRoll(rules));
        hooks.RegisterContinuation(AfterModifierResponse,
            (rules, trigger) => ResumeAttack(rules, trigger)?.ResumeBeforeModifiers(rules));
        hooks.RegisterContinuation(RevalidateAttackContinuation,
            (rules, trigger) => ResumeAttack(rules, trigger)?.RevalidateInterruptedAttack(rules));
        hooks.Register(RuleTiming.AttackDicePool, RuleHookScope.AfterSides, 0, "attack.pipeline.roll",
            (rules, trigger) => ResumeAttack(rules, trigger)?.RollAttack(rules));
        hooks.Register(RuleTiming.AttackRoll, RuleHookScope.AfterSides, 0, "attack.pipeline.resolve",
            (rules, trigger) => ResumeAttack(rules, trigger)?.ContinueAfterRoll(rules));
        hooks.Register(RuleTiming.AttackBeforeSurges, RuleHookScope.AfterSides, 0, "attack.pipeline.offerSurges",
            (rules, trigger) => ResumeAttack(rules, trigger)?.BeginSurgeChoices(rules));
        hooks.Register(RuleTiming.AttackSurgeSpend, RuleHookScope.AfterSides, 0, AfterSurgeSpend,
            (rules, trigger) => ResumeAttack(rules, trigger)?.EnqueueSurgeResolution(rules, trigger));
        hooks.Register(RuleTiming.AttackSurgeResolve, RuleHookScope.AfterSides, 0, AfterSurgeResolve,
            (rules, trigger) => ResumeAttack(rules, trigger)?.ContinueAfterSurge(rules));
        hooks.Register(RuleTiming.DefenseResolve, RuleHookScope.AfterSides, 0, "attack.pipeline.defense",
            (rules, trigger) => ResumeAttack(rules, trigger)?.ContinueAfterDefense(rules));
        hooks.Register(RuleTiming.AttackResolve, RuleHookScope.AfterSides, 0, "attack.pipeline.damage",
            (rules, trigger) => ResumeAttack(rules, trigger)?.ContinueAfterAttackResolve(rules));
        hooks.Register(RuleTiming.AttackDamage, RuleHookScope.AfterSides, 0, "attack.pipeline.applyDamage",
            (rules, trigger) => ResumeAttack(rules, trigger)?.ContinueAfterAttackDamage(rules));
        hooks.RegisterChoice("attack.confirm", (rules, option, _) => ResumeAttack(rules).ConfirmAttack(rules, option));
        hooks.RegisterChoice(WeaponChoice, (rules, option, _) =>
        {
            var actions = ResumeAttack(rules);
            var chosen = actions.CurrentAttack.WeaponChoices!.Single(item => item.Weapon.CardId == option);
            rules.Board.Attack = actions.CurrentAttack with { Weapon = chosen.Weapon, WeaponChoices = null };
            actions.OfferAttackTargets(rules, chosen.Candidates);
        });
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
        hooks.RegisterChoice(ReselectCellChoice, (rules, option, data) =>
        {
            var actions = ResumeAttack(rules);
            actions.SetAttackPosition(actions.CurrentAttack.Candidates.Single().Positions[ChoiceIndex(option)]);
            switch (data!.Value.GetString())
            {
                case RollAttackAfterDefeat: actions.RollAttack(rules); break;
                case ContinueAfterRollAfterDefeat: actions.ContinueAfterRoll(rules); break;
                case AfterModifierResponse: actions.ResumeBeforeModifiers(rules); break;
                case RuleTiming.AttackResolve: actions.ContinueAfterAttackResolve(rules); break;
                case RuleTiming.AttackDamage: actions.ContinueAfterAttackDamage(rules); break;
                case RevalidateAttackContinuation: break; // 插入攻击返回时，原攻击剩余的钩子已在队列里。
            }
        });
        hooks.RegisterChoice(AttackRedirectChoice, (rules, option, _) =>
            ResumeAttack(rules).ResolveAttackRedirect(rules, option));
        hooks.RegisterChoice(AttackDiceChoiceKind, (rules, option, _) =>
            ResumeAttack(rules).ChooseAttackDie(rules, option));
        hooks.RegisterChoice(RemoveAttackDieChoice, (rules, option, _) =>
            ResumeAttack(rules).ChooseAttackDieRemoval(rules, option));
        hooks.RegisterContinuation(AfterRerollResponse, ResumeAfterRerollResponse);
        hooks.RegisterChoice(RerollChoice, (rules, option, _) => ResumeAttack(rules).ResolveReroll(rules, option));
        hooks.RegisterChoice(EffectRerollChoice, (rules, option, data) => ResumeAttack(rules).ResolveEffectReroll(rules,
            option, data!.Value.Deserialize<EffectReroll>(Database.Json)!));
        hooks.RegisterChoice(AttackPowerChoice, (rules, option, data) =>
            ResumeAttack(rules).ResolveAttackPowerMarker(rules, option, data!.Value));
        hooks.RegisterChoice(AttackObjectDefenseChoice, (rules, option, data) =>
            ResumeAttack(rules).ResolveObjectDefense(rules, option, data!.Value.Deserialize<ObjectDefenseThreatResponse>(Database.Json)!));
        hooks.RegisterChoice(SurgeChoice, (rules, option, _) => ResumeAttack(rules).ResolveSurge(rules, option));
        hooks.RegisterChoice(CleaveChoice, (rules, option, _) => ResumeAttack(rules).ResolveCleave(rules, option));
    }

    internal static BoardActions ResumeAttack(RuleBatchContext rules) =>
        new(rules.Room, rules.Board, rules.Board.Attack!.Seat, default,
            attackSourceEffectId: rules.Board.Attack.SourceEffectId);

    private static BoardActions? ResumeAttack(RuleBatchContext rules, RuleTrigger trigger) =>
        rules.Board.Attack is { } attack &&
        (trigger.Key == attack.Id || EffectRuntime.ReadWindow(rules, trigger).AttackId == attack.Id)
            ? ResumeAttack(rules) : null;

    private AttackState CurrentAttack => board.Attack!;

    internal static void DeclareInsertedAttack(RuleBatchContext rules, FigureView figure, AttackTarget? target,
        AttackDef? attack = null, SurgeDef[]? surges = null, string? weapon = null,
        string? weaponAttackType = null, InsertedAttackModifiers? modifiers = null, IReadOnlySet<string>? excludedTargetIds = null,
        string? excludedWeaponCardId = null, string? controllerSeat = null, AttackActionCharge? actionCharge = null,
        string? sourceEffectId = null, AttackWeapon[]? borrowedWeapons = null) =>
        new BoardActions(rules.Room, rules.Board, controllerSeat ?? figure.Owner, default, attackSourceEffectId: sourceEffectId)
            .DeclareAttack(rules, figure, target, attack, surges, weaponSelector: weapon,
                initialModifiers: modifiers, weaponAttackType: weaponAttackType, excludedTargetIds: excludedTargetIds,
                excludedWeaponCardId: excludedWeaponCardId, actionCharge: actionCharge, borrowedWeapons: borrowedWeapons, confirm: true);

    private string DeclareAttack(RuleBatchContext rules)
    {
        if (board.Phase != BoardState.ActivationPhase)
            throw new OperationError("只能在激活阶段攻击");
        var attacker = RequireAttacker(input.Text("attackerFigureId"));
        var target = input.Property("target").ValueKind == JsonValueKind.Undefined ? null : AttackTarget.Read(input);
        return DeclareAttack(rules, attacker, target, weaponCardId: input.OptionalText("weaponCardId"), requestedCell: RequestedCell());
    }

    private string DeclareAttack(RuleBatchContext rules, FigureView attacker, AttackTarget? target,
        AttackDef? effectAttack = null, SurgeDef[]? effectSurges = null, string? weaponCardId = null,
        string? weaponSelector = null, InsertedAttackModifiers? initialModifiers = null, string? weaponAttackType = null,
        IReadOnlySet<string>? excludedTargetIds = null, string? excludedWeaponCardId = null, AttackActionCharge? actionCharge = null,
        AttackWeapon[]? borrowedWeapons = null, bool confirm = false, Cell? requestedCell = null)
    {
        CheckDeclaration(attacker, target);
        var profile = borrowedWeapons is null ? ScenarioAttack(attacker) : null;
        var weapons = borrowedWeapons ?? (effectAttack is null && profile is null ? CarriedWeapons(attacker).ToArray() : []);
        var hadCarriedWeapons = weapons.Length > 0;
        if (weaponCardId is not null)
            weapons = [RequireWeapon(weapons, weaponCardId)];
        if (weaponSelector is not null)
            weapons = weapons.Where(weapon => MatchesWeapon(weapon, weaponSelector)).ToArray();
        if (excludedWeaponCardId is not null)
            weapons = weapons.Where(weapon => weapon.CardId != excludedWeaponCardId).ToArray();

        var geometry = TableGeometry.For(board, room.Package, attacker);
        var unarmed = profile?.Unarmed == true;
        board.Attack = new(RoomState.NewId(), rules.Sequence, seat, attacker.Id)
        {
            NeedsConfirmation = confirm,
            RequestedCell = requestedCell,
            Sight = new(IgnoreFigures: initialModifiers?.IgnoreFigureBlockers == true,
                FigureSightRegionId: initialModifiers?.FigureSightRegionId),
            FixedAccuracy = initialModifiers?.FixedAccuracy,
            AttackOverride = profile,
            EffectAttack = effectAttack,
            SourceEffectId = attackSourceEffectId,
            ExtraSource = initialModifiers?.SourceLabel,
            ExtraOrigin = initialModifiers?.Origin,
            StepModifiers = initialModifiers is { } initial
                ? Bonuses(new(initial.Damage, initial.Surge, initial.Accuracy, Pierce: initial.Pierce)) : [],
            EffectSurges = effectSurges,
            WeaponAttackType = weaponAttackType,
            ActionCharge = actionCharge,
            EffectModifiers = initialModifiers is null ? null
                : new RollModifiers(initialModifiers.Damage, initialModifiers.Surge, initialModifiers.Accuracy,
                    0, 0, initialModifiers.Pierce, 0, []),
            AttackDice = initialModifiers?.AttackDice ?? [],
            DefenseDice = initialModifiers?.DefenseDice ?? [],
            RemoveAttackDie = initialModifiers?.RemoveAttackDie ?? false,
            ClearDefenseDice = initialModifiers?.ClearDefenseDice ?? false,
            SuppressAbilities = initialModifiers?.SuppressAbilities ?? false,
            SuppressAttackerAbilities = initialModifiers?.SuppressAttackerAbilities ?? false,
            AddedSurges = initialModifiers?.Surges,
            AddedBlast = initialModifiers?.Blast ?? 0
        };
        if (weapons.Length <= 1)
        {
            var weapon = weapons.SingleOrDefault();
            if (weapon is null && (borrowedWeapons is not null || weaponAttackType is not null || AttackWeapon.IsTraitSelector(weaponSelector)
                || hadCarriedWeapons && excludedWeaponCardId is not null))
                throw new OperationError("没有可用于本次攻击的武器");
            board.Attack = CurrentAttack with { Weapon = weapon };
            var attack = effectAttack ?? profile?.Attack ?? WeaponAttack(weapon) ?? AttackFace(attacker).Attack;
            OfferAttackTargets(rules, Candidates(attack, weapon));
        }
        else
        {
            var choices = weapons.Select(weapon => new AttackWeaponChoice(weapon, Candidates(WeaponAttack(weapon)!, weapon)))
                .Where(choice => choice.Candidates.Any(candidate => candidate.Positions.Length > 0)).ToArray();
            if (choices.Length == 0)
                throw new OperationError("没有合法的攻击目标");
            if (choices.Length == 1)
            {
                board.Attack = CurrentAttack with { Weapon = choices[0].Weapon };
                OfferAttackTargets(rules, choices[0].Candidates);
            }
            else
            {
                OfferWeapons(rules, choices);
            }
        }
        return "宣告自动攻击";

        AttackCandidate[] Candidates(AttackDef attack, AttackWeapon? weapon)
        {
            bool HasDice(AttackCandidate candidate) => HasAttackDice(geometry, attacker, attack, weapon, candidate, initialModifiers);
            if (target is null)
            {
                var choices = AvailableAttackTargets(geometry, attacker, attack, figuresOnly: unarmed, weapon: weapon,
                    previewSight: true, sight: CurrentAttack.Sight, suppressAbilities: CurrentAttack.SuppressAbilities)
                    .Where(candidate => candidate.Positions.Length > 0 && excludedTargetIds?.Contains(candidate.Target.Id) != true)
                    .Where(HasDice).ToArray();
                if (choices.Length == 0 && !HasBaseAttackDice(attack, initialModifiers))
                    throw new OperationError("没有可用的攻击");
                return choices;
            }

            var candidate = AssessTarget(geometry, attacker, attack, target, figuresOnly: unarmed, weapon: weapon,
                previewSight: true, sight: CurrentAttack.Sight, suppressAbilities: CurrentAttack.SuppressAbilities);
            if (candidate.Positions.Length > 0 && !HasDice(candidate))
                throw new OperationError("没有可用的攻击");
            return [candidate];
        }

        AttackDef? WeaponAttack(AttackWeapon? weapon) => weapon is null ? null
            : weaponAttackType is null ? weapon.Profile.Attack
            : weapon.Profile.Attack with { Type = weaponAttackType };
    }

    private void OfferWeapons(RuleBatchContext rules, AttackWeaponChoice[] choices)
    {
        board.Attack = CurrentAttack with { WeaponChoices = choices, Weapon = null,
            PreviousWeapons = CurrentAttack.NeedsConfirmation ? choices : null };
        rules.Ask(seat, WeaponChoice, "这次用哪件武器攻击？",
            choices.Select(choice => new ChoiceOptionView(choice.Weapon.CardId, choice.Weapon.Label)).ToArray(), WeaponChoice);
    }

    private void OfferAttackTargets(RuleBatchContext rules, AttackCandidate[] candidates)
    {
        if (candidates.Length == 0)
            throw new OperationError("没有合法的攻击目标");
        if (candidates.Length == 1)
        {
            CardAudience = AttackAudience(CurrentAttack.AttackerId, candidates[0].Target);
            ChoosePosition(rules, candidates[0]);
            return;
        }

        board.Attack = CurrentAttack with { Candidates = candidates,
            PreviousTargets = CurrentAttack.NeedsConfirmation ? candidates : null };
        if (!StoryVisibility.CanSeeFigure(board, CurrentAttack.AttackerId, null))
            CardAudience = "p1";
        var options = candidates.Select(TargetOption).ToArray();
        rules.Ask(seat, AttackTargetChoice, "要攻击谁或哪个物件？", options, AttackTargetChoice,
            combined: CombinedAttackTargets(candidates, options));
    }

    private void ChoosePosition(RuleBatchContext rules, AttackCandidate candidate)
    {
        if (candidate.Positions.Length == 0)
            throw new OperationError(candidate.Reason!);
        if (CurrentAttack.RequestedCell is { } requested)
        {
            var matches = candidate.Positions.Where(p => p.Cell == requested).ToArray();
            if (matches.Length == 0)
                throw new OperationError("请选择目标的合法占格");
            // 同格仍可能有多种借位方式，不能代选。
            candidate = candidate with { Positions = matches };
        }
        if (candidate.Positions.Length == 1)
        {
            SelectPosition(rules, candidate.Positions[0]);
            return;
        }

        AskPosition(rules, candidate);
    }

    private const string ReselectCellChoice = "attack.reselectCell";

    private void AskPosition(RuleBatchContext rules, AttackCandidate candidate, string? resume = null)
    {
        board.Attack = CurrentAttack with { Candidates = [candidate] };
        var borrowed = candidate.Positions.Any(position => position.Borrowed is not null);
        rules.Ask(seat, AttackCellChoice, resume is not null ? "重新瞄准原目标占的哪格？" : borrowed ? "选哪个目标格和测距方式？" : "瞄准目标占的哪格？",
            candidate.Positions.Select((position, index) =>
                Option(index, (position.Cell is { } cell ? CellLabel.For(cell.X, cell.Y) : "门")
                    + $"，相距{position.Distance}格{position.PositionLabel}") with { Cell = position.Cell })
            .ToArray(), resume is null ? AttackCellChoice : ReselectCellChoice,
            resume is null ? null : JsonSerializer.SerializeToElement(resume));
    }

    private void SelectPosition(RuleBatchContext rules, AttackPosition position)
    {
        if (CurrentAttack.NeedsConfirmation)
        {
            var state = CurrentAttack;
            board.Attack = state with { Position = position };
            var options = new List<ChoiceOptionView> { new("attack", "攻击") };
            if (state.PreviousWeapons is not null || state.PreviousTargets is not null
                || state.Candidates is [{ Positions.Length: > 1 }])
                options.Add(new("back", "重新选择"));
            rules.Ask(seat, "attack.confirm", "确认攻击", options.ToArray(), "attack.confirm");
            return;
        }
        board.Attack = CurrentAttack with { Position = position, Candidates = [], RequestedCell = null };
        if (EffectRuntime.HasAttackTargeting(room))
            EnqueueAttackWindow(rules, RuleTiming.AttackTargeting);
        else
        {
            // 特殊行动已扣行动数，仍要等攻击目标格选定才占用攻击额度。
            ActionEngine.CompleteAttackDeclaration(rules, CurrentAttack.ActionCharge);
            board.Attack = CurrentAttack with { ActionCharge = null };
            if (!OfferAttackRedirect(rules))
                BeginAttackDeclaration(rules);
        }
    }

    private void ConfirmAttack(RuleBatchContext rules, string option)
    {
        var state = CurrentAttack;
        board.Attack = state with { Position = null, Candidates = [], PreviousWeapons = null, PreviousTargets = null };
        if (option == "attack")
        {
            board.Attack = CurrentAttack with { NeedsConfirmation = false };
            SelectPosition(rules, state.Position!);
        }
        else if (state.PreviousWeapons is { } weapons)
            OfferWeapons(rules, weapons);
        else if (state.PreviousTargets is { } targets)
            OfferAttackTargets(rules, targets);
        else
            AskPosition(rules, state.Candidates.Single());
    }

    private void BeginAttackDeclaration(RuleBatchContext rules)
    {
        var canReplace = CurrentAttack.Position?.Target.Kind == "figure"
            && room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.AttackReplaceTarget)) == true;
        EnqueueAttackWindow(rules, canReplace ? RuleTiming.AttackReplaceTarget : RuleTiming.AttackBeforeDeclare);
    }

    private void EnqueueAttackDeclaration(RuleBatchContext rules)
    {
        // 只补测免查视线的宣告格。后续响应可能改变遮挡，续答时沿用宣告时的结果。
        var state = CurrentAttack;
        if (state.Position is { SightWaived: true, Borrowed: null, Cell: { } cell } position
            && board.Figures.Find(figure => figure.Id == state.AttackerId) is { } attacker)
        {
            var geometry = TableGeometry.For(board, room.Package, attacker);
            var los = geometry.HasSight(MeasureTarget.ForFigure(attacker.Id), MeasureTarget.ForFigureCell(position.Target.Id, cell));
            board.Attack = state with { DeclaredLos = los };
        }
        if (CurrentAttack.Position?.Target is { Kind: "token" } target
            && board.Tokens.Find(item => item.Id == target.Id) is { } token)
            RevealObject(token, rules);
        EnqueueAttackWindow(rules, RuleTiming.AttackDeclare);
    }

    private void EnqueueAttackWindow(RuleBatchContext rules, string timing) =>
        EffectRuntime.Enqueue(rules, timing, CurrentAttack.Id, AttackWindow());

    private EffectWindow AttackWindow()
    {
        var state = CurrentAttack;
        var position = state.Position!;
        var attacker = board.Figures.Find(figure => figure.Id == state.AttackerId);
        var target = position.Target.Kind == "figure"
            ? board.Figures.Find(figure => figure.Id == position.Target.Id)
            : null;
        var targetHasMelee = target is not null && HasAttackType(target, "melee");
        var targetHasRanged = target is not null && HasAttackType(target, "ranged");
        var values = EffectRuntime.Fields(
            ("attack.target", position.Target.Id), ("attack.targetKind", position.Target.Kind),
            ("attack.targetCell", position.Cell), ("attack.distance", position.Distance),
            ("attack.weaponType", attacker is null ? null : CurrentAttackDefinition(attacker).Type),
            ("attack.sourceEffect", state.SourceEffectId),
            ("attack.printedWeaponType", state.Weapon?.Profile.Attack.Type),
            ("attack.unitAttackType", attacker is null ? null : UnitAttackType(attacker)),
            ("attack.weapon.traits", state.Weapon?.Profile.Traits),
            ("attack.weapon.baseReach", state.Weapon?.BaseMeleeReach),
            ("attack.unarmed", state.AttackOverride?.Unarmed == true),
            ("attack.weaponCardId", state.Weapon?.CardId),
            ("attack.weaponOwnedCardId", state.Weapon?.OwnedCardId),
            ("attack.targetHasMelee", targetHasMelee), ("attack.targetHasRanged", targetHasRanged), ("attack.seat", state.Seat),
            ("attack.attackerActive", IsAttackerActive()),
            (EffectRuntime.StartingSightRef, EffectRuntime.StartingSight(board, target?.Id, state.AttackerId)),
            ("attack.targetCanSeeAttacker", attacker is not null && target is not null
                ? EffectRuntime.CanFigureSee(room, board, target, attacker) : (bool?)null),
            ("attack.controlled", attacker is not null && ControlsHostileAttacker(attacker)));
        foreach (var payment in state.PowerMarkerPayments)
            values[$"attack.powerMarker.{payment.Key}"] = JsonSerializer.SerializeToElement(payment.Value);
        return new(seat, state.AttackerId, AttackId: state.Id, Values: values) { Commands = state.Commands };

        bool IsAttackerActive()
        {
            var active = board.Activation;
            for (var action = board.ActionState; action.IsInsertedAction && action.SuspendedActivation is { } suspended;
                action = suspended.ActionState)
                active = suspended.Activation;
            return active?.FigureId == state.AttackerId;
        }
    }

    private void PrepareDeclaredAttack(RuleBatchContext rules)
    {
        var diceProfile = TakeAttackOutputs(rules, "setAttackDiceChoice", "replaceAttackDiceFromOpenGroup").LastOrDefault();
        if (diceProfile is not null)
        {
            var args = diceProfile.Arguments;
            board.Attack = CurrentAttack with
            {
                DiceChoice = args.GetValueOrDefault("choice").ValueKind == JsonValueKind.Object
                    ? args["choice"].Deserialize<AttackDiceChoice>(Database.Json) : null,
                BaseAttackDice = args.TryGetValue("dice", out var dice) ? dice.Deserialize<string[]>(Database.Json) : null
            };
        }
        if (!FinishIfParticipantLeft(rules, PrepareAttackAfterDefeat))
            OfferObjectDefense(rules);
    }

    private bool FinishIfParticipantLeft(RuleBatchContext rules, string continuation, EffectWindow? window = null)
    {
        var state = CurrentAttack;
        var target = state.Position!.Target;

        // 宣告或改骰效果可能先排入击败替代窗口。等窗口决定棋子是否真的离场。
        if (rules.ShouldWaitForDefeat(state.AttackerId)
            || target.Kind == "figure" && rules.ShouldWaitForDefeat(target.Id))
        {
            rules.EnqueueContinuation(continuation, JsonSerializer.SerializeToElement(
                window ?? new EffectWindow(AttackId: state.Id), Database.Json));
            return true;
        }

        if (!board.Figures.Any(figure => figure.Id == state.AttackerId && IsAttackFigure(figure)))
        {
            EndAttackWithoutDamage(rules, "攻击棋子已离场，攻击结束");
            return true;
        }
        if (target.Kind == "figure" && !board.Figures.Any(figure => figure.Id == target.Id && IsAttackFigure(figure)))
        {
            EndAttackWithoutDamage(rules, "目标棋子已离场，攻击结束");
            return true;
        }
        return false;
    }

    private bool RefreshPosition(RuleBatchContext rules, AttackCandidate candidate, string resume,
        out AttackPosition? updated)
    {
        var position = CurrentAttack.Position!;
        updated = candidate.Positions.FirstOrDefault(option => SameAttackCell(option, position));
        if (candidate.Target.Kind != "figure" || candidate.Positions.Length == 0)
            return true;
        if (updated is null || position.TargetOrigin is not null &&
            (updated.TargetOrigin != position.TargetOrigin || updated.TargetWidth != position.TargetWidth))
        {
            if (candidate.Positions.Length > 1)
            {
                AskPosition(rules, candidate, resume);
                return false;
            }
            updated = candidate.Positions[0];
        }
        return true;
    }

    private void SetAttackPosition(AttackPosition updated)
    {
        var state = CurrentAttack;
        board.Attack = state with { Position = updated, Candidates = [] };
        // 只改本击的测量和目标格，保留已掷骰面、费用和已用的重掷机会。
        if (board.Rolls.Find(item => item.Id == state.Id) is { Measure: { } measure } roll)
        {
            var change = (updated.Borrowed?.Accuracy ?? 0) - (state.Position?.Borrowed?.Accuracy ?? 0);
            UpdateAttackRoll(roll with
            {
                TargetCell = updated.Cell, Measure = measure with { Distance = updated.Distance },
                Modifiers = roll.Modifiers with { Accuracy = checked(roll.Modifiers.Accuracy + change) }
            });
        }
    }

    private void RevalidateInterruptedAttack(RuleBatchContext rules)
    {
        var state = CurrentAttack;
        if (state.Completion is not null)
            return;
        var attacker = board.Figures.Find(figure => figure.Id == state.AttackerId);
        if (attacker is null || !CanBeAttacked(attacker) || FigureConditionHooks.AttackBlocked(room.Package, board, attacker) is not null)
        {
            EndAttackWithoutDamage(rules, "攻击棋子已无法攻击，攻击结束");
            return;
        }

        var position = state.Position!;
        var geometry = TableGeometry.For(board, room.Package, attacker);
        var roll = board.Rolls.Find(item => item.Id == state.Id);
        var instanceId = position.TargetInstanceId ?? roll?.TargetInstanceId;
        AttackPosition? updated = null;
        try
        {
            var candidate = AssessTarget(geometry, attacker, CurrentAttackDefinition(attacker), position.Target,
                figuresOnly: state.AttackOverride?.Unarmed == true, weapon: state.Weapon, sight: state.Sight,
                ignoreRange: state.TargetReplacementIgnoreRange);
            if (!RefreshPosition(rules, candidate, RevalidateAttackContinuation, out updated))
                return;
            if (instanceId is not null && updated?.TargetInstanceId != instanceId)
                updated = null;
        }
        catch (OperationError)
        {
            // 插入的攻击可能已移除物件或棋子。
        }

        if (updated is null)
        {
            EndAttackWithoutDamage(rules, "原目标已无法指定，攻击结束");
            return;
        }

        SetAttackPosition(updated);
    }

    private void EndAttackWithoutDamage(RuleBatchContext rules, string reason)
    {
        var state = CurrentAttack;
        var window = AttackWindow();
        window.Values!["attack.hit"] = JsonSerializer.SerializeToElement(false);
        window.Values["attack.netDamage"] = JsonSerializer.SerializeToElement(0);
        window.Values["attack.blast"] = JsonSerializer.SerializeToElement(0);
        window.Values["attack.damageSuffered"] = JsonSerializer.SerializeToElement(0);
        window.Values["attack.damagedFigures"] = JsonSerializer.SerializeToElement(Array.Empty<string>());
        rules.RemoveAttackHooks(state.Id);
        rules.EffectOutputs.RemoveAll(output => output.AttackId == state.Id || output.TriggerKey == state.Id);
        var roll = board.Rolls.Find(item => item.Id == state.Id);
        var audience = roll?.TargetAudience ?? AttackAudience(state.AttackerId, state.Position!.Target);
        if (roll is not null)
        {
            var tally = roll.Tally ?? WithTally(roll).Tally!;
            UpdateAttackRoll(roll with
            {
                Applied = true, Seed = Convert.ToHexStringLower(state.Seed), DamageSuffered = 0,
                Tally = tally with { Hit = false, NetDamage = 0 }, AttackDetails = [.. roll.AttackDetails ?? [], reason]
            });
        }
        rules.Log(RuleTiming.AttackAfter, reason, audience);
        FinishAttackWindow(rules, state.Id, window, audience);
    }

    private void PrepareAttackDice(RuleBatchContext rules)
    {
        var state = CurrentAttack;
        var attacker = RequireAttacker(state.AttackerId, continuingAttack: true);
        if (CurrentAttackDefinition(attacker).DiceChoice is { } choice && state.ChosenDice.Length < choice.Count)
        {
            OfferAttackDie(rules, choice);
            return;
        }
        EnqueueAttackWindow(rules, RuleTiming.AttackDicePool);
    }

    private void RollAttack(RuleBatchContext rules)
    {
        if (FinishIfParticipantLeft(rules, RollAttackAfterDefeat))
            return;
        var state = CurrentAttack;
        var attacker = RequireAttacker(state.AttackerId, continuingAttack: true);
        var attack = CurrentAttackDefinition(attacker);
        var position = state.Position!;
        var target = position.Target;
        var geometry = TableGeometry.For(board, room.Package, attacker);
        var assessed = AssessTarget(geometry, attacker, attack, target, weapon: state.Weapon, sight: state.Sight,
            ignoreRange: state.TargetReplacementIgnoreRange);
        if (!RefreshPosition(rules, assessed, RollAttackAfterDefeat, out var currentPosition))
            return;
        if (currentPosition is null)
        {
            EndAttackWithoutDamage(rules, assessed.Reason ?? "打不到所选格，换一个瞄准格");
            return;
        }
        var defender = target.Kind == "figure" ? board.Figures.Single(figure => figure.Id == target.Id) : null;
        var defense = AttackResultModifier(rules, defender?.Id, ConditionRollRole.Defense);
        // 待选可能跨请求。保留骰池效果，恢复时按相同顺序重建候选。
        var dicePoolOutputs = rules.EffectOutputs.Where(output => MatchesAttackOutput(output, DicePoolOutputs)).ToArray();
        var trace = new DicePoolTrace();
        var (attackDice, defenseDice, fixedBlock, offense) =
            AttackDicePools(rules, attacker, attack, defender, target, dicePoolOutputs, trace);
        if (state.RemoveAttackDie && attackDice.Count > 0)
        {
            if (state.RemovedAttackDieIndex is not { } index)
            {
                OfferAttackDieRemoval(rules, attackDice);
                return;
            }
            trace.RemovedAttack.Add(new(attackDice[index], state.ExtraLabel));
            trace.Sources.RemoveAt(index);
            attackDice.RemoveAt(index);
        }
        rules.EffectOutputs.RemoveAll(dicePoolOutputs.Contains);
        var diceCount = attackDice.Count + defenseDice.Count;
        if (diceCount > 0 || !(state.RemoveAttackDie || state.ClearDefenseDice))
            CheckDiceCount(diceCount);
        var extraSurges = TakeAddedSurges(rules);
        var baseSurges = state.EffectSurges ?? state.AttackOverride?.Surges
            ?? (state.Weapon is { } weapon ? weapon.Profile.Surges ?? []
                : state.AttackOverride?.Unarmed == true ? [] : SkirmishAttachments.UnitSurges(room, board, attacker));
        var companionSurges = !ControlsHostileAttacker(attacker) && CompanionSurgeProvider(board, attacker) is { } provider
            ? SkirmishAttachments.UnitSurges(room, board, provider) : [];
        SurgeDef[] surges = [.. baseSurges, .. companionSurges, .. (state.AddedSurges ?? []),
            .. extraSurges];
        var seed = rules.PreviewAttack is null ? ReplayRandom.RollSeed() : new byte[32];
        var dice = attackDice.Select((id, index) => CastAttackDie(id, "attack", seed, index))
            .Concat(defenseDice.Select((id, index) => CastAttackDie(id, "defense", seed, attackDice.Count + index))).ToArray();
        var accuracy = checked(defense.Accuracy + (currentPosition.Borrowed?.Accuracy ?? 0)
            + (state.EffectModifiers?.Accuracy ?? 0)
            + EffectRuntime.AdjustStat(board, attacker.Id, "accuracy", 0));
        var modifiers = new RollModifiers(state.EffectModifiers?.Damage ?? 0, offense.Modifier.Surge, accuracy, fixedBlock, defense.Evade,
            state.EffectModifiers?.Pierce ?? 0, 0, []);
        var audience = AttackAudience(attacker.Id, target);
        var attackLabel = state.Weapon is { } used ? $"用「{used.Label}」攻击" : AttackLabel(attacker);
        var label = $"{GroupDisplay.InSentence(room, board, attacker)} {attackLabel} {assessed.Label}{currentPosition.PositionLabel}";
        var roll = new RollView(state.Id, state.Seq, seat, "attack", label, attacker.Id, defender?.Id,
            new(currentPosition.Distance, state.DeclaredLos, attack.Type == "ranged"), dice, modifiers, null, false)
        {
            RequiredAccuracy = attack.Type == "ranged" ? state.FixedAccuracy : null,
            Automatic = true, Target = target, TargetCell = currentPosition.Cell, TargetAudience = audience,
            TargetLabel = assessed.Label, TargetMultiCell = TargetOccupiesMultipleCells(target),
            WeaponCardId = state.Weapon?.CardId,
            TargetInstanceId = target.Kind == "door" ? board.DoorObjects[target.Id].InstanceId : null
        };
        board.Attack = state with
        {
            DieSources = trace.Sources.Select((label, i) => label is null ? null : new DieSource(i, label)).OfType<DieSource>().ToArray(),
            // 选定目标后才能给追加攻击的初始修正命名。后续修正没有公开来源时保留空值。
            StepModifiers = state.StepModifiers.Select(b => b with { Source = b.Source ?? state.ExtraLabel ?? "追加攻击" }).ToArray(),
            ResultSources = ResultSources(attacker.Id, defender?.Id, currentPosition, fixedBlock),
            Position = currentPosition, Seed = seed, Rerolls = attack.Rerolls,
            // 攻击者停用自身能力时，仅保留这次攻击明确授予的电。
            Surges = state.SuppressAttackerAbilities ? state.AddedSurges ?? []
                : FigureDamage.IsHero(room, board, attacker) ? [.. surges, HeroStrainRecovery] : surges,
            AttackConditions = offense
        };
        var steps = DescribeAttack(roll) with
        {
            RemovedAttackDice = trace.RemovedAttack.Count == 0 ? null : [.. trace.RemovedAttack],
            RemovedDefenseDice = trace.RemovedDefense.Count == 0 ? null : [.. trace.RemovedDefense]
        };
        roll = roll with { Steps = steps };
        RecordAttackRoll(roll, rules);
        rules.Log(RuleTiming.AttackRoll, $"{label}，攻击骰 {DiceText(dice.Where(die => die.Pool == "attack").ToArray(), showResult: true)}，"
            + $"防御骰 {DiceText(dice.Where(die => die.Pool == "defense").ToArray(), showResult: true)}", audience, rollId: roll.Id,
            summary: trace.Changes.Count == 0 ? null : string.Join("，", trace.Changes));
        EnqueueAttackWindow(rules, RuleTiming.AttackRoll);
    }

    internal RollDie CastAttackDie(string id, string pool, byte[] seed, int draw)
    {
        // 旧待选、固定回放和试算仍沿用原来的骰卡种子。
        if (seed.Length == 0)
            return CastDie(id, pool);

        Span<byte> counter = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(counter, draw);
        var hash = HMACSHA256.HashData(seed, counter);
        var face = BinaryPrimitives.ReadUInt64LittleEndian(hash) % (ulong)Definition(id).Faces.Length;
        return new(id, pool, (int)face);
    }

    private static ChoiceOptionView Option(int index, string label) => new(index.ToString(CultureInfo.InvariantCulture), label);
    private static int ChoiceIndex(string option) => int.Parse(option, CultureInfo.InvariantCulture);
}
