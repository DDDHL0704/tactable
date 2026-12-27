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

    private static bool CanDeclare(RuleBatchContext rules, string seat, string? id, CommandUserDef user,
        EffectDef[] effects, InsertedAction? inserted)
    {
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

        // 先按出牌后的视线和距离找目标。预检不产生获得状态的事件，也不保留状态。
        var preview = figure with { Conditions = [.. figure.Conditions, condition] };
        var snapshot = board with { Figures = [.. board.Figures] };
        snapshot.Figures[index] = preview;
        var check = new RuleBatchContext(rules.Room, snapshot, seat, null, new(), new("declare"), preview: true);
        if (user.DeclareAbility is { } ability)
            return Ability(check, id, ability) is not null;
        var order = inserted ?? new InsertedAction(id, "attack", null, null, CountsAsAction: true);
        var type = order.Attack?.Type ?? order.WeaponAttackType ?? new BoardActions(rules.Room, snapshot, seat, default).UnitAttackType(preview);
        return (user.DeclareAttack == "any" || user.DeclareAttack == type) && order.CanAttack(check, preview);
    }

    private static bool IsDeclaration(CommandUserDef? user) =>
        user?.DeclareAttack is not null || user?.DeclareAbility is not null;

    private static IEnumerable<ChoiceOptionView> AttackCards(RuleBatchContext rules, FigureView figure, InsertedAction order)
    {
        var seat = figure.Owner;
        if (rules.Room.Mode != "skirmish" || order.ChooseSeat is { } controller && controller != seat
            || order.Modifiers?.SuppressAttackerAbilities == true || order.Modifiers?.SuppressAbilities == true)
            yield break;
        var hand = Zone(rules, seat, "hand");
        foreach (var card in PlayableCards(rules, hand))
        {
            var def = rules.Room.Package.Cards.FirstOrDefault(c => c.Id == card.DefId);
            if (def?.CommandUser?.DeclareAttack is not null && CanRespond(rules, hand, card, def, seat, figure.Id)
                && CommandPlayError(rules, seat, new(card.Id, figure.Id), def, inserted: order) is null)
                yield return new(card.Id, def.Name);
        }
    }

    internal static bool CanDeclareAttack(RuleBatchContext rules, FigureView figure, InsertedAction order) =>
        order.CanAttack(rules, figure) || AttackCards(rules, figure, order).Any();

    internal static void DeclareAttack(RuleBatchContext rules, FigureView figure, InsertedAction order)
    {
        var choices = AttackCards(rules, figure, order).ToList();
        if (choices.Count == 0)
        {
            order.Declare(rules, figure);
            return;
        }
        if (order.CanAttack(rules, figure))
            choices.Add(new("attack", "直接攻击"));
        rules.Ask(figure.Owner, "effect", "宣告攻击前是否使用指令牌？", [.. choices], DeclarationChoice,
            JsonSerializer.SerializeToElement(order, Database.Json), resumeSeat: rules.Seat, figureId: figure.Id);
    }

    private static void ResolveDeclaration(RuleBatchContext rules, string option, JsonElement? data)
    {
        var order = data!.Value.Deserialize<InsertedAction>(Database.Json)!;
        var figure = rules.Board.Figures.Single(f => f.Id == order.FigureId);
        if (option == "attack")
            order.Declare(rules, figure);
        else
            Reveal(rules, new(figure.Owner, [new(option, figure.Id)], order));
    }

    private static void FinishDeclaration(RuleBatchContext rules, Batch batch, CommandUserDef? user)
    {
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
    }
}
