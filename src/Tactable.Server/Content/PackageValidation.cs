using System.Text.RegularExpressions;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Content;

internal static partial class PackageValidation
{
    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,79}\z")]
    private static partial Regex PackageId();

    [GeneratedRegex(@"\A([hv]):([0-9]+),([0-9]+)\z")]
    private static partial Regex EdgeId();

    private static bool ValidTags(string[]? tags) => tags is null || tags.Length > 0
        && tags.All(tag => !string.IsNullOrWhiteSpace(tag)) && tags.Distinct().Count() == tags.Length;

    public static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidDataException(message);
        }
    }

    private static bool ValidAttributes(Dictionary<string, string[]>? attributes, HashSet<string> dice) =>
        attributes is null || attributes.All(item => !string.IsNullOrWhiteSpace(item.Key)
            && item.Value is not null && item.Value.All(dice.Contains));

    internal static bool ValidAttack(AttackDef? attack, IReadOnlyDictionary<string, DieDef> dice, bool attackOnly = false) =>
        attack is { Type: "melee" or "ranged", Dice: { }, Reach: null or > 0, Rerolls: >= 0 and <= 100 }
        && attack.Dice.All(id => id is not null && dice.TryGetValue(id, out var die) && (!attackOnly || die.Pool == "attack"))
        && (attack.FocusDie is null || dice.GetValueOrDefault(attack.FocusDie)?.Pool == "attack")
        && (attack.DiceChoice is null || ValidAttackDiceChoice(attack.DiceChoice, dice));

    internal static bool ValidAttackDiceChoice(AttackDiceChoice choice, IReadOnlyDictionary<string, DieDef> dice)
    {
        if (choice is not { Count: >= 1 and <= 100, Limits.Count: > 0 }
            || choice.Limits.Any(limit => dice.GetValueOrDefault(limit.Key)?.Pool != "attack"
                || limit.Value < 1 || limit.Value > choice.Count))
            return false;

        if (choice.MaxPerColor is not { } maxPerColor)
            return choice.Limits.Values.Sum(value => (long)value) >= choice.Count;

        if (maxPerColor < 1 || maxPerColor > choice.Count
            || choice.Limits.Keys.Any(id => string.IsNullOrWhiteSpace(dice[id].Color)))
            return false;

        return choice.Limits.GroupBy(limit => dice[limit.Key].Color, StringComparer.OrdinalIgnoreCase)
            .Sum(color => Math.Min(maxPerColor, color.Sum(limit => (long)limit.Value))) >= choice.Count;
    }

    internal static bool ValidSurges(SurgeDef[] surges, HashSet<string> conditions) =>
        surges.All(surge => surge is
            { Accuracy: >= 0, RecoverDamage: >= 0, RecoverStrain: >= 0, Blast: >= 0, Cleave: >= 0,
                MaxUses: >= 1 }
            && (surge.Condition is null || conditions.Contains(surge.Condition))
            && (!surge.ConditionOnAttacker || surge.Condition is not null));

    public static void Validate(PackageDef package)
    {
        Require(package.Id is not null && PackageId().IsMatch(package.Id)
            && !string.IsNullOrWhiteSpace(package.Name) && package.Version >= 1,
            "内容包编号、名称或版本无效");
        Require(package.Settings?.Geometry?.Diagonal is null or "oneRoute" or "bothRoutes", "斜走设置无效");
        var dice = Ids(package.Dice, die => die.Id);
        var diceDefinitions = package.Dice.ToDictionary(die => die.Id);
        var conditions = Ids(package.Conditions, condition => condition.Id);
        foreach (var condition in package.Conditions)
        {
            Require(condition.Category is null || !string.IsNullOrWhiteSpace(condition.Category),
                $"状态 {condition.Id} 的类别编号无效");
            Require(ValidTags(condition.GrantedTags),
                $"状态 {condition.Id} 的临时特性无效");
        }
        if (package.Settings?.SkirmishInitiativeDie is { } initiativeDie)
            Require(diceDefinitions.GetValueOrDefault(initiativeDie) is { Pool: "attack", Faces: { } faces }
                && faces.All(face => face is not null) && faces.Select(face => face.Accuracy).Distinct().Count() > 1,
                "先手骰须为距离有变化的攻击骰");
        var units = Ids(package.Units, unit => unit.Id);
        var cards = Ids(package.Cards, card => card.Id);
        Require(package.Cards.All(card => card.ItemCategory is null or "armor" or "weapon" or "equipment"),
            "物品牌的 itemCategory 须为 armor、weapon 或 equipment");
        Require(package.Cards.All(card => card.ItemLimitGroup is null
            || card.ItemCategory is not null && card.Modification is null
                && PackageId().IsMatch(card.ItemLimitGroup)),
            "物品牌的 itemLimitGroup 须用于已分类物品，且为有效编号");
        foreach (var card in package.Cards)
        {
            Require(card.Preparation?.SellFor is not < 0, $"卡牌 {card.Id} 的 sellFor 不能为负数");
            if (card.SupplyBonus is { } bonus)
                Require(bonus.ObjectRange > 0 && bonus.WoundedSpeed >= 0 && bonus.WoundedEndurance >= 0
                    && bonus.StoreStrainUntil is null or > 0,
                    $"卡牌 {card.Id} 的 supplyBonus 需要正整数物件互动距离、非负负伤加值和可选的正整数疲劳阈值");
            if (card.FigureSpeedBonus is { } speed)
                Require(speed.Amount > 0 && speed.Seat is null or "p1" or "p2"
                    && (speed.Tag is null || !string.IsNullOrWhiteSpace(speed.Tag)),
                    $"卡牌 {card.Id} 的 figureSpeedBonus 需要正整数加值、有效座位和非空标签");
            if (card.RetainAttachedConditionId is { } retained)
                Require(conditions.Contains(retained), $"卡牌 {card.Id} 的 retainAttachedConditionId 需要包内状态编号");
            if (card.TimePeriod is { } period)
                Require(period.Min <= period.Max, $"卡牌 {card.Id} 的 timePeriod 起点不能晚于终点");
            if (card.Weapon is { } weapon)
                Require(card.ItemCategory == "weapon" && card.Modification is null
                    && ValidAttack(weapon.Attack, diceDefinitions, attackOnly: true)
                    && (weapon.Attack.Dice.Length > 0 || weapon.Attack.DiceChoice is not null)
                    && weapon.ModificationSlots >= 0
                    && (weapon.Traits is null || weapon.Traits.All(trait => !string.IsNullOrWhiteSpace(trait))
                        && weapon.Traits.Distinct(StringComparer.Ordinal).Count() == weapon.Traits.Length)
                    && (weapon.Surges is null || ValidSurges(weapon.Surges, conditions)
                        && weapon.Surges.All(surge => surge.Cost > 0)),
                    $"物品牌「{ContentName.Display(card.Name, card.NameZh)}」的武器定义无效");
            if (card.CommandLimit is { } limit)
                Require(card.Deck == "command" && limit > 0, "指令牌份数上限须为正整数且只用于指令牌");
            if (card.SkirmishUpgrade is { } upgrade)
            {
                Require(card.Deck != "command" && card.Cost is not null && upgrade.Rank is null or "regular" or "elite"
                    && (upgrade.Faction is null || !string.IsNullOrWhiteSpace(upgrade.Faction)), "遭遇战升级牌的牌堆、费用、级别或阵营无效");
                if (upgrade.CommandDrawSearchTag is { } tag)
                    Require(!string.IsNullOrWhiteSpace(tag) && upgrade.Attachment is null,
                        "指令牌抽取替换需要非空特性，不能与小组附属混用");
                Require(upgrade.CommandCostBonus >= 0, "指令牌费用上限加值不能为负数");
                Require(ValidTags(upgrade.Attachment?.TagsAny) && ValidTags(upgrade.Attachment?.GrantedTags),
                    "附属升级牌特性须非空且不重复");
                if (upgrade.Attachment is { } attachment)
                    Require(attachment.AllyRange is null or > 0 && attachment.OutsideActivationMoveBonus >= 0,
                        "附属升级牌的友军范围须为正整数，激活外移动加值不能为负数");
                if (upgrade.Attachment?.DeployAfterSpentGroups is { } threshold)
                    Require(threshold > 0 && !upgrade.Attachment.TransferOnDefeat,
                        "延迟部署所需组数须为正数，且不能与转附同时使用");
                if (upgrade.Attachment?.OpeningCommandId is { } openingId)
                    Require(package.Cards.Any(c => c.Id == openingId && c.Deck == "command"),
                        "附属升级牌的开场检索目标须为包内指令牌");
                if (upgrade.Attachment?.Surges is { } surges)
                    Require(upgrade.RequiredUnitId is not null && ValidSurges(surges, conditions)
                        && surges.All(s => s.Cost > 0), "替换涌动能力需要专属升级牌和有效的涌动能力列表");
                if (upgrade.Allies is { } allies)
                    Require(upgrade.Faction is not null && !string.IsNullOrWhiteSpace(allies.Faction)
                        && allies.Faction != upgrade.Faction && allies.Limit > 0, "混编升级牌须指定本方、另一阵营和正数上限");
                if (upgrade.AllowedArmyUnitIds is { } allowed)
                    Require(allowed.Length > 0 && allowed.Distinct().Count() == allowed.Length
                        && allowed.All(key => package.Units.Any(unit => unit.Id == key
                            && unit.Mode != "campaign" && unit.HasDeploymentCard != false && unit.Cost >= 0))
                        && (upgrade.RequiredUnitId is null || allowed.Contains(upgrade.RequiredUnitId)),
                        "升级牌的组军名单须包含可用的遭遇战部署单位，不能重复或排除专属单位");
                if (upgrade.RequiredUnitId is { } id)
                    Require(package.Units.Any(u => u.Id == id && u.Unique && u.HasDeploymentCard != false
                        && (long)u.Cost + card.Cost >= 0), "专属升级牌需要有效的独特部署单位，抵扣不能超过单位费用");
                else
                    Require(card.Cost >= 0, "负费用升级牌必须指定专属单位");
            }
            if (card.Modification is { } modification)
                Require(card.ItemCategory is null && modification.WeaponType is "melee" or "ranged"
                    && modification.Traits is not null && modification.Traits.All(trait => !string.IsNullOrWhiteSpace(trait))
                    && modification.Traits.Distinct().Count() == modification.Traits.Length,
                    $"物品牌「{ContentName.Display(card.Name, card.NameZh)}」的武器改装定义无效");
        }
        Require(package.Cards.All(card =>
        {
            var mods = card.Preparation?.HeroMods;
            return (mods?.Activation is null or "extra" or "rotatingExtra")
                && (mods?.ModificationSlots is null or >= 0);
        }), "英雄修正无效");
        Require(package.Cards.All(card => card.Preparation?.PersistentHeroMarker is not { } id
            || !string.IsNullOrWhiteSpace(id) && id != "power" && !id.StartsWith("power.", StringComparison.Ordinal)),
            "跨任务保留的英雄标记编号无效");
        var allyUnits = package.Units.Where(unit => unit.Side == "p2" && unit.Mode is null or "campaign")
            .Select(unit => unit.Id).ToHashSet();
        foreach (var card in package.Cards)
        {
            if (card.Preparation?.ExtraAllyUnitDefIds is { } extra)
                Require(card.Side == "p2" && card.Deck == "奖励" && card.Preparation.DeploymentOnly != true
                    && extra.Length > 0 && extra.Distinct().Count() == extra.Length && extra.All(allyUnits.Contains),
                    $"奖励牌「{ContentName.Display(card.Name, card.NameZh)}」的额外盟友定义无效");
            if (card.Preparation is { } preparation
                && (preparation.AllyUnitDefId is not null || preparation.AllyEliteUnitDefId is not null))
                Require(card.Side == "p2" && preparation.DeploymentOnly == true
                    && preparation.AllyUnitDefId is { } regular && allyUnits.Contains(regular)
                    && (card.Deck == "奖励" || package.Units.Any(u => u.Id == regular && u.CardId == card.Id))
                    && (preparation.AllyEliteUnitDefId is not { } elite || elite != regular && allyUnits.Contains(elite)),
                    $"奖励牌「{ContentName.Display(card.Name, card.NameZh)}」的盟友部署定义无效");
        }
        foreach (var card in package.Cards)
        {
            if (card.CommandCopyTag is { } copyTag)
                Require(!string.IsNullOrWhiteSpace(copyTag) && card is { Deck: "command", CommandUser: not null,
                    CommandWindow: null, CommandCancel: null, CommandCancelNext: false, CommandStayInPlay: false,
                    CommandAttachToUserGroup: false } && package.Effects?.Any(e => e?.Source?.Kind == "card"
                        && e.Source.Ref == card.Id) != true, "复制指令牌需要使用者和特性，不能另配效果、窗口或留场");
            if (card.CommandStayInPlay)
                Require(card is { Deck: "command", CommandUser.DuringActivation: true, CommandWindow: null,
                    CommandCancel: null, CommandCancelNext: false, CommandAttachToUserGroup: false },
                    $"指令牌「{ContentName.Display(card.Name, card.NameZh)}」独立留场须由激活棋子打出，不能同时附属或取消其他牌");
            if (card.CommandAttachToUserGroup)
                Require(card is { Deck: "command", CommandCancel: null, CommandCancelNext: false }
                    && card is { CommandUser.DuringActivation: true, CommandWindow: null }
                        or { CommandUser.Unique: true, CommandWindow: "round.start" },
                    $"指令牌「{ContentName.Display(card.Name, card.NameZh)}」附到本组时须由激活棋子打出，或由独特棋子在轮初打出");
            if (card.CommandAffiliation is { } affiliation)
                Require(card.Deck == "command" && card.CommandWindow is not null && package.Units.Any(u => u.Faction == affiliation),
                    $"指令牌「{ContentName.Display(card.Name, card.NameZh)}」的军队阵营需要阶段窗口和已有单位使用的阵营编号");
            if (card.CommandChooseTile)
                Require(card is { Deck: "command", CommandWindow: "round.start", CommandCancelNext: false }
                    && package.Effects?.Any(e => e?.Source is { CommandThisRound: true } source && source.Ref == card.Id) == true,
                    "选择板块需要带本轮持续效果的轮初指令牌");
            if (card.CommandRequiresMatch)
                Require(card.CommandWindow is not null && package.Effects?.Any(e =>
                    e?.Source is { Kind: "card" } source && source.Ref == card.Id
                    && e.Timing is ["card.commandPlay"] && e.Conditions is not null) == true,
                    "指令牌公开前校验需要阶段窗口和带条件的打出效果");
            if (card.CommandWindow is not null || card.CommandCancelNext)
                Require(card.Deck == "command" && card.CommandCancel is null
                    && card.CommandWindow is "round.start" or "round.status" or "round.end"
                    && (!card.CommandCancelNext || card.CommandWindow == "round.start"),
                    $"指令牌「{ContentName.Display(card.Name, card.NameZh)}」的使用时点或留场设置无效");
            if (card.CommandCancel is { } cancel)
                Require(card.Deck == "command" && card.CommandUser is null
                    && (cancel is { MaxCost: >= 0, FriendlyGroupTag: null }
                        || cancel.MaxCost is null && !string.IsNullOrWhiteSpace(cancel.FriendlyGroupTag)),
                    $"指令牌「{ContentName.Display(card.Name, card.NameZh)}」的 commandCancel 需要固定费用上限或友方组特性，不指定使用棋子");
            if (card.CommandUser is { } user)
            {
                if (user.DeclareAttack is not null || user.DeclareAbility is not null)
                {
                    var plays = package.Effects?.Where(e => e.Source.Kind == "card" && e.Source.Ref == card.Id
                        && e.Timing.Contains(RuleTiming.CommandCardPlay)).ToArray();
                    Require(card.CommandWindow is null && plays is [{ Operations: [{ Type: "applyCondition" }] }]
                        && (user.DeclareAbility is { } ability
                            ? user.DeclareAttack is null && package.Effects!.Any(e => e.Id == ability && e.Mode == "activated")
                            : user.DeclareAttack is "any" or "melee" or "ranged"), "指令牌须绑定一次攻击或一项主动能力");
                }
                Require(card.Deck == "command" && !(user.Small && (user.Large || user.Massive))
                    && (!user.DuringActivation || card.CommandWindow is null)
                    && (user.AnyFigure || user.AdjacentTerminal || user.DuringActivation || user.AdjacentEnemy || user.VisibleOpposingPair || user.Unique || user.Small || user.Large || user.Massive || user.UnitName is not null
                        || user.UnitDefIds is not null || user.Faction is not null || user.Tags is not null || user.TagsAny is not null)
                    && (user.UnitName is null || !string.IsNullOrWhiteSpace(user.UnitName))
                    && (user.UnitDefIds is not { } ids || user.UnitName is null && ids.Length > 0
                        && ids.Distinct().Count() == ids.Length && ids.All(id => package.Units.Any(u => u.Id == id)))
                    && (user.Faction is null || !string.IsNullOrWhiteSpace(user.Faction))
                    && ValidTags(user.Tags) && ValidTags(user.TagsAny), "指令牌使用条件无效");
            }
            Require(PreparationEffect.IsValid(card), $"卡牌「{ContentName.Display(card.Name, card.NameZh)}」的整备效果无效");
            if (card.Preparation?.OtherSideMissionUnits is { } unitIds)
                Require(card.Side == "p1" && card.Preparation is { AgendaKind: "sideMission", MissionId.Length: > 0 }
                    && (card.Preparation.OtherSideMissionVillainUnitDefId is null
                        || card.Preparation.OtherSideMissionVillainUnitDefIds is null)
                    && unitIds.Length > 0 && unitIds.Distinct().Count() == unitIds.Length
                    && unitIds.All(id => package.Units.Any(unit => unit.Id == id && unit.Side == "p1"
                        && unit.Mode is null or "campaign")),
                    $"卡牌「{ContentName.Display(card.Name, card.NameZh)}」的其他支线奖励需要支线议程和指挥官方战役单位");
            if (card.Preparation?.OtherSideMissionRewardCardDefId is { } rewardId)
                Require(card.Side == "p1" && card.Preparation is
                        { AgendaKind: "sideMission", MissionId.Length: > 0, OtherSideMissionUnits: null }
                    && package.Cards.Any(reward => reward.Id == rewardId && reward.Side == "p1"
                        && reward.Preparation?.AgendaKind is null),
                    $"卡牌「{ContentName.Display(card.Name, card.NameZh)}」的其他支线奖励须单独指定一张指挥官方非议程牌");
            if (card.Preparation?.EarnedVillainChoices is not { } choices)
                continue;
            var label = $"卡牌「{ContentName.Display(card.Name, card.NameZh)}」的战役单位选择无效";
            Require(card.Side == "p1" && choices.Length > 0, label);
            foreach (var choice in choices)
                Require(choice is not null && !string.IsNullOrWhiteSpace(choice.Prompt)
                    && (choice.Faction is null || !string.IsNullOrWhiteSpace(choice.Faction))
                    && choice.UnitDefIds is { Length: > 0 } ids && ids.Distinct().Count() == ids.Length
                    && ids.All(id => package.Units.Any(unit => unit.Id == id && unit.Side == "p1"
                        && unit.Mode is null or "campaign" && (choice.Faction is null || unit.Faction == choice.Faction))),
                    label);
        }
        var tokens = Ids(package.Tokens, token => token.Id);
        Require(package.Tokens.All(token => token.Terrain is null or "~" or "x" or "#"), "标记物地形无效");
        Require(package.Tokens.All(token => token.Kind is null or "crate" or "objective" or "terminal"), "标记物 kind 无效");
        Require(package.Tokens.All(token => token.DropOnDamage is null ||
            token.Kind == "objective" && token.DropOnDamage > 0), "标记物掉落伤害门槛无效");
        Require(package.Tokens.All(token => token.AllowVoluntaryDrop is null || token.Kind is "objective" or "terminal"),
            "只有任务标记和终端可设置主动放下规则");
        Require(package.Tokens.All(token => token.EntryCost is null
            || token.EntryCost is { Seat: "p1" or "p2", Points: > 0 } cost
                && (cost.Attribute is null || !string.IsNullOrWhiteSpace(cost.Attribute))), "标记物入格费用无效");
        Require(package.Tokens.All(token => token.EdgeDeploymentSeat is null or "p1" or "p2"), "标记物部署座位无效");
        Require(package.Tokens.All(token => AttackableOptions.Valid(token.Attackable, dice)), "标记物的攻击设置无效");
        Ids(package.Maps, map => map.Id);
        Ids(package.Scenarios, scenario => scenario.Id);

        var tileIds = new HashSet<string>(StringComparer.Ordinal);
        Require(package.Tiles is not null && package.Tiles.All(tile =>
                tile is { W: > 0, H: > 0 } && tileIds.Add(tile.Id)),
            "板块贴图库的编号不能重复，宽和高必须大于 0");

        foreach (var die in package.Dice)
        {
            Require(die.Pool is "attack" or "defense" && die.Faces is { Length: 6 }
                && die.Faces.All(face => face is
                    { Damage: >= 0, Surge: >= 0, Accuracy: >= 0, Block: >= 0, Evade: >= 0, Dodge: >= 0 }),
                $"骰子 {die.Id} 必须定义六个有效骰面");
        }

        foreach (var unit in package.Units)
        {
            Require(unit.Side is null or "" or "p1" or "p2" && unit.Figures is > 0 and <= 200
                && unit.Size is { W: > 0, H: > 0 } && ValidAttack(unit.Attack, diceDefinitions)
                && unit.Defense is not null && unit.Defense.All(dice.Contains)
                && unit.Surges is not null && ValidSurges(unit.Surges, conditions),
                $"单位 {unit.Id} 的座位、棋子或骰子无效");
            Require(unit.AllySpeedBonus is not { } speedBonus
                || !string.IsNullOrWhiteSpace(speedBonus.Tag) && speedBonus.Amount > 0,
                $"单位 {unit.Id} 的友方速度加成须指定标签和正整数加值");
            Require(unit.Mode is null or "skirmish" or "campaign", $"单位 {unit.Id} 的可用模式无效");
            Require(unit.Faction is null || !string.IsNullOrWhiteSpace(unit.Faction), $"单位 {unit.Id} 的阵营编号无效");
            Require(unit.CardId is null || cards.Contains(unit.CardId),
                $"单位 {unit.Id} 找不到卡牌定义 {unit.CardId}");
            Require(unit.Tags is null || unit.Tags.All(tag => !string.IsNullOrWhiteSpace(tag)),
                $"单位 {unit.Id} 的特性标签无效");
            Require(unit.ImmuneToCardEffects is null || unit.ImmuneToCardEffects is { Length: > 0 } immuneCards
                && immuneCards.All(cards.Contains) && immuneCards.Distinct(StringComparer.Ordinal).Count() == immuneCards.Length,
                $"单位 {unit.Id} 的卡牌效果免疫需要已定义且不重复的卡牌编号");
            Require(unit.PrintedName is null || !string.IsNullOrWhiteSpace(unit.PrintedName), $"单位 {unit.Id} 的牌面名称不能为空");
            Require(unit.DeploymentCopies is null or > 0, $"单位 {unit.Id} 的部署牌份数必须为正整数");
            Require(unit.Cost >= 0 && unit.ReinforceCost is null or >= 0, $"单位 {unit.Id} 的部署或增援费用无效");
            Require(unit.MovementCostExemptions is null || unit.MovementCostExemptions.All(cost =>
                cost is "difficultTerrain" or "hostileFigure"), $"单位 {unit.Id} 的移动费用豁免无效");
            Require(ValidAttributes(unit.Attributes, dice), $"单位 {unit.Id} 的属性检定骰无效");
            Require(unit.FixedAttributeSuccesses is null or 0 or 1, $"单位 {unit.Id} 的固定检定成功数必须是 0 或 1");
            Require(unit.Rank is null or "regular" or "elite", $"单位 {unit.Id} 的部署牌等级无效");
            if (unit.Wounded is { } wounded)
            {
                Require(wounded.Health is null or > 0 && wounded.Strain is null or >= 0 && wounded.Speed is null or >= 0
                    && (wounded.Attack is null || ValidAttack(wounded.Attack, diceDefinitions))
                    && (wounded.Defense is null || wounded.Defense.All(dice.Contains))
                    && ValidAttributes(wounded.Attributes, dice)
                    && (wounded.Surges is null || ValidSurges(wounded.Surges, conditions)),
                    $"单位 {unit.Id} 的负伤面无效");
            }
        }

        foreach (var map in package.Maps)
        {
            ValidateMap(map, $"地图 {map.Id}", dice);
            ValidateGeometryReferences(map, units, tokens);
        }

        var maps = package.Maps.ToDictionary(map => map.Id);
        foreach (var scenario in package.Scenarios)
        {
            var map = scenario.MapId is not null ? maps.GetValueOrDefault(scenario.MapId) : null;
            if (map is null)
            {
                throw new InvalidDataException($"场景 {scenario.Id} 找不到地图");
            }

            Require((scenario.AttackOverrides ?? []).All(rule =>
                rule is { UnitDefId: not null, Seat: null or "p1" or "p2" } && units.Contains(rule.UnitDefId)
                && ValidAttack(rule.Attack, diceDefinitions, attackOnly: rule.Unarmed)
                && (!rule.Unarmed || rule.Attack is { Type: "melee", Reach: null or 1, DiceChoice: null, Dice.Length: 2 })
                && (rule.Surges is null || ValidSurges(rule.Surges, conditions))
                && (rule.Tracker is null || !string.IsNullOrWhiteSpace(rule.Tracker.Id))),
                $"场景 {scenario.Id} 的攻击定义无效");

            Require((scenario.AttackRedirects ?? []).All(rule =>
                    rule is { UnitDefId: not null, Strain: > 0 } && units.Contains(rule.UnitDefId)),
                $"场景 {scenario.Id} 的攻击转移规则无效");

            Require(scenario.Tokens is not null && scenario.Tokens.All(token =>
                    token is not null && tokens.Contains(token.DefId) && InMap(map, token.X, token.Y)
                    && AttackableOptions.Valid(token.Attackable, dice))
                && scenario.Zones is not null && scenario.Zones.All(zone => zone?.Seat is "p1" or "p2"
                    && zone.Cells is not null && zone.Cells.All(cell =>
                        cell is { Length: 2 } && InMap(map, cell[0], cell[1]))),
                $"场景 {scenario.Id} 的标记物或部署区无效");
            Require((!scenario.AlternateDeployment || scenario.Script is null && scenario.HasSkirmishZones())
                && scenario.Zones.All(zone => zone.DeployCells is not { } cells || cells.Length > 0 && scenario.Script is null
                    && cells.All(cell => cell is [var x, var y] && IsPlayableCell(map, x, y))),
                $"场景 {scenario.Id} 的 alternateDeployment 或 deployCells 无效");

            foreach (var part in scenario.Tokens!.Where(t => t.AttackTargetRef is not null))
            {
                var targets = scenario.Tokens!.Where(t => t.Ref == part.AttackTargetRef).ToArray();
                var definition = package.Tokens.Single(t => t.Id == part.DefId);
                Require(!string.IsNullOrWhiteSpace(part.AttackTargetRef)
                    && targets is [{ AttackTargetRef: null } target]
                    && PackageEndpoints.IsPublicToken(target) && PackageEndpoints.IsPublicToken(part)
                    && AttackableOptions.Read(part.Attackable, definition.Attackable) is null,
                    $"场景 {scenario.Id} 的附加目标格须指向唯一公开主标记，且自身不能另有生命");
            }

            Require(SkirmishRegions.Valid(scenario, package.Maps.Single(map => map.Id == scenario.MapId)),
                $"场景 {scenario.Id} 的 regions 需要唯一编号、名字和有效格子，编号不能用 zone. 开头或板块编号，也不能和剧本同时使用");
            Require(SkirmishTrackers.Valid(scenario, package.Tokens.Select(token => token.Id).ToHashSet()),
                $"场景 {scenario.Id} 的 trackers 需要唯一编号、名字和非负初始值，编号不能和胜利分等预设计数器重复，也不能和剧本同时使用。bonus 要求 perSeat，per 用 all 或 region 选棋子或标记物，points 和 tiers 二选一。"
                + "controlledTokenDefIds 须是包内标记，perSeat 为 true、value 为 0，不能和 bonus 同时使用");
            EffectValidation.ValidateBonus(package, scenario);
            Require(scenario.Tokens!.All(token => token.Zone is null
                    || token.Zone is "p1" or "p2" && scenario.HasSkirmishZones() && scenario.Script is null && token.Audience is null or "all"),
                $"场景 {scenario.Id} 的标记 zone 须填 p1 或 p2，场景要有双方部署区，且不能和剧本同时使用");
            Require(SkirmishCarry.Valid(scenario, package.Tokens.Select(token => token.Id).ToHashSet()),
                $"场景 {scenario.Id} 的 carry 无效。标记须在包内且只属于一条规则，limit、baseSize 和 noAttackBaseSize 为正数，不能和计分标记或剧本同时使用");
            ValidateSkirmishTokens(package, scenario, map);
            Require(SkirmishDoors.Valid(scenario, map, package.Dice.Select(die => die.Id).ToHashSet()),
                $"场景 {scenario.Id} 的 doors 无效。编号不能重复，每条门边只能属于一扇门，也不能和剧本同时使用");

            if (scenario.SkirmishHazard is { } hazard)
            {
                var definition = package.Tokens.FirstOrDefault(t => t.Id == hazard.TokenDefId);
                var placed = scenario.Tokens!.Where(t => t.DefId == hazard.TokenDefId).ToArray();
                Require(scenario.HasSkirmishZones() && hazard is { Damage: > 0, Movement: > 0, DefeatPoints: > 0 }
                    && hazard.TokenDefId != scenario.SkirmishControl?.TokenDefId
                    && hazard.TokenDefId != scenario.SkirmishDelivery?.TokenDefId
                    && definition?.Attackable is { RetainOnDefeat: false } && placed.Length > 0
                    && placed.All(t => PackageEndpoints.IsPublicToken(t) && t.FaceUp != false
                        && AttackableOptions.Read(t.Attackable, definition.Attackable) is { RetainOnDefeat: false }),
                    $"场景 {scenario.Id} 的遭遇战危险标记需要可摧毁的公开标记和正数伤害、移动及分值");
                Require(hazard.DeployRegionId is null || scenario.Regions?.Any(r => r.Id == hazard.DeployRegionId) == true,
                    $"场景 {scenario.Id} 的遭遇战增援区域「{hazard.DeployRegionId}」不存在");
            }

            if (scenario.SkirmishDelivery is { } delivery)
                Require(delivery.Points > 0 && delivery.SpeedPenalty >= 0 && scenario.HasSkirmishZones()
                    && delivery.TokenDefId != scenario.SkirmishControl?.TokenDefId
                    && package.Tokens.Any(t => t.Id == delivery.TokenDefId && t.Kind == "objective")
                    && scenario.Tokens!.Any(t => t.DefId == delivery.TokenDefId && PackageEndpoints.IsPublicToken(t)),
                    $"场景 {scenario.Id} 的遭遇战运送计分无效");

            if (scenario.SkirmishControl is { } control)
                Require(scenario.Tokens!.Any(t => t.DefId == control.TokenDefId && PackageEndpoints.IsPublicToken(t))
                    && control.Points > 0 && control.BackPoints is null or >= 0
                    && (control.Markers is not { } supply || control.BackPoints is null && supply.Count > 0
                        && !string.IsNullOrWhiteSpace(supply.InitiativeLabel)
                        && !string.IsNullOrWhiteSpace(supply.OpponentLabel)
                        && supply.InitiativeLabel != supply.OpponentLabel),
                    $"场景 {scenario.Id} 的遭遇战标记控制计分无效");
        }

        var scenarios = package.Scenarios.ToDictionary(s => s.Id);
        foreach (var scenario in package.Scenarios)
            if (scenario.SkirmishMissionDecks is { } decks)
                Require(decks.Count == 2 && decks.ContainsKey("p1") && decks.ContainsKey("p2")
                    && decks.Values.All(pool => pool is { Length: > 0 } && pool.Distinct().Count() == pool.Length
                        && pool.All(id => id is not null && scenarios.TryGetValue(id, out var selected)
                            && selected.HasSkirmishZones())),
                    $"场景 {scenario.Id} 的遭遇战任务牌堆无效。双方各需一份不重复的场景列表，每个场景须有双方部署区");

        StoryValidation.Validate(package, maps);
        foreach (var scenario in package.Scenarios)
            foreach (var stage in scenario.Script?.MapStages ?? [])
                ValidateGeometryReferences(stage.Map, units, tokens);
        EffectValidation.Validate(package, diceDefinitions);
    }

    internal static void ValidateMap(MapDef map, string label, HashSet<string> dice)
    {
        Require(map.Width is > 0 and <= 256 && map.Height is > 0 and <= 256
            && map.Terrain is not null && map.Terrain.Length == map.Height
            && map.Terrain.All(row => row?.Length == map.Width && row.All(cell => ".~#x_".Contains(cell))),
            $"{label} 的尺寸或地形无效");
        if (map.TileCells is { } tiles)
        {
            var occupied = new HashSet<(int, int)>();
            Require(tiles.Count > 0 && tiles.All(pair => !string.IsNullOrWhiteSpace(pair.Key)
                && pair.Value is { Length: > 0 } cells && cells.All(cell =>
                    cell is [var x, var y] && IsPlayableCell(map, x, y) && occupied.Add((x, y)))),
                $"{label} 的板块名、占格无效或格子重复");
        }
        Require(map.InteriorCells is null || map.InteriorCells.All(cell =>
            cell is [var x, var y] && IsPlayableCell(map, x, y)), $"{label} 的室内格无效");
        Require(map.LookoutCells is null || map.LookoutCells.All(cell =>
            cell is [var x, var y] && IsPlayableCell(map, x, y)), $"{label} 的瞭望格无效");
        Require(map.Images is not null && map.Images.All(image =>
                image is { W: > 0, H: > 0, Rotation: null or 0 or 90 or 180 or 270 }),
            $"{label} 的贴图宽和高必须大于 0，旋转只支持 0、90、180、270 度");
        Ids(map.Edges, edge => edge.Id);
        Require(map.Edges.All(edge => ValidEdge(edge, map, dice)), $"{label} 的边无效");
        ValidateGeometry(map, label);
    }

    internal static HashSet<string> Ids<T>(T[] items, Func<T, string> getId)
    {
        if (items is null)
        {
            throw new InvalidDataException("内容包缺少定义列表");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            Require(item is not null && !string.IsNullOrWhiteSpace(getId(item)) && ids.Add(getId(item)),
                "定义编号不能为空或重复");
        }

        return ids;
    }

    private static bool ValidEdge(EdgeDef edge, MapDef map, HashSet<string> dice)
    {
        var match = EdgeId().Match(edge.Id);
        if (!match.Success || !int.TryParse(match.Groups[2].Value, out var x)
            || !int.TryParse(match.Groups[3].Value, out var y)
            || edge.Kind is not ("wall" or "door" or "blocking" or "impassable"))
        {
            return false;
        }

        if (edge.Kind == "door"
            ? !AttackableOptions.Valid(edge.Attackable, dice) || edge.OpenSeats?.All(StoryValidation.IsSeat) == false
            : edge.Attackable is not null || edge.Locked is not null || edge.OpenSeats is not null)
            return false;

        return match.Groups[1].Value == "h" ? x < map.Width && y <= map.Height : x <= map.Width && y < map.Height;
    }

    internal static bool IsPlayableCell(MapDef map, int x, int y) => InMap(map, x, y) && map.Terrain[y][x] != '_';

    internal static bool InMap(MapDef map, int x, int y) => x >= 0 && y >= 0 && x < map.Width && y < map.Height;
}
