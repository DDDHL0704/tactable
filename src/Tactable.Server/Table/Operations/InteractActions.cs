using System.Security.Cryptography;
using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed record InteractionState
{
    public HashSet<string> ExhaustedCardIds { get; init; } = [];
    public Dictionary<string, Dictionary<string, int>> RetainedSuccesses { get; init; } = [];
    public List<InteractionRoll> Tests { get; init; } = [];
}

internal sealed record InteractionRoll(string RollId, string TargetId, string RuleId, int Seed,
    RollDie[] Dice, int Required, int Rolled, int Retained, bool Passed);

internal sealed partial class BoardActions
{
    private const string InteractionChoice = "interact.choose";
    private const string InteractWithToken = "token.interact";
    private const string ClaimSupply = "token.claimSupply";
    private const string OpenDoor = "door.open";

    private sealed record InteractionSelection(string FigureId, AttackTarget Target, string RuleId);
    private sealed record InteractionCandidate(AttackTarget Target, InteractionRule Rule, string Label);

    internal RuleBatchContext? Rules { private get; init; }
    private RuleBatchContext InteractionBatch => Rules ?? throw new OperationError("当前操作没有规则批次");

    internal static void RegisterInteractionHooks(RuleHooks hooks) =>
        hooks.RegisterChoice(InteractionChoice, (context, option, data) =>
        {
            var choices = data!.Value.Deserialize<InteractionSelection[]>(Database.Json)!;
            var selected = choices[int.Parse(option, System.Globalization.CultureInfo.InvariantCulture)];
            var actions = new BoardActions(context.Room, context.Board, context.Seat, default) { Rules = context };
            actions.ResolveInteraction(selected);
        });

    private string Interact()
    {
        var figure = RequireInteractingFigure(input.Text("figureId"));
        var requested = input.Property("target").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
        var targets = requested ? [AttackTarget.Read(input)] : InteractionTargets();
        var geometry = TableGeometry.For(board, room.Package.Settings?.Geometry);
        var candidates = targets.SelectMany(target => InteractionOptions(geometry, figure, target, strict: requested)).ToArray();
        if (candidates.Length == 0)
            throw new OperationError(targets.Length == 1 ? "目标不在互动范围内或当前不能互动" : "附近没有可互动的目标");

        var choices = candidates.Select(candidate => new InteractionSelection(figure.Id, candidate.Target, candidate.Rule.Id)).ToArray();
        if (choices.Length == 1)
        {
            ResolveInteraction(choices[0]);
            return "完成互动";
        }

        InteractionBatch.Ask(seat, InteractionChoice, "请选择要进行的互动",
            candidates.Select((candidate, index) => new ChoiceOptionView(
                index.ToString(System.Globalization.CultureInfo.InvariantCulture), candidate.Label)).ToArray(),
            InteractionChoice, JsonSerializer.SerializeToElement(choices, Database.Json));
        return "请求选择互动";
    }

    private FigureView RequireInteractingFigure(string figureId) => board.Figures.Find(item =>
        item.Id == figureId && item.Owner == seat && !item.Defeated && !item.IsWithdrawn
        && item.X is not null && item.Y is not null && StoryVisibility.CanSeeGroup(board, item.GroupId, seat))
        ?? throw new OperationError("请选择本方在场的棋子");

    private AttackTarget[] InteractionTargets()
    {
        var groups = DoorObjects.Groups(room, board);
        return
        [
            .. groups.Where(door => DoorObjects.Find(board, groups, door.Id) is not null)
                .Select(door => new AttackTarget("door", door.Id)),
            .. board.Map.Edges.Where(edge => edge.Kind == "door" && !groups.Any(door => door.EdgeIds.Contains(edge.Id)))
                .Select(edge => new AttackTarget("door", edge.Id)),
            .. board.Tokens.Where(token => board.Story is not { } story || StoryVisibility.CanSeeToken(story, token.Id, seat))
                .Select(token => new AttackTarget("token", token.Id))
        ];
    }

