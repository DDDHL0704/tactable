using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules;

internal static class SkirmishRoster
{
    private sealed record Deployment(string Name, string? Faction, string? Rank, bool Unique, int Cost);

    internal static bool HasUpgrade(RuleBatchContext rules, string seat, Func<SkirmishUpgradeDef, bool> matches)
    {
        var play = rules.Board.Zones.Find(zone => zone.Id == $"{seat}-play" && !zone.Disabled);
        return play is not null && play.Cards.Any(card => card.FaceUp && !card.Disabled && card.SecretOwner is null
            && card.DefId is { } id && rules.Room.Package.Cards.FirstOrDefault(c => c.Id == id)?.SkirmishUpgrade is { } upgrade
            && matches(upgrade));
    }

    // 规则参考手册第 4 页，一支军队只有一个阵营。混编时外援不改变阵营，以授权混编的升级牌或单位写明的本方为准。
    // 已被击败的部署组也算，免得只剩外援时阵营跟着变。
    internal static string? Affiliation(RuleBatchContext rules, string seat)
    {
        var package = rules.Room.Package;
        var units = rules.Board.Groups.Where(g => g.Owner == seat && !g.IsCompanion)
            .Select(g => package.Units.Single(unit => unit.Id == g.UnitDefId)).ToArray();
        // 授权牌本身也是部署牌。即使所有棋子都是外援，阵营仍取授权方。
        var upgrades = rules.Board.Zones.Where(zone => zone.Id == $"{seat}-play" && !zone.Disabled)
            .SelectMany(zone => zone.Cards).Where(card => card.FaceUp && !card.Disabled && card.SecretOwner is null)
            .Select(card => package.Cards.FirstOrDefault(def => def.Id == card.DefId)?.SkirmishUpgrade)
            .OfType<SkirmishUpgradeDef>().ToArray();
        var deployments = units.Select(unit => unit.Faction).Concat(upgrades.Select(u => u.Faction)).OfType<string>().ToArray();
        var factions = deployments.Distinct().ToArray();
        if (factions.Length == 1)
            return factions[0];
        return AuthorizedHome(upgrades, deployments) ?? factions.FirstOrDefault(home => (package.Effects ?? []).Any(effect => effect.Source.Kind == "unit"
                && units.Any(unit => unit.Id == effect.Source.Ref && unit.Faction == home)
                && effect.Operations.Any(op => op.Type == "validateRoster" && op.Arguments?["faction"].GetString() == home)));
    }

    private static string? AuthorizedHome(IEnumerable<SkirmishUpgradeDef> upgrades, string[] deployments) =>
        upgrades.FirstOrDefault(u => u.Allies is { } allies
            && deployments.All(f => f == u.Faction || f == allies.Faction)
            && deployments.Count(f => f == allies.Faction) <= allies.Limit)?.Faction;

    // 同伴和没有阵营的单位不是外援，不占名额。
    internal static string? MixedUnitProblem(RuleBatchContext rules, string seat, EffectOp rule)
    {
        T? Arg<T>(string name) => rule.Arguments!.TryGetValue(name, out var value) ? value.Deserialize<T>(Database.Json) : default;
        var package = rules.Room.Package;
        var faction = Arg<string>("faction");
        var foreign = rules.Board.Groups.Where(group => group.Owner == seat && !group.IsCompanion)
            .Select(group => package.Units.Single(unit => unit.Id == group.UnitDefId))
            .Where(unit => unit.Faction is not null && unit.Faction != faction).ToArray();
        if (Arg<string>("allowedFaction") is { } allowed && foreign.Any(unit => unit.Faction != allowed))
            return "异阵营小组必须属于允许的阵营";
        if (Arg<string[]>("tags") is { } tags && foreign.Any(unit => !(unit.Tags ?? []).Intersect(tags).Any()))
            return "异阵营小组必须带有允许的标签";
        var limit = Arg<int>("maxGroups");
        if (foreign.Length > limit)
            return $"异阵营小组不能超过 {limit} 组";

        // 不生成棋子的升级牌在所属方场上区，和部署组分别校验。
        if (Arg<string[]>("forbiddenPlayDecks") is not { } decks)
            return null;
        var forbidden = package.Cards.Where(card => decks.Contains(card.Deck)).Select(card => card.Id).ToHashSet();
        return rules.Board.Zones.Any(zone => zone.Owner == seat && zone.Kind == "play" && !zone.Disabled
            && zone.Cards.Any(card => card.FaceUp && card.SecretOwner is null && !card.Disabled
                && card.DefId is { } id && forbidden.Contains(id)))
            ? "本方场上有阵容规则不允许的卡牌" : null;
    }

    internal static string? PrepareReason(RoomState room, string seat)
    {
        if (room.Seats.Values.Any(s => s.PlayerId is null))
            return "请等待双方入座";
        if (!room.Board.Groups.Any(group => group.Owner == seat))
            return null;

        // 确认前只检查本席，不能从按钮状态推断对方的组军进度。
        try
        {
            Validate(new(room, room.Board, seat, null, new(), new(SkirmishOpening.Prepare), preview: true), seat);
            return null;
        }
        catch (OperationError error)
        {
            return error.Message;
        }
    }

