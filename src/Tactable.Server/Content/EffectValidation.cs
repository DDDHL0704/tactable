using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using static Tactable.Server.Content.PackageValidation;

namespace Tactable.Server.Content;

internal sealed partial class EffectValidation
{
    private static readonly HashSet<string> TargetKinds = [
        "self", "ally", "enemy", "attacker", "target", "adjacent", "range", "region", "tag", "random", "playerChoice", "context", "all"];
    private static readonly HashSet<string> Relations = ["self", "ally", "enemy", "any"];

    private readonly IReadOnlyDictionary<string, DieDef> dice;
    private readonly HashSet<string> defenseDice;
    private readonly HashSet<string> conditions;
    private readonly Dictionary<string, Storybook> storybooks;
    private readonly Dictionary<string, CardDef> cards;
    private readonly HashSet<string> tokenIds;
    private readonly UnitDef[] units;
    private readonly EffectDef[] effects;
    private readonly HashSet<string> effectIds;

    private EffectValidation(PackageDef package, IReadOnlyDictionary<string, DieDef> dice)
    {
        this.dice = dice;
        defenseDice = package.Dice.Where(die => die.Pool == "defense").Select(die => die.Id).ToHashSet(StringComparer.Ordinal);
        effects = package.Effects ?? [];
        cards = package.Cards.ToDictionary(card => card.Id, StringComparer.Ordinal);
        tokenIds = package.Tokens.Select(token => token.Id).ToHashSet(StringComparer.Ordinal);
        units = package.Units;
        effectIds = effects.Select(effect => effect.Id).ToHashSet(StringComparer.Ordinal);
        storybooks = package.Storybooks.ToDictionary(book => book.Id, StringComparer.Ordinal);
        tokenPools = package.Scenarios.SelectMany(scenario => scenario.TokenPools ?? []).ToLookup(pool => pool.Id, pool => pool.DefIds);
        missionRegions = package.Scenarios.SelectMany(scenario => scenario.Regions ?? []).Select(region => region.Id).ToHashSet(StringComparer.Ordinal);
        conditions = package.Conditions.Select(condition => condition.Id).ToHashSet(StringComparer.Ordinal);
    }

    internal static void Validate(PackageDef package, IReadOnlyDictionary<string, DieDef> dice)
    {
        if (package.Effects is null)
            return;

        var sources = new Dictionary<(string Kind, string Ref), string?>(
            package.Units.Select(unit => KeyValuePair.Create<(string, string), string?>(
                ("unit", unit.Id), unit.NameZh ?? unit.Name))
            .Concat(package.Cards.Select(card => KeyValuePair.Create<(string, string), string?>(
                ("card", card.Id), card.NameZh ?? card.Name))));
        foreach (var condition in package.Conditions)
            sources.TryAdd(("condition", condition.Id), null);
        foreach (var scenario in package.Scenarios)
            sources.TryAdd(("scenario", scenario.Id), null);
        foreach (var book in package.Storybooks)
        {
            sources.TryAdd(("storybook", book.Id), null);
            foreach (var mission in book.Missions ?? [])
                sources.TryAdd(("mission", mission.Id), null);
        }

        var validator = new EffectValidation(package, dice);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var positions = new EffectPositions();
        foreach (var effect in package.Effects)
        {
            var source = effect?.Source;
            var found = sources.TryGetValue((source?.Kind ?? "", source?.Ref ?? ""), out var name);
            var label = positions.Next(source?.Kind, source?.Ref, name);
            Require(effect is not null, $"{label}必须是对象");
            if (effect is null)
                continue;
            Require(Text(effect.Id) && ids.Add(effect.Id), $"{label}的编号不能为空或重复");
            Require(found, $"{label}的来源引用无效");
            validator.ValidateEffect(effect, label);
            ValidateMissionRegions(package, effect, label);
        }
    }

