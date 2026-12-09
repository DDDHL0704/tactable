using System.Text.Json;
using System.Text.RegularExpressions;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Storage;

namespace Tactable.Server.Content;

internal static partial class PackageValidation
{
    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,79}\z")]
    private static partial Regex PackageId();

    [GeneratedRegex(@"\A([hv]):([0-9]+),([0-9]+)\z")]
    private static partial Regex EdgeId();

    private static readonly HashSet<string> EffectTimings = [
        "round.start", "activation.start", "action.after", "attack.declare", "attack.roll", "attack.after",
        "figure.defeated", "activation.end", "round.status", "round.end", "mission.end", "campaign.settle"];
    // 这是 P0 只冻结数据契约的操作集合。执行器由后续包接线，未知操作在导入时拒绝，
    // 这样内容包不会在服务器上悄悄声明尚未实现的规则能力。
    private static readonly HashSet<string> EffectOperations = [
        "damage", "strain", "recover", "applyCondition", "removeCondition", "defeat",
        "addDie", "removeDie", "rerollDie", "modifyRoll", "pierce", "replaceDie",
        "blast", "cleave", "move", "extraMovement", "extraAttack", "extraAction",
        "choose", "if", "sequence", "markOnce", "exhaust", "discard", "draw", "reveal", "resource",
        // 这三项目前只校验形状，不能在 P0 中触发骰子、检定或费用计算。
        "roll", "test", "modifyCost"];
    private static readonly HashSet<string> ConditionTypes = [
        "all", "any", "not", "compare", "tag", "phase", "round", "distance", "lineOfSight",
        "figureState", "cardState", "counter", "missionEvent", "storyVariable"];
    private static readonly HashSet<string> ConditionOperators = ["eq", "neq", "gt", "gte", "lt", "lte", "in"];
    private static readonly HashSet<string> TargetKinds = [
        "self", "ally", "enemy", "attacker", "target", "adjacent", "range", "region", "tag", "random", "playerChoice"];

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

    public static void Validate(PackageDef package)
    {
        Require(package.Id is not null && PackageId().IsMatch(package.Id)
            && !string.IsNullOrWhiteSpace(package.Name) && package.Version >= 1,
            "内容包编号、名称或版本无效");
        Require(package.Settings?.Geometry?.Diagonal is null or "oneRoute" or "bothRoutes", "斜走设置无效");
        var dice = Ids(package.Dice, die => die.Id);
        Ids(package.Conditions, condition => condition.Id);
        Ids(package.Units, unit => unit.Id);
        Ids(package.Cards, card => card.Id);
        Require(package.Cards.All(card => card.Preparation?.HeroMods?.Activation is null or "extra" or "rotatingExtra"),
            "英雄激活标记补偿无效");
        var tokens = Ids(package.Tokens, token => token.Id);
        Require(package.Tokens.All(token => token.Kind is null or "crate"), "标记物 kind 无效");
        Require(package.Tokens.All(token => token.Attackable is null or { Health: > 0 }), "标记物生命值必须大于零");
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
                && unit.Size is { W: > 0, H: > 0 } && unit.Attack?.Type is "melee" or "ranged"
                && unit.Attack.Dice is not null && unit.Attack.Dice.All(dice.Contains)
                && unit.Defense is not null && unit.Defense.All(dice.Contains) && unit.Surges is not null,
                $"单位 {unit.Id} 的座位、棋子或骰子无效");
            Require(unit.Cost >= 0 && unit.ReinforceCost is null or >= 0, $"单位 {unit.Id} 的部署或增援费用无效");
            Require(ValidAttributes(unit.Attributes, dice), $"单位 {unit.Id} 的属性检定骰无效");
            if (unit.Wounded is { } wounded)
            {
                Require(wounded.Health is null or > 0 && wounded.Strain is null or >= 0 && wounded.Speed is null or >= 0
                    && (wounded.Attack is null || wounded.Attack is { Type: "melee" or "ranged", Dice: { } attackDice }
                        && attackDice.All(dice.Contains))
                    && (wounded.Defense is null || wounded.Defense.All(dice.Contains))
                    && ValidAttributes(wounded.Attributes, dice)
                    && (wounded.Surges is null || wounded.Surges.All(surge => surge is not null)),
                    $"单位 {unit.Id} 的负伤面无效");
            }
        }

        foreach (var map in package.Maps)
            ValidateMap(map, $"地图 {map.Id}");

        var maps = package.Maps.ToDictionary(map => map.Id);
        foreach (var scenario in package.Scenarios)
        {
            var map = scenario.MapId is not null ? maps.GetValueOrDefault(scenario.MapId) : null;
            if (map is null)
            {
                throw new InvalidDataException($"场景 {scenario.Id} 找不到地图");
            }

            Require(scenario.Tokens is not null && scenario.Tokens.All(token =>
                    token is not null && tokens.Contains(token.DefId) && InMap(map, token.X, token.Y)
                    && AttackableOptions.Valid(token.Attackable))
                && scenario.Zones is not null && scenario.Zones.All(zone => zone?.Seat is "p1" or "p2"
                    && zone.Cells is not null && zone.Cells.All(cell =>
                        cell is { Length: 2 } && InMap(map, cell[0], cell[1]))),
                $"场景 {scenario.Id} 的标记物或部署区无效");
        }

        StoryValidation.Validate(package, maps);
        ValidateEffects(package);
    }

    private static void ValidateEffects(PackageDef package)
    {
        if (package.Effects is null)
            return;

        Ids(package.Effects, effect => effect.Id);
        var units = package.Units.Select(unit => unit.Id).ToHashSet(StringComparer.Ordinal);
        var cards = package.Cards.Select(card => card.Id).ToHashSet(StringComparer.Ordinal);
        var conditions = package.Conditions.Select(condition => condition.Id).ToHashSet(StringComparer.Ordinal);
        var scenarios = package.Scenarios.Select(scenario => scenario.Id).ToHashSet(StringComparer.Ordinal);
        var storybooks = package.Storybooks.Select(book => book.Id).ToHashSet(StringComparer.Ordinal);
        var missions = package.Storybooks.SelectMany(book => book.Missions ?? []).Select(mission => mission.Id)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var effect in package.Effects)
        {
            Require(effect.SchemaVersion == 1 && effect.Mode is "passive" or "triggered" or "activated" or "replacement" or "script"
                && effect.Timing is { Length: > 0 } && effect.Timing.All(EffectTimings.Contains)
                && effect.Operations is { Length: > 0 } && effect.Operations.All(operation =>
                    operation is not null && EffectOperations.Contains(operation.Type)),
                $"效果 {effect.Id} 的版本、模式、时点或操作无效");
            Require(effect.Source is { Kind: not null and not "", Ref: not null and not "" } && (effect.Source.Kind switch
            {
                "unit" => units.Contains(effect.Source.Ref),
                "card" => cards.Contains(effect.Source.Ref),
                "condition" => conditions.Contains(effect.Source.Ref),
                "scenario" => scenarios.Contains(effect.Source.Ref),
                "storybook" => storybooks.Contains(effect.Source.Ref),
                "mission" => missions.Contains(effect.Source.Ref),
                _ => false
            }), $"效果 {effect.Id} 的来源引用无效");
            Require(effect.Visibility is null or "owner" or "all" or "p1" or "p2"
                && effect.Fallback is null or "choice" or "manual"
                && (effect.Limits?.PerRound is null or > 0) && (effect.Limits?.PerActivation is null or > 0)
                && (effect.Limits?.PerTask is null or > 0), $"效果 {effect.Id} 的可见范围、兜底或次数限制无效");
            if (effect.Target is { } target)
                Require(TargetKinds.Contains(target.Kind) && target.Range is null or >= 0
                    && target.Limit is null or > 0 && target.Seat is null or "p1" or "p2",
                    $"效果 {effect.Id} 的目标无效");
            if (effect.Choices is { } choices)
                Require(choices.All(choice => choice is { Id.Length: > 0, Prompt.Length: > 0, OptionIds.Length: > 0 }
                    && choice.OptionIds.Distinct(StringComparer.Ordinal).Count() == choice.OptionIds.Length),
                    $"效果 {effect.Id} 的选项无效");
            if (effect.Conditions is { } expression)
                ValidateCondition(expression, effect.Id, 0);

            ValidateOperations(effect.Operations, effect.Id, 0);
        }
    }

    private static void ValidateOperations(EffectOp[] operations, string effectId, int depth)
    {
        Require(depth <= 8 && operations.Length is > 0 and <= 32,
            $"效果 {effectId} 的操作序列过长或嵌套过深");
        foreach (var operation in operations)
        {
            Require(operation is not null && EffectOperations.Contains(operation.Type),
                $"效果 {effectId} 的操作无效");
            if (operation is null)
                continue;
            var args = operation.Arguments ?? [];
            switch (operation.Type)
            {
                case "sequence":
                    Require(TryArray(args, "operations", out var sequence),
                        $"效果 {effectId} 的 sequence 缺少 operations");
                    ValidateOperations(sequence, effectId, depth + 1);
                    break;
                case "if":
                    Require(args.TryGetValue("condition", out var condition)
                        && condition.ValueKind == JsonValueKind.Object,
                        $"效果 {effectId} 的 if 缺少 condition");
                    if (condition.ValueKind == JsonValueKind.Object)
                    {
                        var expression = condition.Deserialize<ConditionExpr>(Database.Json);
                        Require(expression is not null, $"效果 {effectId} 的 if condition 无效");
                        if (expression is not null)
                            ValidateCondition(expression, effectId, depth + 1);
                    }
                    ValidateSequenceArgument(args, "then", effectId, depth);
                    if (args.ContainsKey("else"))
                        ValidateSequenceArgument(args, "else", effectId, depth);
                    break;
                case "roll":
                    Require(HasValue(args, "dice") && StringValue(args, "storeAs") is { Length: > 0 }
                        && VisibilityValue(args),
                        $"效果 {effectId} 的 roll 数据形状无效");
                    break;
                case "test":
                    Require(StringValue(args, "attribute") is { Length: > 0 }
                        && HasValue(args, "target")
                        && NumberOrValue(args, "difficulty")
                        && OptionalSequenceArgument(args, "onSuccess", effectId, depth)
                        && OptionalSequenceArgument(args, "onFailure", effectId, depth),
                        $"效果 {effectId} 的 test 数据形状无效");
                    break;
                case "modifyCost":
                    Require(StringValue(args, "costKind") is { Length: > 0 }
                        && HasValue(args, "target") && NumberOrValue(args, "delta")
                        && NumberOrValue(args, "limit"),
                        $"效果 {effectId} 的 modifyCost 数据形状无效");
                    break;
            }
        }
    }

    private static void ValidateSequenceArgument(Dictionary<string, JsonElement> args, string key,
        string effectId, int depth)
    {
        Require(TryArray(args, key, out var operations), $"效果 {effectId} 的 if 分支无效");
        ValidateOperations(operations, effectId, depth + 1);
    }

    private static bool OptionalSequenceArgument(Dictionary<string, JsonElement> args, string key,
        string effectId, int depth)
    {
        if (!args.ContainsKey(key))
            return true;
        if (!TryArray(args, key, out var operations))
            return false;
        ValidateOperations(operations, effectId, depth + 1);
        return true;
    }

    private static bool TryArray(Dictionary<string, JsonElement> args, string key, out EffectOp[] operations)
    {
        operations = [];
        if (!args.TryGetValue(key, out var value) || value.ValueKind != JsonValueKind.Array)
            return false;

        try
        {
            operations = value.Deserialize<EffectOp[]>(Database.Json) ?? [];
            return operations.Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool HasValue(Dictionary<string, JsonElement> args, string key) =>
        args.TryGetValue(key, out var value) && value.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined;

    private static string? StringValue(Dictionary<string, JsonElement> args, string key) =>
        args.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static bool NumberOrValue(Dictionary<string, JsonElement> args, string key) =>
        !args.ContainsKey(key) || HasValue(args, key);

    private static bool VisibilityValue(Dictionary<string, JsonElement> args) =>
        !args.TryGetValue("visibility", out var value)
        || value.ValueKind == JsonValueKind.String && value.GetString() is "owner" or "all" or "p1" or "p2";

    private static void ValidateCondition(ConditionExpr expression, string effectId, int depth)
    {
        Require(depth <= 24 && ConditionTypes.Contains(expression.Type), $"效果 {effectId} 的条件类型无效或嵌套过深");
        Require(expression.Type != "compare" || ConditionOperators.Contains(expression.Operator ?? ""),
            $"效果 {effectId} 的比较运算符无效");
        Require(expression.Seat is null or "p1" or "p2" && expression.Round is null or >= 1
            && expression.Distance is null or >= 0
            && (expression.All is null || expression.All.Length > 0)
            && (expression.Any is null || expression.Any.Length > 0), $"效果 {effectId} 的条件字段无效");
        foreach (var child in (expression.All ?? []).Concat(expression.Any ?? []))
            ValidateCondition(child, effectId, depth + 1);
        if (expression.Not is { } negated)
            ValidateCondition(negated, effectId, depth + 1);
    }

    internal static void ValidateMap(MapDef map, string label)
    {
        Require(map.Width is > 0 and <= 256 && map.Height is > 0 and <= 256
            && map.Terrain is not null && map.Terrain.Length == map.Height
            && map.Terrain.All(row => row?.Length == map.Width && row.All(cell => ".~#x_".Contains(cell))),
            $"{label} 的尺寸或地形无效");
        Require(map.Images is not null && map.Images.All(image =>
                image is { W: > 0, H: > 0, Rotation: null or 0 or 90 or 180 or 270 }),
            $"{label} 的贴图宽和高必须大于 0，旋转只支持 0、90、180、270 度");
        Ids(map.Edges, edge => edge.Id);
        Require(map.Edges.All(edge => ValidEdge(edge, map)), $"{label} 的边无效");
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

    private static bool ValidEdge(EdgeDef edge, MapDef map)
    {
        var match = EdgeId().Match(edge.Id);
        if (!match.Success || !int.TryParse(match.Groups[2].Value, out var x)
            || !int.TryParse(match.Groups[3].Value, out var y)
            || edge.Kind is not ("wall" or "door" or "blocking"))
        {
            return false;
        }

        if (edge.Kind == "door" ? edge.Attackable is { Health: <= 0 } : edge.Attackable is not null || edge.Locked is not null)
            return false;

        return match.Groups[1].Value == "h" ? x < map.Width && y <= map.Height : x <= map.Width && y < map.Height;
    }

    internal static bool IsPlayableCell(MapDef map, int x, int y) => InMap(map, x, y) && map.Terrain[y][x] != '_';

    internal static bool InMap(MapDef map, int x, int y) => x >= 0 && y >= 0 && x < map.Width && y < map.Height;
}
