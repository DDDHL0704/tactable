using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private CombinedChoiceView? CombinedAttackTargets(AttackCandidate[] candidates, ChoiceOptionView[] options)
    {
        // 选武器、借位、选占格各有自己的返回点，不能用目标列表取代。
        if (!CurrentAttack.NeedsConfirmation || CurrentAttack.PreviousWeapons is not null
            || candidates.Any(c => AttackAudience(CurrentAttack.AttackerId, c.Target) is not null))
            return null;
        // 同一列表可能既有单格棋子又有大型目标。保留原编号，只有位置唯一的目标可直接确认。
        var direct = options.Where((_, index) => candidates[index].Positions.Length == 1).ToArray();
        if (direct.Length == 0)
            return null;
        return new("attackTarget", "插入攻击打谁？", direct)
        {
            Attack = new(CurrentAttack.AttackerId, null, CurrentAttack.Weapon?.CardId, null)
        };
    }
}

internal sealed partial class RoomService
{
    // 只向本席附加可选的提交方式。副本只走到下一问，不推进效果队列、不掷骰。
    private void OfferCounterattack(RoomState room, BoardState board, RuleBatch batch, long seq)
    {
        if (batch.Choice is not { Options: [var first, var skip], Combined: null, HideOptionCount: false } choice
            || !CanPreviewCounter(board, choice)
            // 不能让对方从少问一次推断手里没有宣攻指令。整类按公开牌库判断。
            || room.Mode == "skirmish" && room.Package.Cards.Any(c => c.CommandUser?.DeclareAttack is not null))
            return;

        var trial = batch.Copy();
        var copy = CopyBoard(board);
        var context = CreateRules(room, copy, choice.Seat, seq, trial, preview: true);
        try
        {
            context.Resolve(first.Id);
        }
        catch (OperationError)
        {
            // 无法在预览中确定结果，继续使用原来的逐问流程。
            return;
        }
        if (trial.Choice is not { Kind: "attack.confirm", Options: [{ Id: "attack" }] } confirm
            || confirm.Seat != choice.Seat || copy.Attack is not { Position: { Target.Kind: "figure" } position } attack
            || !StoryVisibility.CanSeeFigure(copy, attack.AttackerId, null)
            || !StoryVisibility.CanSeeFigure(copy, position.Target.Id, null))
            return;

        batch.Choice = choice with
        {
            Combined = new("counterattack", choice.HandlerId == InsertedAction.HandlerId ? "立即插入一次攻击？" : "反击当前攻击者？",
                [first with { Label = "攻击" }, skip with { Label = "跳过" }])
            {
                Attack = new(attack.AttackerId, position.Target, attack.Weapon?.CardId, position.Cell)
            }
        };
    }

    private static bool CanPreviewCounter(BoardState board, PendingChoice choice)
    {
        if (choice.HandlerId == InsertedAction.HandlerId)
            return choice.Options is [{ Id: "attack" }, { Id: "pass" }] && choice.Source?.Audience is null or "all";
        if (choice.HandlerId != EffectRuntime.ChoiceHandlerId || choice.Data is not { } data
            || choice.Options[1].Id != EffectRuntime.Skip || choice.RollId is null)
            return false;
        var state = data.Deserialize<EffectContinuation>(Database.Json)!;
        if (state.Source.Definition.Source.Kind != "unit" || !state.Source.PublicRollValue(board)
            || state.Source.Definition.Cost is not null || state.Trigger.Timing is not (RuleTiming.AttackDeclare or RuleTiming.AttackAfter))
            return false;

        // 直接反击，或由防守方选择后进入唯一的追加攻击分支。
        if (state.Awaiting is "$response" or "confirmAttack")
            return state.Steps is [{ Operation.Type: "extraAttack" }];
        return state.Awaiting == "choose"
            && state.Steps is [{ Operation.Type: "choose" }, { Operation: { Type: "if", Arguments: { } args } }]
            && !args.ContainsKey("else")
            && args.GetValueOrDefault("then") is { ValueKind: JsonValueKind.Array } then && then.GetArrayLength() == 1
            && EffectRuntime.Text(EffectRuntime.Field(then[0], "type")) == "extraAttack";
    }
}