    private void ValidateEffect(EffectDef effect, string label)
    {
        Require(effect.SchemaVersion == 1, $"{label}的 schemaVersion 必须是 1");
        Require(effect.Mode is "passive" or "triggered" or "activated" or "replacement" or "script",
            $"{label}的 mode 无效");
        Require(effect.Fallback is null or "choice" or "manual", $"{label}的 fallback 无效");

        var manual = effect.Fallback == "manual";
        Require(effect.Source.Face is null || effect.Source is { Kind: "unit", Face: "healthy" or "wounded" },
            $"{label}的 source.face 只用于单位来源，可填 healthy 或 wounded");
        Require(effect.Source.GroupAttachment is null
            || effect.Source.Kind == "card" && effect.Source.GroupAttachment is "available" or "attached",
            $"{label}的 source.groupAttachment 只用于卡牌来源，可填 available 或 attached");
        Require(effect.Source.GroupAttachmentSeat is null
            || effect.Source.GroupAttachment == "available" && effect.Source.GroupAttachmentSeat == "source",
            $"{label}的 source.groupAttachmentSeat 只用于 available 附属牌来源，可填 source");
        if (effect.Source.GroupAttachment == "available")
        {
            var duringActivation = effect.Mode == "activated"
                && effect.Timing is [RuleTiming.EffectActivate] && effect.Source.GroupAttachmentSeat is null
                && cards.TryGetValue(effect.Source.Ref, out var attachment) && attachment.Preparation?.AgendaKind == "secret"
                && effect.Operations?.FirstOrDefault()?.Type == "attachToGroup";
            var duringDeployment = effect.Mode == "triggered"
                && OnlyAt(effect.Timing ?? [], RuleTiming.DeployCost, RuleTiming.DeployAfter);
            var afterDefeat = effect.Mode == "triggered" && effect.Timing is [RuleTiming.FigureDefeated]
                && effect.Source.GroupAttachmentSeat == "source"
                && cards.TryGetValue(effect.Source.Ref, out var reserve) && reserve.Preparation?.AgendaKind == "secret"
                && effect.Operations is [{ Type: "attachToGroup" }];
            Require(effect.Cost is null && effect.Choices is null && effect.Fallback is null
                && (duringActivation || duringDeployment || afterDefeat),
                $"{label}的 available 需要无费用的部署触发效果、击败后附属或秘密议程主动附属");
        }
        if (effect.Operations is [{ Type: "reinforceAdjacent" } reinforcement, ..])
        {
            var reinforcementCard = cards.GetValueOrDefault(effect.Source.Ref);
            var shuffle = reinforcement.Arguments?.ContainsKey("shuffleSource") == true;
            var capped = reinforcement.Arguments?.ContainsKey("maxReinforceCost") == true;
            Require(reinforcementCard?.CommandWindow == RuleTiming.RoundStart ? capped && !shuffle
                : shuffle && !capped && effect.Source == new EffectSource("card", effect.Source.Ref)
                    && reinforcementCard is { CommandUser.DuringActivation: true, CommandAttachToUserGroup: false }
                    && effect is { Mode: "triggered", Timing: [RuleTiming.CommandCardPlay], Fallback: null }
                    && effect.Cost == new CostSpec("action", 1),
                $"{label}的相邻增援在轮初须限定增援费用，激活中须由使用者花一次行动并洗回来源牌");
        }
        if (effect.Operations is [{ Type: "attachCommandToEnemyGroup" or "borrowCommand" or "searchCommandByFigureName" }])
            Require(effect.Source == new EffectSource("card", effect.Source.Ref)
                && cards.GetValueOrDefault(effect.Source.Ref) is { Deck: "command", CommandUser: not null,
                    CommandWindow: null, CommandAttachToUserGroup: false, CommandStayInPlay: false }
                && effect is { Mode: "triggered", Timing: [RuleTiming.CommandCardPlay], Fallback: null }
                && effect.Cost == new CostSpec("action", 1),
                $"{label}的敌方组附属、借牌或按名称检索需要指定使用者的指令牌，打出时消耗一次行动");
        if (effect.Completion?.TargetRef == "exchange.payment")
            Require(effect.Operations is [{ Type: "exchangeCommandDiscards" }],
                $"{label}仅能从单次双方弃牌操作导出支付实例");
        if (effect.Operations is [{ Type: "returnExchangePayment" }, ..])
            Require(effect.Source.CommandResponse == "exchange", $"{label}的收回支付牌需要双方弃牌响应");
        if (effect.Operations is [{ Type: "allowRepeatSpecialAction" }])
            Require(effect.Source.CommandResponse == "active", $"{label}的重复特殊行动需要激活开始响应");
        if (effect.Operations is [{ Type: "exchangeGroupReadiness" }])
            Require(effect.Source.CommandResponse == "groupEnd",
                $"{label}的 exchangeGroupReadiness 需要整组激活结束响应");
        if (effect.Operations is [{ Type: "payOpponentScore" }, ..])
            Require(effect.Source.CommandResponse == "defender", $"{label}的计分支付需要防守方响应");
        if (effect.Operations is [{ Type: "reduceDefeatPoints" }])
            Require(effect.Source.CommandResponse == "nonUniqueGroupDefeated",
                $"{label}的 reduceDefeatPoints 需要非唯一组全灭响应");
        if (effect.Timing?.Contains(RuleTiming.AttackBeforeModifiers) == true)
            Require(effect.Source.CommandResponse == "defender" && effect.Operations is [{ Type: "move" }],
                $"{label}的修正前窗口限防守方指令牌的单次移动");
        if (effect.Timing?.Contains(RuleTiming.FigureBeforeLeaveSpace) == true)
            Require(effect.Source.CommandResponse == "support", $"{label}的离格前窗口仅用于支援响应");
        if (effect.Source.CommandResponse is { } role)
        {
            var groupLoss = role == "nonUniqueGroupDefeated";
            Require(effect.Source == new EffectSource("card", effect.Source.Ref) { CommandResponse = role }
                && cards.TryGetValue(effect.Source.Ref, out var command)
                && command is { Deck: "command", CommandWindow: null }
                && (effect.Mode == "triggered" || effect.Mode == "replacement" && effect.Timing is [RuleTiming.FigureBeforeDefeat]
                    && effect.Operations is [{ Type: "replaceDefeat" }])
                && effect.Cost is null && effect.Fallback is null && effect.OrderBy is null
                && (groupLoss
                    ? command is { CommandUser: null, CommandCancel: null } && effect.Timing is [RuleTiming.FigureDefeated]
                        && effect.Operations is [{ Type: "reduceDefeatPoints" }]
                    : role == "groupEnd"
                    ? command is { CommandUser: null, CommandCancel: null } && effect.Timing is [RuleTiming.ActivationGroupEnd]
                        && effect.Choices is null && effect.Operations is [{ Type: "insertGroupActivation" or "exchangeGroupReadiness" }]
                    : role == "afterSpecial"
                    ? command.CommandUser is { DuringActivation: true } && effect.Timing is [RuleTiming.SpecialAfter]
                    : role == "effectUser"
                    ? command.CommandUser is not null && effect.Timing is [RuleTiming.EffectAfter]
                    : role == "exchange"
                    ? command.CommandUser is not null && effect.Timing is [RuleTiming.EffectAfter]
                        && effect.Choices is null && effect.Operations is [{ Type: "returnExchangePayment" }, ..]
                    : role == "mover"
                    ? command.CommandUser is { Massive: true } && effect.Timing is [RuleTiming.FigureBeforeDisplacement]
                    : role == "ending"
                    ? command.CommandUser is { DuringActivation: false } && effect.Timing is [RuleTiming.ActivationEnd]
                    : role == "active"
                    ? command.CommandUser is not null && effect.Timing is [RuleTiming.ActivationStart]
                    : role == "support" && effect.Timing is [RuleTiming.ActivationStart]
                    ? command.CommandUser is { DuringActivation: false } && effect.Choices is null
                    : role is "attacker" or "defender" or "support" && command.CommandUser is not null
                        && (effect.Timing is [RuleTiming.AttackDeclare or RuleTiming.AttackDicePool or RuleTiming.AttackRoll
                            or RuleTiming.AttackBeforeModifiers or RuleTiming.AttackBeforeSurges or RuleTiming.DefenseResolve or RuleTiming.AttackResolve or RuleTiming.AttackAfter]
                            || role == "support" && effect.Timing is [RuleTiming.DiceRoll or RuleTiming.TestRoll
                                or RuleTiming.DiceReroll or RuleTiming.FigureEnterSpace or RuleTiming.AttackReplaceTarget
                                or RuleTiming.FigureBeforeLeaveSpace or RuleTiming.FigureBeforeDefeat
                                or RuleTiming.ActivationEnd or RuleTiming.ActivationGroupEnd or RuleTiming.FigureDefeated or RuleTiming.FigureDamageSuffered])),
                $"{label}的 commandResponse 需要匹配的使用者、响应时点和操作");
            Require(effect.Timing is [var responseTiming] && effects.Count(e => e?.Source?.CommandResponse is not null
                && e.Source.Ref == effect.Source.Ref && e.Timing is [var timing] && (timing == responseTiming
                    || RuleTiming.IsAttackWindow(timing) && RuleTiming.IsAttackWindow(responseTiming))
                && !((role, e.Source.CommandResponse) is ("attacker", "defender") or ("defender", "attacker")
                    && timing == responseTiming)) == 1,
                $"{label}的指令牌在激活开始、整组激活结束、攻防、检定、效果掷骰、重掷、击败前、全组击败、双方弃牌后、推离前、离格前和进入格窗口各限一个自动响应，同一时点可分别配置攻守响应");
        }
        if (effect.Timing?.Contains(RuleTiming.DiceReroll) == true)
            Require(effect.Source.CommandResponse == "support" && effect.Operations is
                [{ Type: "removeRerolledResult" or "chooseReplacementFace" }],
                $"{label}的重掷后响应需要 support 和单一移除结果或换骰改面操作");
        if (effect.Source.CommandAction)
            Require(effect.Source == new EffectSource("card", effect.Source.Ref) { CommandAction = true }
                && effect is { Mode: "triggered", Timing: [RuleTiming.CommandCardPlay], Fallback: null,
                    Cost: { Type: "action", Amount: > 0 } }
                && cards.GetValueOrDefault(effect.Source.Ref) is { Deck: "command", CommandUser: not null, CommandWindow: null }
                && effects.Any(e => e?.Source?.Ref == effect.Source.Ref && e.Source.CommandResponse is not null),
                $"{label}的 commandAction 需要可响应的指令牌和打出时支付的行动费用");
        if (effect.Source.CommandRedrawOnDefeat is { } tags)
            Require(ValidStrings(tags) && effect.Source == new EffectSource("card", effect.Source.Ref) { CommandRedrawOnDefeat = tags }
                && cards.GetValueOrDefault(effect.Source.Ref) is { Deck: "command" }
                && effect is { Mode: "triggered", Timing: [RuleTiming.FigureDefeated], Fallback: null,
                    Cost: null, Choices: null, Operations: [{ Type: "redrawSourceCommand" }] },
                $"{label}的 commandRedrawOnDefeat 需要友方特性列表和击败时抽回自身的指令牌效果");
        if (effect.Source.CommandDiscardFor is { } tag)
            Require(Text(tag) && effect.Source == new EffectSource("card", effect.Source.Ref) { CommandDiscardFor = tag }
                && cards.GetValueOrDefault(effect.Source.Ref) is { Deck: "command" }
                && effect is { Mode: "activated", Timing: [RuleTiming.AttackSurgeResolve], Fallback: null,
                    Cost: { Type: "surge", Amount: > 0 }, Operations: [{ Type: "redrawSourceCommand" }] },
                $"{label}的 commandDiscardFor 需要特性名、指令牌和花涌动抽回自身的效果");
        if (effect.Source.CommandThisRound)
            Require(effect.Source == new EffectSource("card", effect.Source.Ref) { CommandThisRound = true }
                && cards.TryGetValue(effect.Source.Ref, out var roundCard)
                && roundCard is { Deck: "command", CommandWindow: RuleTiming.RoundStart, CommandCancelNext: false }
                && effect.Mode == "triggered" && effect.Timing is [RuleTiming.AttackRoll or RuleTiming.RoundEnd]
                && effect.Cost is null && effect.Fallback is null && effect.OrderBy is null,
                $"{label}的 commandThisRound 需要轮初指令牌和无费用的 attack.roll 或 round.end 触发效果");
        if (effect.Source.CommandFollowUp)
        {
            Require(effect.Source == new EffectSource("card", effect.Source.Ref) { CommandFollowUp = true }
                && effect.Mode == "triggered" && effect.Timing is [RuleTiming.AttackAfter or RuleTiming.AttackDicePool]
                && effect.Cost is null && effect.Fallback is null && effect.OrderBy is null
                && effects.Any(e => e?.Source?.CommandResponse is not null && e.Source.Ref == effect.Source.Ref
                    && (effect.Timing is [RuleTiming.AttackDicePool]
                        ? e.Timing is [RuleTiming.AttackDeclare]
                        : e.Timing is [var earlier] && RuleTiming.IsAttackWindow(earlier) && earlier != RuleTiming.AttackAfter)),
                $"{label}的 commandFollowUp 需要同牌的前序攻防响应和无费用的 attack.dicePool 或 attack.after 触发效果");
        }
        if (effect.Source.SecretAgenda)
            Require(effect.Source.Kind == "card" && effect.Source.GroupAttachment is null
                && (effect.Mode == "triggered" && !(effect.Timing ?? []).Contains(RuleTiming.CampaignSettle)
                    || effect.Mode == "activated" && effect.Cost is null
                        && OnlyAt(effect.Timing ?? [], RuleTiming.EffectActivate))
                && effect.Fallback is null
                && (effect.Cost is null or { Type: "influence", Marker: null, Actions: null, Strain: null, Damage: null }
                    or { Type: ModePreset.Threat, Amount: > 0, Marker: null, Actions: null, Strain: null, Damage: null, Resource: null })
                && cards.TryGetValue(effect.Source.Ref, out var agenda) && agenda.Preparation?.AgendaKind == "secret",
                $"{label}的 secretAgenda 需要秘密议程和可选的影响力或威胁费用，无费用的主动模式仅用于 effect.activate");
        else if (effect.Cost?.Type == "influence")
            Require(effect.Source.Kind == "card" && cards.TryGetValue(effect.Source.Ref, out var payer)
                && payer.Preparation?.AgendaKind == "ongoing" && effect.Cost.Amount > 0,
                $"{label}的影响力费用需要秘密议程或持续议程，数额为正整数");
        if (effect.Source.AttackScope is { } attackScope)
        {
            Require(effect.Source.Kind is "unit" or "condition" or "card",
                $"{label}的 source.attackScope 只用于单位、状态或卡牌来源");
            ValidateTarget(attackScope, $"{label}的 source.attackScope");
        }
        if (effect.Source.AttackScopes is { } attackScopes)
        {
            Require(effect.Source.Kind is "unit" or "condition" or "card",
                $"{label}的 source.attackScopes 只用于单位、状态或卡牌来源");
            Require(effect.Source.AttackScope is null && attackScopes.Length is > 0 and <= 32
                && attackScopes.All(candidate => candidate is not null),
                $"{label}的 source.attackScopes 需要填写 1 到 32 项，且不能与 source.attackScope 同时填写");
            for (var index = 0; index < attackScopes.Length; index++)
                if (attackScopes[index] is { } scopedTarget)
                    ValidateTarget(scopedTarget, $"{label}的 source.attackScopes[{index}]");
        }
        if (effect.Source.WeaponScope is not null)
            Require(effect.Source is { Kind: "card", WeaponScope: "holderAttack" or "holderDefense", GroupAttachment: null, SecretAgenda: false }
                && cards.TryGetValue(effect.Source.Ref, out var weaponCard)
                && (weaponCard.Weapon is not null || effect.Source.WeaponScope == "holderAttack" && weaponCard.Modification is not null)
                && effect.Timing is { Length: > 0 } && effect.Timing.All(RuleTiming.IsAttackWindow),
                $"{label}的 source.weaponScope 用于武器牌的攻击时点，武器改装只可填 holderAttack");
        if (effect.Source.TestScope is { } testScope)
        {
            Require(effect.Source.Kind is "unit" or "condition" or "card",
                $"{label}的 source.testScope 只用于单位、状态或卡牌来源");
            Require((effect.Timing ?? []).Any(timing => timing is RuleTiming.TestBeforeRoll or RuleTiming.TestRoll or RuleTiming.TestResolve),
                $"{label}的 source.testScope 只用于检定时点");
            ValidateTarget(testScope, $"{label}的 source.testScope");
        }
        if (effect.Source.RollScope is { } rollScope)
        {
            Require(effect.Source.Kind is "unit" or "condition" or "card",
                $"{label}的 source.rollScope 只用于单位、状态或卡牌来源");
            Require((effect.Timing ?? []).Contains(RuleTiming.DiceRoll),
                $"{label}的 source.rollScope 需要 dice.roll 时点");
            ValidateTarget(rollScope, $"{label}的 source.rollScope");
        }
        if (effect.Source.GrantTo is { } grant)
        {
            Require(effect.Source is { Kind: "card", SecretAgenda: false }
                && (effect.Source.GroupAttachment is null or "attached") && !manual
                && (effect.Source.GroupAttachment == "attached"
                    || effect.Mode == "activated" && (OnlyAt(effect.Timing ?? [], RuleTiming.EffectActivate)
                        || (OnlyAt(effect.Timing ?? [], RuleTiming.AttackDicePool)
                            || OnlyAt(effect.Timing ?? [], RuleTiming.ActivationStart)) && effect.Cost?.Type != "surge")
                    || effect.Mode == "passive" && OnlyAt(effect.Timing ?? [], RuleTiming.ConditionApplyCheck)
                    || effect.Mode == "triggered" && OnlyAt(effect.Timing ?? [], RuleTiming.MoveAction)),
                $"{label}的 source.grantTo 只用于场上牌授予能力，或附属牌按目标棋子提供效果");
            ValidateTarget(grant, $"{label}的 source.grantTo");
        }
        if (effect.Source.DuringAnyActivation)
            Require(effect.Source is { Kind: "card", GrantTo: null, GroupAttachment: null, SecretAgenda: false, WeaponScope: null }
                && !manual && effect.Mode == "activated" && effect.Timing is [RuleTiming.EffectActivate]
                && effect.Cost == new CostSpec { ExhaustForTask = true },
                $"{label}的 source.duringAnyActivation 只用于持牌方耗尽至任务结束的主动效果");
        if (effect.Source.GrantToAnySeat)
            Require(effect.Source is { Kind: "card", GrantTo: not null, GroupAttachment: null }
                && effect.Mode == "activated" && effect.Timing is [RuleTiming.EffectActivate],
                $"{label}的 source.grantToAnySeat 只用于场上牌以 grantTo 授予激活期间的主动效果");
        if (effect.SpecialAction)
            Require(effect.Source.ActivationActor && (effect.Cost is { Type: "action", Amount: > 0 } or { Actions: > 0 }),
                $"{label}的 specialAction 需要任务授予当前棋子且消耗行动");
        if (effect.Source.ActivationActor)
            Require(effect.Source.Kind is "scenario" or "mission" or "storybook"
                && effect.Mode == "activated" && effect.Timing is [RuleTiming.EffectActivate] && !manual,
                $"{label}的 source.activationActor 只用于场景、任务或故事书在 effect.activate 的自动主动效果");
        if (effect.Source.RoundGrant || effect.Source.ActivationGrant)
        {
            var grantSource = effect.Source.ActivationGrant ? "activationGrant" : "roundGrant";
            Require(effect.Source.RoundGrant != effect.Source.ActivationGrant
                && (effect.Source.GrantTo is not null) == effect.Source.RoundGrant
                && effect.Source is { Kind: "card", GrantToAnySeat: false,
                    GroupAttachment: null, SecretAgenda: false, WeaponScope: null }
                && cards.TryGetValue(effect.Source.Ref, out var grantCard) && grantCard.Preparation?.AgendaKind == "secret"
                && effect is { Mode: "activated", Timing: [RuleTiming.EffectActivate], Fallback: null }
                && effect.Cost is { Type: "action", Amount: > 0, Exhaust: false, ExhaustForTask: false }
                && effect.Cost.Marker?.Card is null,
                $"{label}的 source.{grantSource} 需要秘密议程授予花费行动的主动效果，费用不能依赖来源牌");
        }
        Require(effect.FallbackReason is null || manual && Text(effect.FallbackReason),
            $"{label}的 fallbackReason 只用于人工兜底且不能为空");
        Require(effect.Timing is { } timings && (manual || timings.Length > 0), $"{label}缺少 timing 时点");
        foreach (var timing in effect.Timing ?? [])
            Require(RuleTiming.IsKnown(timing), $"{label}的时点「{timing}」无效");
        Require(effect.Cost?.Repeatable != true || effect.Timing is [RuleTiming.AttackSurgeAfter],
            $"{label}的 cost.repeatable 只用于 attack.surgeAfter");
        if ((effect.Timing ?? []).Contains(RuleTiming.AttackSurgeAfter))
            Require(!manual && OnlyAt(effect.Timing!, RuleTiming.AttackSurgeAfter)
                && effect.Mode == "activated" && effect.Cost is { Type: "surge", Amount: > 0, Actions: null },
                $"{label}的 attack.surgeAfter 只用于仅花费涌动的主动效果，须单独设置该时点");
        Require(effect.Operations is not null, $"{label}缺少 operations 操作");
        Require(effect.Visibility is null || Visibility(effect.Visibility), $"{label}的 visibility 无效");
        Require(effect.Completion is null || !manual
            && (effect.Completion.TargetRef is null || Text(effect.Completion.TargetRef)),
            $"{label}的 completion 需要自动效果和有效的 targetRef");
        Require(effect.Limits is null or { PerRound: null or > 0, PerActivation: null or > 0, PerTask: null or > 0 },
            $"{label}的 limits 次数必须大于 0");
        if (effect.Limits is { PerRoundPerGroup: { } groupRoundLimit })
            Require(groupRoundLimit > 0 && (effect.Source.Kind == "unit" || effect.Source.ActivationActor),
                $"{label}的 perRoundPerGroup 需要单位来源或 activationActor，以及正整数次数");
        if (effect.Limits is { PerRoundByActivationTokens: true } roundLimit)
            Require(roundLimit.PerRound is null && effect.Source.Kind != "mission",
                $"{label}的 perRoundByActivationTokens 需要棋子来源，且不能同时设置 perRound");
        if (effect.Limits is { OncePerAttackChain: true })
            Require(effect.Timing.All(timing => timing is RuleTiming.AttackDeclare or RuleTiming.AttackAfter),
                $"{label}的 oncePerAttackChain 仅用于 attack.declare 或 attack.after");
        if (effect.Cost is { } cost)
        {
            if (cost.ClaimedCrate)
                Require(effect.Source is { Kind: "card", SecretAgenda: false }
                    && effect.Mode is "activated" or "triggered" && !manual && cost.Type != "surge",
                    $"{label}的 cost.claimedCrate 只用于场上补给牌的主动或触发效果");
            if (cost.ActionOptions is { } labels)
                Require(labels.Length >= 2 && ValidStrings(labels) && cost == new CostSpec("action", 1) { ActionOptions = labels }
                    && !manual && effect is { Mode: "triggered", Timing: [RuleTiming.CommandCardPlay], Source.Kind: "card" }
                    && cards.GetValueOrDefault(effect.Source.Ref) is { Deck: "command", CommandUser.DuringActivation: true }
                    && effects.Count(e => e?.Source?.Ref == effect.Source.Ref && e.Source.Kind == "card"
                        && e.Timing?.Contains(RuleTiming.CommandCardPlay) == true) == 1,
                    $"{label}的 cost.actionOptions 需要至少两个不同选项、基础费用 1 行动和激活期间唯一的指令牌打出效果");
            if (cost.MovementPoints is not null || cost.ChooseMovementPoints)
                Require((cost.ChooseMovementPoints ? cost.MovementPoints is null : cost.MovementPoints > 0)
                    && !manual && !effect.Source.SecretAgenda
                    && (effect.Mode == "activated" && effect.Timing is [RuleTiming.EffectActivate] && cost.Type != "surge"
                        || effect.Mode == "triggered" && effect.Timing is [RuleTiming.CommandCardPlay]
                        && effect.Source.Kind == "card" && cost.MovementPoints is { } points
                        && cost == new CostSpec { MovementPoints = points }
                        && cards.GetValueOrDefault(effect.Source.Ref) is { Deck: "command", CommandUser.DuringActivation: true }),
                    $"{label}的 cost.movementPoints 需要正整数，用于激活期间的主动效果或当前激活棋子打出的固定移动点费用指令牌");
            // 公开议程轮初免费部署时，先确认是否使用，跳过则保留整张牌。
            var optionalDeployment = cost == CostSpec.ConfirmOnly
                && effect.Source is { Kind: "card", SecretAgenda: false }
                && cards.GetValueOrDefault(effect.Source.Ref)?.Preparation?.AgendaKind == "ongoing"
                && effect is { Mode: "triggered", Timing: [RuleTiming.RoundStart],
                    Operations: [{ Type: "deployTemporaryUnit" }, ..] };
            Require((optionalDeployment || Text(cost.Type) || cost.Type is null && cost.Amount == 0
                    && (cost.ClaimedCrate || cost.ChooseMovementPoints || cost.MovementPoints > 0 || cost.Strain > 0 || cost.Damage > 0 || cost.Exhaust || cost.ExhaustForTask))
                && cost.Amount >= 0 && cost.Actions is null or > 0 && cost.Strain is null or > 0
                && cost.Damage is null or > 0 && (cost.Damage is null || cost.Strain is null),
                $"{label}的 cost 需要费用类型和非负整数，或填写补给箱、移动点、疲劳、伤害或横置费用。数值附加费用必须大于 0，疲劳和伤害费用只能填一项");
            if (cost.Exhaust || cost.ExhaustForTask)
                Require(!(cost.Exhaust && cost.ExhaustForTask)
                    && effect.Source is { Kind: "card", SecretAgenda: false }
                    && effect.Mode is "activated" or "triggered" && cost.Type != "surge",
                    $"{label}的 cost.exhaust 和 cost.exhaustForTask 二选一，只用于场上牌的主动或触发效果");
            if (cost.CountsAsAttack)
                Require(cost is { Type: "action", Amount: > 0 }
                    && (effect.Mode == "activated" && effect.Timing is [RuleTiming.EffectActivate]
                        || effect.Mode == "triggered" && effect.Timing is [RuleTiming.CommandCardPlay]
                        && effect.Source.Kind == "card" && cards.GetValueOrDefault(effect.Source.Ref) is
                            { Deck: "command", CommandUser: not null, CommandWindow: null }),
                    $"{label}的 countsAsAttack 需要正数行动费用，只用于主动效果或指定使用者的指令牌");
            Require(cost.Marker is null ||
                cost is { Type: "marker", Amount: > 0, Marker: { } marker }
                && MarkerId(marker.Id) && (Text(marker.Figure) && marker.Card is null
                    || Text(marker.Card) && marker.Figure is null),
                $"{label}的标记费用需要标记 ID、正数数量，以及 figure 或 card 引用之一");
            Require(cost.Resource is null || Text(cost.Resource.Id) && cost.Resource.Amount > 0
                && cost.Resource.Target is null or "owner" or "p1" or "p2",
                $"{label}的附加资源费用需要资源 ID、正数数量和有效付款方");
            Require(cost.Type != "surge" || cost.Strain is null && cost.Damage is null && cost.Optional != true,
                $"{label}的涌动费用由购买窗口一次确认，不可再附加疲劳、伤害或另行确认");
        }
        if (effect.Duration is { } duration)
            ValidateDuration(duration, $"{label}的 duration");
        if (effect.Choices is { } choices)
            Require(choices.All(choice => choice is not null && Text(choice.Id) && Text(choice.Prompt)
                && ValidStrings(choice.OptionIds))
                && choices.Select(choice => choice.Id).Distinct(StringComparer.Ordinal).Count() == choices.Length,
                $"{label}的 choices 需要有效且不重复的编号、提示和选项");
        if (effect.Target is { } target)
        {
            ValidateTarget(target, $"{label}的 target");
            Require(target.Kind != "all", $"{label}的 target 要选出目标，kind 不能用 all");
        }
        var effectTimings = effect.Timing ?? [];
        if (effect.Conditions is { } expression)
            ValidateCondition(expression, $"{label}的 conditions", 0,
                allowControlQuery: !effectTimings.Contains(RuleTiming.ControlCheck));

        // 互动限制若反查能否互动，会无限递归。
        Require(!effectTimings.Contains(RuleTiming.InteractCheck)
            || (!UsesCondition(effect.Conditions, "canInteract") && !UsesCondition(effect.Conditions, "hasInteractionCandidate")),
            $"{label}的 interact.check 不能再用 canInteract 或 hasInteractionCandidate 条件");

        var missionSource = effect.Source.Kind is "scenario" or "mission" or "storybook";
        if (effect.OrderBy is not null)
        {
            var validOrder = effect.OrderBy switch
            {
                "mission" => missionSource && effect.Mode == "triggered" && effect.Visibility is null or "all",
                "controller" => effect.Source.Kind is "unit" or "card" or "condition",
                "activePlayer" => effect.Source.Kind is "unit" or "card" or "condition"
                    && effectTimings.All(RuleTiming.IsAttackWindow),
                _ => false
            };
            Require(!manual && effect.Mode is "triggered" or "activated" && effect.Cost?.Type != "surge"
                && !effectTimings.Contains(RuleTiming.EffectActivate) && validOrder,
                $"{label}的 orderBy 不符合效果来源或时点，mission 只用于公开任务触发，activePlayer 只用于攻击中断");
        }
        var agendaKind = effect.Source.Kind == "card" && cards.TryGetValue(effect.Source.Ref, out var card)
            ? card.Preparation?.AgendaKind : null;
        if (effect.RecordDefeatAtMissionEnd)
        {
            var recordsMarkers = effect.Cost is null
                && effect.Operations is { Length: > 0 } operations
                && operations.All(operation => operation is { Type: "changeMarker", Arguments: { } arguments }
                    && arguments.TryGetValue("card", out var sourceCard) && String(sourceCard) == "source.card"
                    && arguments.TryGetValue("markerId", out var marker) && String(marker) != "power");
            var depletesAgenda = agendaKind == "ongoing"
                && effect.Cost is { Type: null, ExhaustForTask: true, Actions: null, Strain: null,
                    Damage: null, Resource: null, Optional: not true };
            var grantsInfluence = effect.Operations is [{ Type: "grantCampaignResource", Arguments: { } grantArguments }]
                && grantArguments.TryGetValue("resource", out var resource) && String(resource) == "influence";
            var adjustsThreat = effect.Operations is [{ Type: "resource", Arguments: { } resourceArguments }]
                && resourceArguments.TryGetValue("resourceId", out var tracker) && String(tracker) == ModePreset.Threat
                && resourceArguments.TryGetValue("target", out var targetSeat) && String(targetSeat) is "owner" or "p1";
            Require(effect.Mode == "triggered" && OnlyAt(effectTimings, RuleTiming.FigureDefeated)
                && effect.Source is { Kind: "card", SecretAgenda: false }
                && effect.Fallback is null && effect.Choices is null or { Length: 0 }
                && (recordsMarkers || RecordsHeroMarkers(effect, label)
                    || depletesAgenda && (grantsInfluence || adjustsThreat)),
                $"{label}的 recordDefeatAtMissionEnd 只用于无费用调整来源牌标记、英雄负伤弃标并在全空时重发，或持续议程耗尽自身并增加影响力或调整威胁的击败响应");
        }
        if (effect.Source.AllowExhausted)
        {
            var notice = manual && effect.Cost is null && !effect.Source.SecretAgenda
                && effect.Source.GroupAttachment != "available";
            var surge = effect.Cost?.Type == "surge"
                && OnlyAt(effectTimings, RuleTiming.AttackSurgeSpend, RuleTiming.AttackSurgeResolve, RuleTiming.AttackSurgeAfter);
            Require(effect.Source.Kind == "card" && (notice || surge || effect.Cost?.ChooseMovementPoints == true),
                $"{label}的 source.allowExhausted 只用于场上牌的无费用手动提醒、付涌动或自选移动点费用效果");
        }
        if (effectTimings.Contains(RuleTiming.VisibilityCheck))
        {
            if (effect.Operations is [{ Type: "ignoreFigureBlockers", Arguments: null or { Count: 0 } }])
            {
                Require(OnlyAt(effectTimings, RuleTiming.VisibilityCheck)
                    && effect.Source is { Kind: "card", SecretAgenda: false, GroupAttachment: null }
                    && effect is { Mode: "passive", Fallback: null, Cost: null, Limits: null, Duration: null,
                        Choices: null, Target: null, Completion: null },
                    $"{label}的 ignoreFigureBlockers 需要场上卡牌的被动视线检查");
                return;
            }
            var figureSource = effect.Source.Kind is "unit" or "condition"
                || effect.Source is { Kind: "card", SecretAgenda: false, GroupAttachment: "attached" };
            Require(OnlyAt(effectTimings, RuleTiming.VisibilityCheck) && figureSource && effect is
                {
                    Mode: "passive", Fallback: null, Cost: null, Limits: null, Duration: null,
                    Choices: null, Target: null, Completion: null,
                    Operations: [{ Type: "blockFigureSight" } op]
                } && (op.Arguments is null or { Count: 0 } || op.Arguments.Count == 1
                    && op.Arguments.TryGetValue("transparent", out var value) && value.ValueKind == JsonValueKind.True), $"{label}的 visibility.check 只接受单位、状态或附属牌来源的单个 blockFigureSight 被动操作");
            return;
        }
        if (effectTimings.Contains(RuleTiming.AttackTargetCheck))
        {
            var sightOperation = effect.Operations is [{ Type: "modifyAttackSight" }];
            var reachOperation = effect.Operations is [{ Type: "extendAttackReach" }];
            var sourceAllowed = effect.Source.Kind is "unit" or "condition"
                || effect.Source is { Kind: "card", SecretAgenda: false, GroupAttachment: null or "attached" }
                && (!sightOperation || (effect.Source.GroupAttachment == "attached"
                        || effect.Source.AttackScope is not null)
                    && effect.Operations[0].Arguments?.ContainsKey("ignoreFigures") == true);
            var operationAllowed = effect.Operations is
                [{ Type: "blockAttackTarget", Arguments: null or { Count: 0 } }]
                || effect.Operations is [{ Type: "attackTargetAdjacentToVisibleSpace" } adjacent]
                    && (adjacent.Arguments is null or { Count: 0 } || adjacent.Arguments.Count == 1
                        && adjacent.Arguments.TryGetValue("includeObjects", out var includeObjects)
                        && includeObjects.ValueKind is JsonValueKind.True or JsonValueKind.False)
                || sightOperation || reachOperation;
            Require(OnlyAt(effectTimings, RuleTiming.AttackTargetCheck) && sourceAllowed && operationAllowed && effect is
                {
                    Mode: "passive", Fallback: null,
                    Cost: null, Limits: null, Duration: null, Choices: null, Target: null
                }, $"{label}的 attack.targetCheck 只接受单位、状态或场上卡牌的被动目标规则");
            if (sightOperation || reachOperation)
                ValidateOperations(effect.Operations!, label, new(effect.Target, manual, false, false,
                    effectTimings, effect.Source.GroupAttachment, null, false), 0);
            return;
        }
        if (effectTimings.Any(timing => timing is RuleTiming.FigureDefeatCheck or RuleTiming.DamageRecoverCheck))
        {
            var operation = effectTimings is [RuleTiming.FigureDefeatCheck] ? "deferDefeatUntilActivation"
                : effectTimings is [RuleTiming.DamageRecoverCheck] ? "blockDamageRecovery" : null;
            Require(operation is not null && effect.Source.Kind == "unit" && effect is
                {
                    Mode: "passive", Fallback: null, Cost: null, Limits: null, Duration: null,
                    Choices: null, Target: null, Completion: null,
                    Operations: [{ Arguments: null or { Count: 0 } }]
                } && effect.Operations[0].Type == operation,
                $"{label}的击败与伤害恢复检查只接受单位来源的单个被动操作");
            return;
        }
        if (effectTimings.Contains(RuleTiming.ConditionApplyCheck))
        {
            Require(OnlyAt(effectTimings, RuleTiming.ConditionApplyCheck)
                && (effect.Source.Kind == "unit"
                    || effect.Source is { Kind: "card", GrantTo: not null, GroupAttachment: null })
                && effect is
                {
                    Mode: "passive", Fallback: null, Cost: null, Limits: null,
                    Duration: null, Choices: null, Target: null,
                    Operations: [{ Type: "blockCondition", Arguments.Count: 1 }]
                }, $"{label}的 condition.applyCheck 只接受单位自身或场上牌授予的单个被动状态限制");
        }
        if (effectTimings.Contains(RuleTiming.InteractCheck))
        {
            Require(OnlyAt(effectTimings, RuleTiming.InteractCheck)
                && effect.Source.Kind is "unit" or "condition" or "scenario"
                && effect is
                {
                    Mode: "passive", Fallback: null, Cost: null, Limits: null,
                    Duration: null, Choices: null, Target: null,
                    Operations: [{ Type: "blockInteraction" or "allowHeroInteraction" }]
                } && (effect.Operations[0].Type == "blockInteraction" || effect.Source.Kind == "unit"), $"{label}的 interact.check 只接受单个被动互动操作，放行操作限单位来源");
        }
        if (effectTimings.Contains(RuleTiming.ControlCheck))
        {
            Require(OnlyAt(effectTimings, RuleTiming.ControlCheck)
                && effect.Source.Kind is "unit" or "condition"
                && effect is
                {
                    Mode: "passive", Fallback: null, Cost: null, Limits: null,
                    Duration: null, Choices: null, Target: null,
                    Operations: [{ Type: "blockControl" }]
                }, $"{label}的 control.check 只接受单位或状态来源的单个被动控制限制");
        }
        if (effectTimings.Contains(RuleTiming.AttackTargeting))
        {
            var attackModifier = effect.Operations is [{ Type: "modifyAttack" }, ..]
                && effect.Operations.Skip(1).All(operation => operation is { Type: "exhaust" or "modifyRoll" });
            var sightModifier = effect.Operations is [{ Type: "modifyAttackSight" }, ..]
                && effect.Operations.Skip(1).All(operation => operation is { Type: "exhaust" or "modifyRoll" });
            var optional = effect.Mode == "activated" && (attackModifier || sightModifier)
                && effect.Cost is null or { Type: null, Strain: > 0, Damage: null, Actions: null, Optional: not true };
            var required = effect is { Mode: "triggered", Cost: null, Operations: [{ Type: "modifyAttack" }] };
            Require(OnlyAt(effectTimings, RuleTiming.AttackTargeting)
                && effect.Source is { Kind: "unit" or "condition" or "card", SecretAgenda: false, GroupAttachment: null or "attached" }
                && effect is { Fallback: null, Choices: null }
                && (optional || required),
                $"{label}的 attack.targeting 需要攻击方主动执行视线或攻击修正，或无费用的必选攻击修正");
        }
        var scope = new OperationScope(effect.Target, manual,
            effect.Mode == "replacement" && OnlyAt(effectTimings, RuleTiming.FigureBeforeDefeat, RuleTiming.FigureBeforeWound),
            OnlyAt(effectTimings, RuleTiming.MissionEnd, RuleTiming.CampaignSettle),
            effectTimings, effect.Source.GroupAttachment, agendaKind,
            effect.Source.Kind == "card" && cards.TryGetValue(effect.Source.Ref, out var reward)
                && reward.Deck == "奖励",
            effect.Source.Kind == "unit" && effect.Mode == "triggered" && effect.Cost is null && effect.Choices is null,
            CardRef: effect.Source.Kind == "card" ? effect.Source.Ref : null, SecretAgenda: effect.Source.SecretAgenda,
            MissionSource: missionSource, UnitActivation: effect.Source.Kind == "unit" && effect.Mode == "activated"
                && effectTimings is [RuleTiming.EffectActivate], DiscardCommand: effect.Source.CommandDiscardFor is not null
                    || effect.Source.CommandRedrawOnDefeat is not null,
            GrantAtStart: effect.Source is { GrantTo: not null, GroupAttachment: null } && effect.Mode == "activated"
                && effectTimings is [RuleTiming.ActivationStart] && effect.Choices is null);
        ValidateOperations(effect.Operations ?? [], label, scope, 0);
    }