    private IEnumerable<InteractionCandidate> InteractionOptions(BoardGeometry geometry, FigureView actor, AttackTarget target, bool strict)
    {
        if (target.Kind == "door")
        {
            var door = DoorObjects.Find(board, DoorObjects.Groups(room, board), target.Id)
                ?? throw new OperationError("找不到门");
            var locked = board.DoorObjects.GetValueOrDefault(target.Id)?.Locked == true;
            if (DoorObjects.IsOpen(board, door))
            {
                if (strict)
                    throw new OperationError("门已经打开");
                return [];
            }
            if (strict && locked)
                throw new OperationError("门已锁，须按剧本效果解锁");
            return LegalOptions(geometry, actor, target, new(target.Id, InteractionTargetKind.Door, DoorCells(board, door), locked),
                [(new(OpenDoor, InteractionTargetKind.Door, OpenDoor), $"打开{DoorLabel.For(board.Map, door)}")]);
        }

        if (target.Kind != "token")
            throw new OperationError("互动目标须为门或标记物");
        var token = RequireInteractionToken(target.Id);
        var crate = (token.FaceUp || seat == "p1") && CampaignSupply.IsCrate(room.Package, token);
        var kind = crate ? InteractionTargetKind.Crate : InteractionTargetKind.Terminal;
        var rules = TokenInteractionRules(actor, token, kind, strict);
        return LegalOptions(geometry, actor, target, new(target.Id, kind, [new(token.X, token.Y)]), rules);
    }

    private TokenView RequireInteractionToken(string id) => board.Story is null
        ? Find(board.Tokens, id, token => token.Id, "标记物") : StoryVisibility.RequireToken(board, id, seat);

    private (InteractionRule Rule, string Label)[] TokenInteractionRules(
        FigureView actor, TokenView token, InteractionTargetKind kind, bool strict)
    {
        if (kind == InteractionTargetKind.Crate && SupplyUnavailable(actor) is { } reason)
        {
            if (strict)
                throw new OperationError(reason);
            return [];
        }
        if (kind == InteractionTargetKind.Crate)
            return [(new(ClaimSupply, kind, ClaimSupply), $"领取{TokenLabel(token)}")];

        var known = token.FaceUp || seat == "p1";
        var storyToken = board.Story?.Tokens.GetValueOrDefault(token.Id);
        var definitions = known ? (room.Package.Effects ?? []).Where(effect =>
            effect.Mode == "activated" && effect.Fallback is null && effect.Target is { Kind: "target", Selector: { } selector }
            && (selector == storyToken?.Ref || selector == token.DefId)
            && (effect.Visibility is null or "all" or "owner" || effect.Visibility == seat)
            && ((effect.Source.Kind == "scenario" && effect.Source.Ref == room.ScenarioId) ||
                (effect.Source.Kind == "mission" && effect.Source.Ref == room.MissionId))
            && effect.Operations is [{ Type: "test" }]).ToArray() : [];
        if (definitions.Length == 0)
            return [(new(InteractWithToken, kind, InteractWithToken), $"互动：{TokenLabel(token)}")];

        return definitions.Select(effect =>
        {
            // 导入已检查 test 参数。这里只结算检定，并用已有的目标互动信号通知剧本。
            var args = effect.Operations[0].Arguments!;
            var check = new AttributeCheck(args["attribute"].GetString()!, args["difficulty"].GetInt32());
            var rule = new InteractionRule(effect.Id, kind, InteractWithToken, token.Id, check);
            return (rule, effect.TextZh ?? effect.Text ?? $"检定：{check.Attribute}（{TokenLabel(token)}）");
        }).ToArray();
    }

    private static InteractionCandidate[] LegalOptions(BoardGeometry geometry, FigureView actor, AttackTarget target,
        InteractionTarget candidate,
        (InteractionRule Rule, string Label)[] choices)
    {
        var figure = new Figure(actor.Id, actor.Owner, []);
        var legal = InteractionEngine.LegalInteractions(geometry, figure, [candidate], choices.Select(choice => choice.Rule).ToArray());
        return choices.Where(choice => legal.Any(option => option.Rule.Id == choice.Rule.Id))
            .Select(choice => new InteractionCandidate(target, choice.Rule, choice.Label)).ToArray();
    }

    private void ResolveInteraction(InteractionSelection selected)
    {
        var context = InteractionBatch;
        var figure = RequireInteractingFigure(selected.FigureId);
        var geometry = TableGeometry.For(board, room.Package.Settings?.Geometry);
        var candidate = InteractionOptions(geometry, figure, selected.Target, strict: true)
            .SingleOrDefault(item => item.Rule.Id == selected.RuleId)
            ?? throw new OperationError("这个互动选项已不可用");
        var audience = selected.Target.Kind == "token" ? TokenInteractionAudience(selected.Target.Id) : null;

        if (candidate.Rule.Check is { } check && !RollInteractionCheck(context, figure, candidate, check))
            return;
        if (candidate.Rule.ResultActionId == OpenDoor)
        {
            var door = DoorObjects.Find(board, DoorObjects.Groups(room, board), selected.Target.Id)!;
            board.Map = board.Map with
            {
                Edges = board.Map.Edges.Select(edge => door.EdgeIds.Contains(edge.Id) ? edge with { Open = true } : edge).ToArray()
            };
            context.Story?.AfterOperation(room.Board, seat);
            context.Log("interact", $"打开{DoorLabel.For(board.Map, door)}");
        }
        else if (candidate.Rule.ResultActionId == ClaimSupply)
            ClaimSupplyAt(context, figure, selected.Target.Id);
        else
        {
            var token = RequireInteractionToken(selected.Target.Id);
            var text = context.Story?.Interact(token.Id, figure.Id, seat) ?? $"{figure.Label} 与 {TokenLabel(token)} 互动";
            context.Log("interact", text, audience);
        }
    }

