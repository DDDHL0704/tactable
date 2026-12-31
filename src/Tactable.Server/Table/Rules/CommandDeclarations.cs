using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static partial class CommandPlay
{
    private const string DeclarationChoice = "command.declare";

    private static ActiveEffect? Ability(RuleBatchContext rules, string figureId, string ability) =>
        EffectRuntime.AvailableActivations(rules).FirstOrDefault(e => e.FigureId == figureId && e.Definition.Id == ability);

    private static bool CanDeclare(RuleBatchContext rules, string seat, Play play, CommandUserDef user,
        EffectDef[] effects, InsertedAction? inserted)
    {
        var id = play.FigureId;
        var board = rules.Board;
        if (id is null || inserted is null && (board.Phase != BoardState.ActivationPhase
            || board.Activation?.Seat != seat || board.Activation.FigureId != id))
            return false;
        var index = board.Figures.FindIndex(f => f.Id == id);
        if (index < 0 || effects is not [{ Operations: [{ Type: "applyCondition" }]}])
            return false;
        var figure = board.Figures[index];
        var condition = effects[0].Operations[0].Arguments!["conditionId"].GetString()!;
        if (figure.Conditions.Contains(condition))
            return false;

        if (user.DeclareAttack is { } attack)
        {
            var type = inserted?.Attack?.Type ?? inserted?.WeaponAttackType
                ?? new BoardActions(rules.Room, board, seat, default).UnitAttackType(figure);
            // 先逐张验使用者和攻击类型。成组的牌等选齐后再一起验目标。
            return (attack == "any" || attack == type)
                && (play.AttackCondition is not null || CanAttackWith(rules, figure, inserted, [play with { AttackCondition = condition }]));
        }
        var check = Preview(rules, figure, [condition]);
        return Ability(check, id, user.DeclareAbility!) is not null;
    }

    private static string AttackCondition(RuleBatchContext rules, CardDef card) =>
        rules.Room.Package.Effects!.Single(e => e.Source.Kind == "card" && e.Source.Ref == card.Id
            && e.Timing.Contains(RuleTiming.CommandCardPlay)).Operations[0].Arguments!["conditionId"].GetString()!;

    private static RuleBatchContext Preview(RuleBatchContext rules, FigureView figure, IEnumerable<string> conditions)
    {
        var board = rules.Board;
        var index = board.Figures.FindIndex(f => f.Id == figure.Id);
        var preview = figure with { Conditions = [.. figure.Conditions.Union(conditions)] };
        var snapshot = board with { Figures = [.. board.Figures] };
        snapshot.Figures[index] = preview;
        return new RuleBatchContext(rules.Room, snapshot, figure.Owner, null, new(), new("declare"), preview: true);
    }

    private static bool CanAttackWith(RuleBatchContext rules, FigureView figure, InsertedAction? order, IReadOnlyList<Play> plays)
    {
        var check = Preview(rules, figure, plays.Select(p => p.AttackCondition!));
        order ??= new InsertedAction(figure.Id, "attack", null, null, CountsAsAction: true);
        return order.CanAttack(check, check.Board.Figures.Single(f => f.Id == figure.Id));
    }

    private static bool IsDeclaration(CommandUserDef? user) =>
        user?.DeclareAttack is not null || user?.DeclareAbility is not null;

    private static IEnumerable<(Play Play, string Name)> AttackCards(RuleBatchContext rules, FigureView figure, InsertedAction order)
    {
        var seat = figure.Owner;
        if (rules.Room.Mode != "skirmish" || order.ChooseSeat is { } controller && controller != seat
            || order.Modifiers?.SuppressAttackerAbilities == true || order.Modifiers?.SuppressAbilities == true)
            yield break;
        var hand = Zone(rules, seat, "hand");
        foreach (var card in PlayableCards(rules, hand))
        {
            var def = rules.Room.Package.Cards.FirstOrDefault(c => c.Id == card.DefId);
            if (def?.CommandUser?.DeclareAttack is null || !CanRespond(rules, hand, card, def, seat, figure.Id))
                continue;
            var play = new Play(card.Id, figure.Id, AttackCondition: AttackCondition(rules, def));
            if (CommandPlayError(rules, seat, play, def, inserted: order) is null)
                yield return (play, def.Name);
        }
    }

    private static IEnumerable<ChoiceOptionView> Choices(RuleBatchContext rules, FigureView figure, InsertedAction order,
        Play[] selected)
    {
        var cards = AttackCards(rules, figure, order).ToArray();
        var names = cards.Where(c => selected.Contains(c.Play)).Select(c => c.Name).ToHashSet();
        var available = cards.Where(c => !names.Contains(c.Name)).ToArray();
        // 只列出能组成合法攻击的起手。按剩余牌的固定顺序试组合，不枚举出牌次序。
        bool Possible(Play[] plays, int start)
        {
            if (CanAttackWith(rules, figure, order, plays))
                return true;
            for (var i = start; i < available.Length; i++)
            {
                var (play, name) = available[i];
                if (!names.Add(name))
                    continue;
                var valid = Possible([.. plays, play], i + 1);
                names.Remove(name);
                if (valid)
                    return true;
            }
            return false;
        }
        foreach (var (play, name) in available)
        {
            names.Add(name);
            var valid = Possible([.. selected, play], 0);
            names.Remove(name);
            if (valid)
                yield return new(play.CardId, name);
        }
    }

    internal static bool CanDeclareAttack(RuleBatchContext rules, FigureView figure, InsertedAction order) =>
        order.CanAttack(rules, figure) || Choices(rules, figure, order, []).Any();

    internal static void DeclareAttack(RuleBatchContext rules, FigureView figure, InsertedAction order)
    {
        // 接受插入时就交接。宣告前可能连续选牌或等待对方响应，续答复用同一行动者。
        if (!order.UsesActionWindow && !order.ExtraAttack)
            rules.StartInsertedTurn(figure, order);
        SelectAttackCards(rules, figure, order, []);
    }

    private static void SelectAttackCards(RuleBatchContext rules, FigureView figure, InsertedAction order, Play[] selected)
    {
        var choices = Choices(rules, figure, order, selected).ToList();
        var batch = new Batch(figure.Owner, selected, order);
        if (choices.Count == 0)
        {
            if (selected.Length == 0)
                order.Declare(rules, figure);
            else
                Reveal(rules, batch);
            return;
        }
        if (selected.Length == 0 ? order.CanAttack(rules, figure) : CanAttackWith(rules, figure, order, selected))
            choices.Add(new("attack", selected.Length == 0 ? "直接攻击" : "打出所选指令并攻击"));
        rules.Ask(figure.Owner, "effect", "宣告攻击前要不要打出指令牌？", [.. choices], DeclarationChoice,
            JsonSerializer.SerializeToElement(batch, Database.Json), resumeSeat: rules.Seat, figureId: figure.Id,
            hideOptionCount: true);
    }

    private static void ResolveDeclaration(RuleBatchContext rules, string option, JsonElement? data)
    {
        var value = data!.Value;
        var batch = value.TryGetProperty("plays", out _) ? value.Deserialize<Batch>(Database.Json)!
            : new Batch(rules.Seat, [], value.Deserialize<InsertedAction>(Database.Json));
        var order = batch.Inserted!;
        var figure = rules.Board.Figures.Single(f => f.Id == order.FigureId);
        if (option != "attack")
        {
            var card = AttackCards(rules, figure, order).Single(c => c.Play.CardId == option);
            SelectAttackCards(rules, figure, order, [.. batch.Plays, card.Play]);
        }
        else if (batch.Plays.Length == 0)
            order.Declare(rules, figure);
        else
            Reveal(rules, batch);
    }

    private static void FinishDeclaration(RuleBatchContext rules, Batch batch, CommandUserDef? user)
    {
        // 最后一个响应者可能是对方，宣告攻击和发动能力仍由出牌方执行。
        rules.ResumeAs(batch.Seat);
        var id = batch.Plays[0].FigureId!;
        if (rules.Board.Figures.Find(f => f.Id == id && EffectRuntime.InPlay(f)) is not { } figure)
            return;
        if (user?.DeclareAbility is { } ability)
        {
            if (Ability(rules, id, ability) is { } effect)
                EffectRuntime.Activate(rules, effect.Id);
            return;
        }
        var order = batch.Inserted ?? new InsertedAction(id, "attack", null, null, CountsAsAction: true);
        // 指令被取消后仍可照常插入攻击，但不能继续使用取消前才合法的目标。
        if (order.CanAttack(rules, figure))
            order.Declare(rules, figure);
        else if (batch.Applied is not null)
            foreach (var condition in batch.Applied)
                FigureDamage.RemoveCondition(rules, id, condition);
    }
}