    // 结局之后只允许这两步确定的记账，不能借条件分支继续执行其他效果或询问玩家。
    private static bool RecordsHeroMarkers(EffectDef effect, string label)
    {
        if (effect is not { Cost: null, Target: null, Operations: [
                { Type: "if", Arguments: { Count: 2 } remove },
                { Type: "if", Arguments: { Count: 2 } refill }] })
            return false;

        var heroes = new TargetSpec("playerChoice")
            { ObjectKind = "hero", IncludeWithdrawn = true, IncludeIncapacitated = true };
        var wound = ReadObject<ConditionExpr>(remove.GetValueOrDefault("condition"), label);
        var empty = ReadObject<ConditionExpr>(refill.GetValueOrDefault("condition"), label);
        if (wound is not { Type: "compare", Ref: "defeat.kind", Operator: "eq", Value: { } kind }
            || String(kind) != "wounded"
            || empty is not { Type: "markerCount", Operator: "eq", MarkerId: { } marker, Value: { } count }
            || empty.Target != heroes || !IsNumber(count, 0) || InstanceMarkers.IsPower(marker)
            || ReadArray<EffectOp>(remove.GetValueOrDefault("then"), label) is not [var discard]
            || ReadArray<EffectOp>(refill.GetValueOrDefault("then"), label) is not
                [{ Type: "forEachTarget", Arguments: { Count: 3 } each }])
            return false;

        return Changes(discard, "defeat.figure", -1)
            && Integer(each.GetValueOrDefault("limit"), 4)
            && ReadObject<TargetSpec>(each.GetValueOrDefault("target"), label) == heroes
            && ReadArray<EffectOp>(each.GetValueOrDefault("operations"), label) is [var give]
            && Changes(give, "iteration.target", 1);

        bool Changes(EffectOp op, string selector, int delta) =>
            op is { Type: "changeMarker", Arguments: { } args }
            && args.Keys.All(key => key is "markerId" or "target" or "delta" or "label")
            && String(args.GetValueOrDefault("markerId")) == marker
            && IsNumber(args.GetValueOrDefault("delta"), delta)
            && ReadObject<TargetSpec>(args.GetValueOrDefault("target"), label) == new TargetSpec("context")
                { ObjectKind = "hero", Selector = selector, IncludeWithdrawn = true, IncludeIncapacitated = true };

        static bool IsNumber(JsonElement value, int expected) =>
            value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number == expected;
    }