    private string? SupplyUnavailable(FigureView actor)
    {
        if (seat != "p2" || board.Groups.Find(group => group.Id == actor.GroupId)?.HeroId is null)
            return "请选择在场的英雄";
        return board.Zones.Find(zone => zone.Id == CampaignSupply.ZoneId) switch
        {
            null => "此任务未配置补给牌堆",
            { Cards.Count: 0 } => "补给牌已抽完",
            _ => null
        };
    }

    private void ClaimSupplyAt(RuleBatchContext context, FigureView figure, string tokenId)
    {
        var story = context.Story ?? throw new OperationError("当前没有战役任务");
        // 剧本入口在同一次检查里处理 interacted、claimed 和领取数。
        var receipt = story.ClaimSupplyCrate(tokenId, figure.Id, seat);
        context.Log(ClaimSupply, receipt, seat);
    }

    private string? TokenInteractionAudience(string id)
    {
        var token = RequireInteractionToken(id);
        return token.FaceUp ? board.Story?.Tokens.GetValueOrDefault(id)?.Audience : seat;
    }

    private bool RollInteractionCheck(RuleBatchContext context, FigureView figure, InteractionCandidate candidate, AttributeCheck check)
    {
        var unit = Find(room.Package.Units, figure.UnitDefId, unit => unit.Id, "单位");
        if (FigureRules.CurrentFace(unit, figure.IsWounded).Attributes?.ContainsKey(check.Attribute) != true)
            throw new OperationError("当前单位面没有该属性的检定骰池");
        var pool = InteractionEngine.DicePool(unit, figure.IsWounded, check.Attribute);
        CheckDiceCount(pool.Count);
        var seed = RandomNumberGenerator.GetInt32(int.MaxValue);
        var random = new Random(seed);
        var dice = pool.Select(id => new RollDie(id, "test", random.Next(Definition(id).Faces.Length))).ToArray();
        var ledger = board.Interaction.RetainedSuccesses;
        var targetId = candidate.Target.Id;
        var retainedByRule = ledger.GetValueOrDefault(targetId) ?? new Dictionary<string, int>();
        var result = InteractionEngine.ResolveCheck(pool, dice, room.Package.Dice.ToDictionary(die => die.Id),
            check.RequiredSuccesses, candidate.Rule.ResultActionId, retainedByRule.GetValueOrDefault(candidate.Rule.Id));
        if (result.RetainedSuccesses > 0)
        {
            retainedByRule[candidate.Rule.Id] = result.RetainedSuccesses;
            ledger[targetId] = retainedByRule;
        }
        else if (retainedByRule.Remove(candidate.Rule.Id) && retainedByRule.Count == 0)
            ledger.Remove(targetId);

        var id = RoomState.NewId();
        var seq = room.PendingBatch is null ? room.Seq + 1 : room.Seq;
        board.Interaction.Tests.Add(new(id, targetId, candidate.Rule.Id, seed, dice, check.RequiredSuccesses,
            result.RolledSuccesses, result.RetainedSuccesses, result.Passed));
        board.Rolls.Add(new(id, seq, seat, "test", check.Attribute, figure.Id, null, null, dice,
            new(0, 0, 0, 0, 0, 0, 0, []), null, true) { Target = candidate.Target, TargetAudience = seat });
        if (board.Rolls.Count > RollLimit)
            board.Rolls.RemoveAt(0);
        var outcome = result.Passed ? "成功" : result.RetainedSuccesses > 0 ? $"部分成功，保留 {result.RetainedSuccesses} 点" : "失败";
        context.Log("interact.test", $"{figure.Label} 检定「{check.Attribute}」掷出 {result.RolledSuccesses} 点，累计 {result.TotalSuccesses}/{check.RequiredSuccesses}，{outcome}", seat);
        return result.Passed;
    }
}
