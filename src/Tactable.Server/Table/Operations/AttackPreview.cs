using System.Text.Json;
using System.Text.Json.Serialization;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record PreviewWeapon(string? CardId, string? Name, string Type, int? Reach);
public sealed record PreviewDie(string DieId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Source = null);
internal sealed record PreviewAssumption(string Source, string Seat,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Option);
internal sealed record PreviewSurge(int Cost, string Label);
internal sealed record DiceSelection(int Count, string[] Options, Dictionary<string, int> Limits,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxPerColor);
public sealed record AttackBonus(string Field, int Amount, string? Source = null);
public sealed record AttackHealth(int Left, int Max);

internal sealed record AttackPreview(long ViewOrder, bool CanSubmit, string? Reason, PreviewWeapon Weapon,
    int? Distance, int? RequiredAccuracy, PreviewDie[] AttackDice, PreviewDie[] DefenseDice, AttackBonus[] Modifiers,
    PreviewSurge[] Surges, AttackHealth? TargetHealth, AttackOdds? Odds, string[] Notes)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PreviewAssumption[]? Assumed { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiceSelection? NeedsDiceChoice { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PreviewDie[]? RemovedAttackDice { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PreviewDie[]? RemovedDefenseDice { get; init; }

    internal static AttackPreview Denied(long order, string reason) =>
        new(order, false, reason, new(null, null, "melee", null), null, null, [], [], [], [], null, null, []);
}

// 仅存在于查询副本上，沿声明、骰池和修正窗口走到花电之前。
internal sealed class PreviewRun(string seat, long order)
{
    internal string Seat => seat;
    internal long Order => order;
    internal AttackPreview? Declared { get; set; }
    internal List<PreviewAssumption> Assumed { get; } = [];
    internal AttackPreview? Result { get; set; }
}

internal sealed partial class RoomService
{
    public async Task<AttackPreview> QueryAttackPreview(string connectionId, JsonElement request)
    {
        var (room, seat, order) = await Locked(() =>
        {
            if (!TryGetClient(connectionId, out var current, out var client))
                throw Error("请先加入房间");
            return (current, current.SeatOf(client.PlayerId) ?? throw Error("请先入座"), client.Push.ViewOrder);
        });

        var run = new PreviewRun(seat, order);
        AttackPreview preview;
        try
        {
            var board = CopyBoard(room.Board);
            var input = new OperationInput(request);
            var pending = room.PendingBatch;
            var batch = pending?.Copy() ?? new RuleBatch("attack-preview");
            var rules = CreateRules(room, board, seat, pending is null ? room.Seq + 1 : room.Seq, batch, preview: true);
            rules.PreviewAttack = run;
            preview = new BoardActions(room, board, seat, input, rules).Preview(rules, batch);
        }
        catch (PreviewRequiresRoll) when (run.Declared is not null)
        {
            // 攻击已经合法声明。后续检定要真的掷骰才能继续，预览只给出已知信息。
            preview = run.Declared;
        }
        catch (OperationError error)
        {
            return AttackPreview.Denied(order, error.Message);
        }
        return run.Assumed.Count == 0 ? preview : preview with { Assumed = run.Assumed.ToArray() };
    }
}

internal sealed partial class BoardActions
{
    internal AttackPreview Preview(RuleBatchContext context, RuleBatch batch)
    {
        var run = context.PreviewAttack!;
        var id = input.Text("attackerFigureId");
        var target = AttackTarget.Read(input);
        var weapon = input.OptionalText("weaponCardId");
        var cell = RequestedCell();
        var dice = input.Property("attackDice");
        if (dice.ValueKind is not (JsonValueKind.Array or JsonValueKind.Undefined or JsonValueKind.Null))
            throw new OperationError("请选择合法的攻击骰");
        if (!StoryVisibility.CanSeeFigure(board, id, seat)
            || target.Kind == "figure" && !StoryVisibility.CanSeeFigure(board, target.Id, seat)
            || target.Kind == "token" && board.Story is { } story
                && (!StoryVisibility.CanSeeToken(story, target.Id, seat)
                    || board.Tokens.Find(t => t.Id == target.Id) is { } token && !StoryVisibility.CanSeeTokenFace(story, token, seat)))
            throw new OperationError("找不到攻击棋子或目标");
        if (batch.Choice is { Combined: { Kind: "counterattack", Attack: { } counter } } ask)
        {
            if (ask.Seat != seat || counter.AttackerFigureId != id || counter.Target != target)
                throw new OperationError("请先完成当前选择");
            context.Resolve(ask.Options[0].Id);
        }
        if (batch.Choice is null)
        {
            if (board.SkirmishResult is not null || board.Story?.ResultId is not null
                || room.CampaignTaskStatus == RoomState.SettledTask)
                throw new OperationError("对局已结束");
            const string type = "attack.declare";
            SkirmishOpening.RequireRosterAction(board, seat, type, input);
            var before = ActionEngine.BeginAction(context, type, input, false);
            DeclareAttack(context);
            ActionEngine.CompleteAction(context, type, input, before);
        }
        else if (board.Attack is not { } active || active.Seat != seat || active.AttackerId != id
            || batch.Choice.Kind is not (WeaponChoice or AttackTargetChoice or AttackCellChoice or AttackDiceChoiceKind
                or AttackPowerChoice or AttackRedirectChoice or "attack.confirm"))
            throw new OperationError("请先完成当前选择");

        for (var step = 0; step < 128; step++)
        {
            // 声明后的响应可能让攻击者或目标离场，先保留合法声明时的资料。
            if (run.Declared is null && board.Attack is { NeedsConfirmation: false, Position: { } selected }
                && selected.Target == target && (cell is null || selected.Cell == cell))
                run.Declared = PreviewBase(run);
            if (run.Result is null)
                context.Drain();
            if (board.Attack is { } attack && (attack.Position is { } position &&
                    (position.Target != target || cell is not null && position.Cell != cell)
                || weapon is not null && attack.WeaponChoices is null && attack.Weapon?.CardId != weapon))
                throw new OperationError("本次攻击的武器、目标或占格不符");
            if (run.Result is { } result)
            {
                // 只剩一种时会自动补齐，提交的尾部也要按补齐前已选的骰子解释超限。
                if (dice.ValueKind == JsonValueKind.Array)
                {
                    var chosen = CurrentAttack.ChosenDice;
                    var index = 0;
                    foreach (var value in dice.EnumerateArray())
                    {
                        var die = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                        if (index >= chosen.Length || chosen[index] != die)
                            throw new OperationError(InvalidAttackDie(die, index));
                        index++;
                    }
                    if (index != chosen.Length)
                        throw new OperationError($"本次需要选 {chosen.Length} 颗攻击骰");
                }
                return result;
            }
            if (batch.Choice is not { } choice || board.Attack is not { } state || state.AttackerId != id)
                break;
            string? option;
            switch (choice.Kind)
            {
                case WeaponChoice:
                    option = weapon;
                    break;
                case AttackTargetChoice:
                    option = Array.FindIndex(state.Candidates, c => c.Target == target).ToString();
                    break;
                case AttackCellChoice:
                    option = choice.Options.FirstOrDefault(o => o.Cell == cell)?.Id;
                    break;
                case AttackDiceChoiceKind:
                    var index = state.ChosenDice.Length;
                    if (dice.ValueKind != JsonValueKind.Array || index >= dice.GetArrayLength())
                    {
                        var selection = CurrentAttackDefinition(RequireAttacker(id, true)).DiceChoice!;
                        return PreviewBase(run) with
                        {
                            NeedsDiceChoice = new(selection.Count, choice.Options.Select(o => o.Id).ToArray(),
                                selection.Limits, selection.MaxPerColor)
                        };
                    }
                    option = dice[index].ValueKind == JsonValueKind.String ? dice[index].GetString() : null;
                    break;
                case "attack.confirm":
                    option = "attack";
                    break;
                case "effect.order":
                    option = choice.Options[0].Id;
                    break;
                default:
                    option = choice.Options.FirstOrDefault(o => o.Id is Pass or EffectRuntime.Skip)?.Id;
                    if (option is null)
                    {
                        option = choice.Options[0].Id;
                        // 等待席能看见公开来源，但不一定能看见另一席的选项。
                        var view = choice.View(run.Seat);
                        if (view.Source is { } source)
                            run.Assumed.Add(new(source.Ability ?? source.Label, choice.Seat, view.Options?[0].Label));
                    }
                    break;
            }
            if (option is null || !choice.Options.Any(o => o.Id == option))
                throw new OperationError(choice.Kind == AttackDiceChoiceKind
                    ? InvalidAttackDie(option) : "请先完成武器、目标、占格或骰子的选择");
            context.Resolve(option);
        }
        if (run.Declared is not null)
            return run.Declared;
        throw new OperationError("当前不能预览这次攻击");
    }

    private Cell? RequestedCell()
    {
        var value = input.Property("cell");
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return null;
        var point = new OperationInput(value);
        return new(point.Int("x"), point.Int("y"));
    }

    private static int? RequiredDistance(AttackState state, string type) =>
        type == "ranged" ? Math.Max(state.FixedAccuracy ?? state.Position!.Distance, state.MinimumAccuracy)
            : state.MinimumAccuracy > 0 ? state.MinimumAccuracy : (int?)null;

    private AttackPreview PreviewBase(PreviewRun run)
    {
        var state = CurrentAttack;
        var position = state.Position!;
        var definition = CurrentAttackDefinition(RequireAttacker(state.AttackerId, true));
        var need = RequiredDistance(state, definition.Type);
        return new(run.Order, true, null, new(state.Weapon?.CardId, state.Weapon?.Label, definition.Type, definition.Reach),
            position.Distance, need, [], [], [], [], HealthOf(position.Target), null,
            ["未计入可选重掷、强化标记和双方可选的响应。"]);
    }

    private AttackHealth? HealthOf(AttackTarget target)
    {
        static AttackHealth? Of(int? max, int? damage) =>
            max is { } value ? new(Math.Max(0, value - (damage ?? 0)), value) : null;
        if (target.Kind == "figure" && board.Figures.Find(f => f.Id == target.Id) is { } figure)
            return Of(FigureRules.CurrentHealth(figure, FigureDamage.Unit(room.Package, figure)), figure.Damage);
        if (target.Kind == "token" && board.Tokens.Find(t => t.Id == target.Id) is { } token)
            return Of(token.Health, token.Damage);
        if (target.Kind == "door" && board.DoorObjects.TryGetValue(target.Id, out var door))
            return Of(door.Health, door.Damage);
        return null;
    }

    private AttackForecast BuildForecast(RuleBatchContext context, RollView roll, bool prevented, int limit,
        int? need, bool publicOnly, out SurgeAbility[] abilities)
    {
        var m = roll.Modifiers;
        var modifiers = new AttackModifiers(m.Damage, m.Surge, m.Accuracy, m.Block, m.Evade, EffectivePierce(m), m.Dodge);
        var sources = FindContentSurges(context, limit, []);
        RegisterContentSurges(sources.Values.Where(s => !publicOnly || !s.Hidden && s.Definition.Visibility is null or "all"), limit);
        abilities = prevented ? [] : SurgeAbilities(roll.Target!.Kind == "figure");
        for (var i = 0; i < abilities.Length; i++)
        {
            var a = abilities[i];
            if (CurrentAttack.ContentSurges!.TryGetValue(a.Id, out var source)
                && PreviewContentSurge(roll, sources[source].Definition) is { Modifiers: var next })
                abilities[i] = a with { Effects = WithoutSuppressedKeywords(new(next.Damage - m.Damage,
                    next.Pierce - m.Pierce, next.Accuracy - m.Accuracy)) };
        }
        return new AttackForecast(modifiers, need,
            CurrentAttack.ForcedMiss || !CurrentAttack.TargetStillLegal, abilities);
    }

    private AttackPreview Forecast(RuleBatchContext context, RollView roll, bool prevented)
    {
        var preview = PreviewBase(context.PreviewAttack!);
        var attack = roll.Dice.Where(d => d.Pool == "attack").ToArray();
        var defense = roll.Dice.Where(d => d.Pool == "defense").ToArray();
        DieFace[] Faces(RollDie die) => Definition(die.DieId).Faces;
        var limit = Math.Max(0, roll.Modifiers.Surge + attack.Sum(d => Faces(d).Max(f => f.Surge)));
        var forecast = BuildForecast(context, roll, prevented, limit, preview.RequiredAccuracy, false, out var abilities);
        PreviewDie DescribeDie(RollDie die, int index) =>
            new(die.DieId, CurrentAttack.DieSources.FirstOrDefault(s => s.DieIndex == index)?.Source);
        return preview with
        {
            AttackDice = attack.Select(DescribeDie).ToArray(),
            RemovedAttackDice = roll.Steps?.RemovedAttackDice,
            RemovedDefenseDice = roll.Steps?.RemovedDefenseDice,
            DefenseDice = defense.Select((d, i) => DescribeDie(d, attack.Length + i)).ToArray(),
            Modifiers = DescribeAttack(roll).Modifiers,
            Surges = abilities.Select(a => new PreviewSurge(a.Cost, SurgeLabel(CurrentAttack, ChoiceIndex(a.Id), false))).ToArray(),
            Odds = forecast.Evaluate(attack.Select(Faces), defense.Select(Faces), preview.TargetHealth?.Left)
        };
    }

    internal static AttackBonus[] Bonuses(AttackModifiers m, string? source = null) =>
        new AttackBonus[] { new("damage", m.Damage, source), new("surge", m.Surge, source),
            new("accuracy", m.Accuracy, source), new("block", m.Block, source), new("evade", m.Evade, source),
            new("pierce", m.Pierce, source), new("dodge", m.Dodge, source) }.Where(b => b.Amount != 0).ToArray();
}