    private static bool OnlyAt(string[] timing, params string[] allowed) =>
        timing.Length > 0 && timing.All(allowed.Contains);

    private static bool Text(string? value) => !string.IsNullOrWhiteSpace(value);

    private static bool Visibility(string? value) => value is "owner" or "all" or "p1" or "p2";

    private static bool ValidStrings(string[]? values) =>
        values is { Length: > 0 } && values.All(Text)
        && values.Distinct(StringComparer.Ordinal).Count() == values.Length;

    private static void ValidateDuration(DurationSpec duration, string label) =>
        Require(Text(duration.Type) && duration.Amount is null or > 0, $"{label}需要时长类型和正整数");

    private static void ValidateTarget(TargetSpec target, string label)
    {
        Require(TargetKinds.Contains(target.Kind), $"{label}的 kind 无效");
        Require(target.Relation is null || Relations.Contains(target.Relation), $"{label}的 relation 无效");
        Require(target.Seat is null or "p1" or "p2", $"{label}的 seat 无效");
        Require((target.Range is null || target.Range >= 0)
            && (target.Limit is null || target.Limit > 0)
            && (target.MinCount is null || target.MinCount > 0),
            $"{label}的 range 必须是非负整数，limit 和 minCount 必须是正整数");
        Require(!target.UseAttachmentRange || target is { Relation: "ally", Anchor: null, IncludeSelf: not true }
            && target.ObjectKind is null or "figure" or "hero"
            && (target.Kind == "adjacent" || target.Range is > 0),
            $"{label}的 useAttachmentRange 需要以来源为中心的相邻或限距其他友军目标");
        Require(target.MinRange is null || target.MinRange >= 0 && target.ObjectKind is "figure" or "hero"
            && target.IncludeWithdrawn != true && (target.Range is null || target.MinRange <= target.Range)
            && (target.Kind != "adjacent" || target.MinRange <= 1),
            $"{label}的 minRange 需要在场棋子目标及不超过范围上限的非负距离");
        Require(target.AttackTargetRadius is null || target is
            { AttackTargetRadius: > 0, Kind: "playerChoice", ObjectKind: "damageable" or "figure", Selector: null,
              Anchor: null, Range: null, LineOfSight: null, LineOfSightTo: null },
            $"{label}的 attackTargetRadius 需要正整数和独立的 playerChoice 受伤目标筛选");
        Require(target.TokensOnly is null || target.ObjectKind == "damageable",
            $"{label}的 tokensOnly 需要 damageable 目标");
        Require(target.Tags is null || ValidStrings(target.Tags), $"{label}的 tags 需要非空且不重复的标签");
        Require(target.TagsAny is null || ValidStrings(target.TagsAny), $"{label}的 tagsAny 需要非空且不重复的标签");
        Require(target.Faction is null || (target.ObjectKind is "figure" or "hero") && Text(target.Faction),
            $"{label}的 faction 需要 figure 或 hero 目标及非空阵营编号");
        Require(target.TokenDefIds is null || target.ObjectKind == "token" && ValidStrings(target.TokenDefIds),
            $"{label}的 tokenDefIds 需要 token 目标及非空且不重复的定义编号");
        Require(target.ControlledBy is null || target.ObjectKind == "token" && target.ControlledBy is "owner" or "opponent",
            $"{label}的 controlledBy 需要 token 目标，填 owner 或 opponent");
        Require(target.AwayFrom is null || target.AwayFrom is { Ref: { } center, Range: >= 0 } && Text(center),
            $"{label}的 awayFrom 需要非空 ref 和非负 range");
        Require(target.GroupMarker is null || MarkerId(target.GroupMarker) && target.ObjectKind == "figure",
            $"{label}的 groupMarker 需要标记编号，且只用于棋子");
        Require(target.WithoutMark is null || Text(target.WithoutMark), $"{label}的 withoutMark 需要 markOnce 的 key");
        ValidateMarkerCount(target, label);
        ValidateCarrying(target, label);
        ValidateCarriedBy(target, label);
        Require(target.Terrain is null || target.ObjectKind == "space" && target.Terrain is "." or "~" or "x" or "#",
            $"{label}的 terrain 需要 space 目标，填地图地形字符");
        Require(target.TokenSide is null || target.ObjectKind == "token" && target.TokenSide is "front" or "back",
            $"{label}的 tokenSide 需要 token 目标，填 front 或 back");
        Require(target.NearToken is null || (target.ObjectKind is "figure" or "hero" or "space" or "token")
            && target.NearToken is { DefIds: { } ids, Range: >= 0 } && ValidStrings(ids),
            $"{label}的 nearToken 需要 figure、hero、space 或 token 目标、非空且不重复的 defIds 和非负 range");
        if (target.NearFigure is { } nearby)
        {
            var nearbyLabel = $"{label}的 nearFigure";
            Require(target.ObjectKind is "figure" or "hero" or "space"
                && nearby is { Kind: "adjacent" or "range", ObjectKind: "figure" or "hero", Anchor: null, NearFigure: null },
                $"{nearbyLabel}需要棋子或格子目标及 adjacent 或 range 棋子筛选，起点为外层候选");
            Require(target.ObjectKind != "space" || nearby is { LineOfSight: null, LineOfSightTo: null, MinRange: null },
                $"{nearbyLabel}配格子目标时不能写视线和 minRange");
            ValidateTarget(nearby, nearbyLabel);
        }
        Require(target.BaseSize is null || target.ObjectKind is "figure" or "hero"
            && target.BaseSize is { W: > 0, H: > 0 }, $"{label}的 baseSize 需要 figure 或 hero 目标及正整数宽高");
        Require(target.EmptySpaceOnly is null || target.ObjectKind == "space",
            $"{label}的 emptySpaceOnly 需要 space 目标");
        Require(target.AcrossWall is null || target.ObjectKind == "space" && target.AcrossWall == true,
            $"{label}的 acrossWall 只能填 true，且需要 space 目标");
        Require(target.Selector is null || Text(target.Selector), $"{label}的 selector 不能为空");
        Require(target.Kind != "range" || target.Range.HasValue, $"{label}缺少 range");
        Require(target.Kind != "tag" || target.Tags is not null || target.TagsAny is not null,
            $"{label}缺少 tags 或 tagsAny");
        Require(target.Kind is not ("region" or "context") || Text(target.Selector), $"{label}缺少 selector");
        Require(target.Anchor is null || Text(target.Anchor), $"{label}的 anchor 不能为空");
        Require(target.LineOfSightTo is null || (target.ObjectKind is "figure" or "hero") && Text(target.LineOfSightTo),
            $"{label}的 lineOfSightTo 需要棋子目标及非空目的地引用");
        Require(target.IncludeWithdrawn != true || target is
            { ObjectKind: "hero", Range: null, LineOfSight: null, LineOfSightTo: null, NearToken: null, NearFigure: null,
                Kind: "ally" or "enemy" or "tag" or "random" or "playerChoice" or "context" }
            && target.AttackReplacement != true,
            $"{label}的 includeWithdrawn 需要不按位置筛选的 hero 目标");
        Require(target.HasDeploymentCard is null || target.ObjectKind == "figure",
            $"{label}的 hasDeploymentCard 需要 figure 目标");
        Require(target.AttackableBy is null || target.ObjectKind is "figure" or "hero" && ValidStrings(target.AttackableBy),
            $"{label}的 attackableBy 需要 figure 或 hero 目标及非空且不重复的攻击者引用");
        Require(target.AttackedByThisActivation is null ||
            Text(target.AttackedByThisActivation) && target.ObjectKind == "figure",
            $"{label}的 attackedByThisActivation 需要棋子引用和 figure 目标");
        Require(!target.OnCommandTile && target.Exterior is null || target.ObjectKind == "figure",
            $"{label}的板块或室外格筛选需要指定棋子目标");
        Require(target.SameGroupAs is null || Text(target.SameGroupAs), $"{label}的 sameGroupAs 不能为空");
        Require(target.ExcludeRef is null || Text(target.ExcludeRef), $"{label}的 excludeRef 不能为空");
        Require(target.ObjectKind is null or "figure" or "hero" or "space" or "damageable" or "token" or "door" or "deploymentGroup",
            $"{label}的 objectKind 无效");
        Require(target.DeploymentState is null or "ready" or "readyForExchange" or "used" or "spent" or "deployed" or "open" or "reserve" or "all" or "army",
            $"{label}的 deploymentState 无效");
        Require(target.SurgeDeployment is null || target.ObjectKind == "deploymentGroup" && (target.SurgeDeployment switch
        {
            "deploy" or "deployAtPoint" => target.DeploymentState == "open",
            "reinforce" or "reinforceAtPoint" => target.DeploymentState == "deployed",
            _ => false
        }), $"{label}的 surgeDeployment 需要 deploymentGroup 目标。deploy 或 deployAtPoint 搭配 open，reinforce 或 reinforceAtPoint 搭配 deployed");
        Require(target.AttackReplacement is null || target.ObjectKind is "figure" or "hero",
            $"{label}的 attackReplacement 需要 figure 或 hero 目标");
        Require(target.AttackReplacementIgnoreRange is null || target.AttackReplacement == true,
            $"{label}的 attackReplacementIgnoreRange 需要 attackReplacement");
        Require(target.AttackSightThrough is null || target.ObjectKind is "token" or "damageable",
            $"{label}的 attackSightThrough 需要 token 或 damageable 目标");
        Require(target.HealthyOnly is null || target.ObjectKind is "figure" or "hero",
            $"{label}的 healthyOnly 需要 figure 或 hero 目标");
        Require(target.WoundedOnly is null || target.ObjectKind is "figure" or "hero",
            $"{label}的 woundedOnly 需要 figure 或 hero 目标");
        Require(target.WoundedOnly != true || target.HealthyOnly != true,
            $"{label}不能同时要求健康和负伤");
        Require(target.LowestBy is null || target.LowestBy == "damage"
            && target.ObjectKind is "figure" or "hero",
            $"{label}的 lowestBy 目前只支持 figure 或 hero 目标的 damage");
        Require(target.UnitUnique is null || target.ObjectKind == "figure",
            $"{label}的 unitUnique 只适用于棋子");
        Require(target.UnitRank is null || target.ObjectKind == "deploymentGroup" && target.UnitRank is "regular" or "elite",
            $"{label}的 unitRank 需要 deploymentGroup 目标和 regular 或 elite 等级");
        Require(target.MaxDeploymentCostOf is null || Text(target.MaxDeploymentCostOf),
            $"{label}的 maxDeploymentCostOf 不能为空");
        Require(target.MaxFigureCost.ValueKind == JsonValueKind.Undefined
            || target.ObjectKind is "figure" or "hero" && Arguments.IsNumberValue(target.MaxFigureCost, 0),
            $"{label}的 maxFigureCost 需要 figure 或 hero 目标及非负整数或数值表达式");
        Require(target.MinFigureCost.ValueKind == JsonValueKind.Undefined
            || target.ObjectKind is "figure" or "hero" && Arguments.IsNumberValue(target.MinFigureCost, 0),
            $"{label}的 minFigureCost 需要 figure 或 hero 目标及非负整数或数值表达式");
        Require(target.MinDamage is null || target.ObjectKind is "figure" or "hero" && target.MinDamage >= 0,
            $"{label}的 minDamage 需要 figure 或 hero 目标及非负整数");
        Require(target.MinStrain is null || target.ObjectKind is "figure" or "hero" && target.MinStrain >= 0,
            $"{label}的 minStrain 需要 figure 或 hero 目标及非负整数");
        Require(target.StrainBelowEndurance is null || target.ObjectKind is "figure" or "hero",
            $"{label}的 strainBelowEndurance 需要 figure 或 hero 目标");
        Require(target.HasConditionCategory is null
            || target.ObjectKind is "figure" or "hero" && Text(target.HasConditionCategory),
            $"{label}的 hasConditionCategory 需要 figure 或 hero 目标及非空类别");
        if (target.ObjectKind == "deploymentGroup")
            Require((target.Selector is null
                    ? target.Kind is "ally" or "enemy" or "tag" or "random" or "playerChoice"
                    : target.Kind is "context" or "playerChoice" && target.DeploymentState is null)
                && target.SameGroupAs is null && target.Anchor is null
                && target.Range is null && target.LineOfSight is null,
                $"{label}的 deploymentGroup 只支持按组引用、控制方、单位标签、等级和部署费筛选");
        else
            Require(target.DeploymentState is null && target.MaxDeploymentCostOf is null,
                $"{label}的 deploymentState 和 maxDeploymentCostOf 只用于 deploymentGroup");
    }