    internal static int Validate(RuleBatchContext rules, string seat)
    {
        var package = rules.Room.Package;
        var board = rules.Board;
        var label = rules.Room.Seats[seat].Label;
        var units = board.Groups.Where(g => g.Owner == seat && !g.IsCompanion)
            .Select(g => package.Units.Single(unit => unit.Id == g.UnitDefId)).ToArray();
        if (units.Length == 0 || units.Any(unit => unit.HasDeploymentCard == false || unit.Cost < 0))
            throw new OperationError($"{label} 需使用有部署牌和费用的单位");

        var cards = package.Cards.ToDictionary(card => card.Id);
        ZoneState Zone(string kind) => board.Zones.Single(zone => zone.Id == $"{seat}-{kind}");
        var deployments = units.Select(unit => new Deployment(unit.Name, unit.Faction, unit.Rank, unit.Unique, unit.Cost)).ToList();
        var upgrades = new List<SkirmishUpgradeDef>();
        var assigned = new HashSet<string>();
        foreach (var card in Zone("play").Cards)
        {
            if (card.DefId is null || cards[card.DefId].SkirmishUpgrade is not { } upgrade)
                throw new OperationError($"{label} 开场场上区只能放遭遇战升级牌");
            var definition = cards[card.DefId];
            if (!card.FaceUp || card.Disabled || card.SecretOwner is not null)
                throw new OperationError($"{label} 的升级牌必须公开生效");
            if (upgrade.AllowedArmyUnitIds is { } allowed && units.Any(unit => !allowed.Contains(unit.Id)))
                throw new OperationError($"{label} 的部署组不符合升级牌「{ContentName.Display(definition.Name, definition.NameZh)}」的组军名单");
            if (upgrade.RequiredUnitId is { } id)
            {
                if (!units.Any(unit => unit.Id == id))
                    throw new OperationError($"{label} 缺少专属升级牌指定的部署单位");
                if (!assigned.Add(id))
                    throw new OperationError($"{label} 同一单位只能使用一张专属升级牌");
            }
            upgrades.Add(upgrade);
            deployments.Add(new(definition.Name, upgrade.Faction, upgrade.Rank, upgrade.Unique, definition.Cost!.Value));
        }
        if (upgrades.Any(u => u.UniqueArmy) && deployments.Any(d => !d.Unique))
            throw new OperationError($"{label} 的部署牌必须全部独特");
        SkirmishAttachments.Validate(rules, seat, beforeDeployment: true);
        var cost = deployments.Sum(d => (long)d.Cost);
        if (cost > 40)
            throw new OperationError($"{label} 的部署总费用不能超过 40");

        // 规则参考手册第 4、8、25 页。独特牌按主名称计，普通和精英分别计数。
        foreach (var group in deployments.GroupBy(d => d.Unique
            ? d.Name.Split([',', '，'], 2)[0].TrimStart('•', ' ').TrimEnd() : d.Name))
        {
            if (group.Any(d => d.Unique) && group.Count() > 1
                || group.Count(d => d.Rank == "elite") > 2 || group.Count(d => d.Rank != "elite") > 4)
                throw new OperationError($"{label} 的同名部署牌超过份数上限");
        }

        var factions = deployments.Select(d => d.Faction).OfType<string>().Distinct().ToArray();
        // 单位自带的混编规则，只算本方已建组且阵营相符的。
        var mixes = (package.Effects ?? []).Where(effect => effect.Source.Kind == "unit" && effect.Conditions is null
                && effect.Mode == "triggered" && effect.Timing.Contains(RuleTiming.SkirmishSetupComplete))
            .SelectMany(effect => effect.Operations.Where(op => op.Type == "validateRoster" && units.Any(unit =>
                unit.Id == effect.Source.Ref && unit.Faction == op.Arguments?["faction"].GetString()))).ToArray();
        // 升级牌也算部署牌。按单张授权核对完整阵容，不能借外援继续引入第三个阵营。
        if (factions.Length > 1 && AuthorizedHome(upgrades, deployments.Select(d => d.Faction).OfType<string>().ToArray()) is null
            && !mixes.Any(op => deployments.Skip(units.Length)
                .All(card => card.Faction is null || card.Faction == op.Arguments!["faction"].GetString())))
            throw new OperationError($"{label} 的部署牌需要同一阵营");
        // 组数、标签也在这里核对。等摆完再报的话，对手放不下最后一枚棋子，这一局就卡住了。
        if (mixes.Select(op => MixedUnitProblem(rules, seat, op)).OfType<string>().FirstOrDefault() is { } problem)
            throw new OperationError($"{label} 的{problem}");

        // 对手只能得知牌堆未通过，不能据报错试探重复牌或费用。
        OperationError DeckError(string reason) => new(seat == rules.Seat ? $"{label} {reason}" : $"{label} 的指令牌堆未通过检查");
        var deck = Zone("deck");
        if (deck.Disabled || deck.Cards.Count != 15 || Zone("hand") is { Disabled: true } or { Cards.Count: > 0 }
            || Zone("discard").Cards.Count != 0 || deck.Cards.Any(card => card.Disabled || card.DefId is null
                || card.SecretOwner is { } owner && owner != seat || cards[card.DefId] is not { Deck: "command", Cost: >= 0 }))
            throw DeckError("须准备 15 张有费用的指令牌，手牌和弃牌区须为空");
        var commands = deck.Cards.Select(card => cards[card.DefId!]).ToArray();
        var budget = 15 + upgrades.Sum(u => (long)u.CommandCostBonus);
        if (commands.Sum(card => (long)card.Cost!.Value) > budget)
            throw DeckError($"的指令牌总费用不能超过 {budget}");
        foreach (var copies in commands.GroupBy(card => card.Name).Where(group => group.Count() > 1))
        {
            if (copies.Any(card => card.CommandLimit is null))
                throw DeckError("的重复指令牌缺少牌面份数上限");
            if (copies.Count() > copies.Min(card => card.CommandLimit))
                throw DeckError("的同名指令牌超过牌面份数上限");
        }
        return (int)cost;
    }
}