    private static void ValidateCondition(ConditionExpr? expression, string label, int depth, bool allowControlQuery = true)
    {
        Require(depth <= 24, $"{label}嵌套过深");
        if (expression is null)
            throw new InvalidDataException($"{label}必须是条件对象");

        Require(expression.Seat is null or "p1" or "p2" && expression.Round is null or >= 1
            && expression.Distance is null or >= 0, $"{label}的 seat、round 或 distance 无效");

        var valid = expression.Type switch
        {
            "all" => expression.All is { Length: > 0 },
            "any" => expression.Any is { Length: > 0 },
            "not" => expression.Not is not null,
            "hasTargets" => expression.Target is not null,
            "moreTargets" => expression.Target is not null && expression.Than is not null,
            "selectedZone" => expression.Value is { } zone && String(zone) is "p1" or "p2",
            "poolToken" => Text(expression.Ref) && expression.Value is { } face && Text(String(face)),
            "canInteract" or "hasInteractionCandidate" => Text(expression.Ref),
            "canAttack" => Text(expression.Ref) && (expression.TargetRef is null || Text(expression.TargetRef)),
            "markerCount" => ValidComparison(expression.Operator, expression.Value, numeric: true)
                && (expression.Target is { } markerTarget
                    ? markerTarget.ObjectKind is "deploymentGroup" or "hero" or "figure" or "token"
                        && expression.Ref is null && expression.Card is null
                        && (MarkerId(expression.MarkerId) || expression.MarkerId == "power")
                    : MarkerId(expression.MarkerId)
                        && (Text(expression.Ref) && expression.Card is null || expression.Ref is null && Text(expression.Card))),
            "compare" => Text(expression.Ref) && (ValidComparison(expression.Operator, expression.Value)
                || expression.Operator is "eq" or "neq" or "in" or "gt" or "gte" or "lt" or "lte"
                    && expression.Value is { ValueKind: JsonValueKind.Object } reference
                    && reference.EnumerateObject().Count() == 1 && reference.TryGetProperty("ref", out var key)
                    && Text(String(key))),
            "tag" => Text(expression.Tag),
            "sharedTag" => Text(expression.Ref) && Text(expression.OtherRef),
            "phase" => expression.Phase is "setup" or "activation" or "resolution" or "status" or "ended",
            "round" => expression.Round.HasValue,
            "distance" => expression.Distance.HasValue,
            "lineOfSight" => expression.LineOfSight.HasValue,
            "figureState" or "cardState" or "canDiscardCondition" => Text(expression.State),
            "activationMovement" => expression.State is "leftStartingSpace" or "atStartingSpace",
            "missionEvent" => Text(expression.Ref) && expression.Scope is null or "round",
            "actionHistory" => expression.Scope is "figure" or "group" or "seat"
                && (expression.Action is null || expression.Action is "move" or "attack" or "interact" or "rest" or "special")
                && (expression.TargetRef is null || Text(expression.TargetRef)),
            "firstActivation" => expression.Scope is "figure" or "group" or "seat"
                && expression.Action is null && expression.TargetRef is null,
            "deploymentZone" => expression.ZoneOwner is null or "self" or "opponent",
            // 控制归属本身会查询 control.check，禁止该时点再反查归属。
            "sourceControlsToken" => allowControlQuery && Text(expression.Ref),
            "regionControlled" => allowControlQuery && Text(expression.Ref)
                && expression.Value is { } owner && String(owner) is "p1" or "p2" or "owner" or "opponent",
            "counter" => Text(expression.Ref) && ValidComparison(expression.Operator, expression.Value, numeric: true),
            "storyVariable" => Text(expression.Ref) && ValidComparison(expression.Operator, expression.Value),
            _ => false
        };
        Require(valid, $"{label}的「{expression.Type}」类型或必填字段无效");
        Require(expression.ControlAttacker is null || expression.Type == "canAttack",
            $"{label}的 controlAttacker 仅用于 canAttack");
        Require(expression.OtherRef is null || expression.Type == "sharedTag",
            $"{label}的 otherRef 仅用于 sharedTag");
        Require((expression.MarkerId is null && expression.Card is null) || expression.Type == "markerCount",
            $"{label}的 markerId 和 card 仅用于 markerCount");
        Require((expression.All is null || expression.Type == "all")
            && (expression.Any is null || expression.Type == "any")
            && (expression.Not is null || expression.Type == "not"), $"{label}的逻辑分支与 type 不符");
        Require((expression.Scope is null || expression.Type is "actionHistory" or "firstActivation" or "missionEvent")
            && (expression.Action is null || expression.Type == "actionHistory")
            && (expression.TargetRef is null || expression.Type is "actionHistory" or "canAttack")
            && (expression.ZoneOwner is null || expression.Type == "deploymentZone")
            && (expression.State is null || expression.Type is "figureState" or "cardState" or "canDiscardCondition" or "activationMovement"),
            $"{label}的 scope、action 或 targetRef 与 type 不符");

        if (expression.Target is { } target)
        {
            Require(expression.Type is "hasTargets" or "markerCount" or "moreTargets",
                $"{label}的 target 仅用于 hasTargets、markerCount 和 moreTargets");
            ValidateTarget(target, label);
        }
        if (expression.Than is { } than)
        {
            Require(expression.Type == "moreTargets", $"{label}的 than 仅用于 moreTargets");
            ValidateTarget(than, label);
        }
        Require(expression.Measure is null || expression is { Type: "moreTargets", Measure: "figureCost",
                Target.ObjectKind: "figure" or "hero", Than.ObjectKind: "figure" or "hero" },
            $"{label}的 measure 仅用于 moreTargets，可填 figureCost，两边都须筛选棋子");
        foreach (var child in expression.All ?? expression.Any ?? [])
            ValidateCondition(child, label, depth + 1, allowControlQuery);
        if (expression.Not is { } negated)
            ValidateCondition(negated, label, depth + 1, allowControlQuery);
    }

    private static bool ValidComparison(string? op, JsonElement? value, bool numeric = false)
    {
        if (value is not { } element)
            return false;
        return op switch
        {
            "eq" or "neq" => numeric ? Integer(element, int.MinValue) : Scalar(element),
            "gt" or "gte" or "lt" or "lte" => Integer(element, int.MinValue),
            "in" => element.ValueKind == JsonValueKind.Array && element.GetArrayLength() > 0
                && element.EnumerateArray().All(item => numeric ? Integer(item, int.MinValue) : Scalar(item)),
            _ => false
        };
    }

    private static bool Scalar(JsonElement value) =>
        value.ValueKind is JsonValueKind.String or JsonValueKind.True or JsonValueKind.False
        || Integer(value, int.MinValue);

    private static bool Integer(JsonElement value, int minimum) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= minimum;

    private static string? String(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static T ReadObject<T>(JsonElement value, string label)
    {
        try
        {
            if (value.ValueKind == JsonValueKind.Object && value.Deserialize<T>(Database.Json) is { } result)
                return result;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"{label}的字段「{exception.Path}」类型无效", exception);
        }
        throw new InvalidDataException($"{label}必须是对象");
    }

    private static T[] ReadArray<T>(JsonElement value, string label)
    {
        try
        {
            if (value.ValueKind == JsonValueKind.Array && value.Deserialize<T[]>(Database.Json) is { } result)
                return result;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"{label}的字段「{exception.Path}」类型无效", exception);
        }
        throw new InvalidDataException($"{label}必须是数组");
    }
}
