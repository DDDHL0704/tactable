using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal sealed partial class RuleBatchContext
{
    // 单次插入移动或攻击不切换激活。当前行动者单独随待选保存，不影响原激活的余额和限次。
    internal void StartInsertedTurn(FigureView figure, InsertedAction order)
    {
        if (order.MovementPointsOnly || IsPreview)
            return;
        var actor = new TurnView(null, figure.Owner, figure.GroupId, figure.Id, 1, order.Points ?? 0, order.PublicSource);
        batch.InsertedActor = actor;
        RecordTurn("insert", TurnView.Of(Board.Activation, Board.ActionState), actor);
    }

    private void FinishInsertedTurn()
    {
        if (batch.InsertedActor is not { } actor)
            return;
        batch.InsertedActor = null;
        ReturnTurn(actor);
    }

    internal void ReturnTurn(TurnView? actor)
    {
        if (actor is null)
            return;
        var restored = Story?.IsEnded == true ? null : TurnView.Of(Board.Activation, Board.ActionState);
        RecordTurn(restored is null ? "end" : "resume", actor, restored);
    }

    internal void RecordTurn(string kind, TurnView? from, TurnView? to)
    {
        if (IsPreview)
            return;
        var audience = from?.Visible(Board, null) == false || to?.Visible(Board, null) == false ? "p1" : null;
        Note(new("actionTurn", Audience: audience)
        {
            Event = kind, From = from, To = to, SourceLabel = to?.SourceLabel ?? from?.SourceLabel
        });
    }

    internal static TurnView[]? SuspendedTurns(BoardState board, TurnView? inserted, string? seat)
    {
        List<TurnView>? result = null;
        if (inserted is not null)
            Add(board.Activation, board.ActionState, inserted);
        for (var state = board.ActionState; state.SuspendedActivation is { } saved; state = saved.ActionState)
            Add(saved.Activation, saved.ActionState, saved.Acting);
        result?.Reverse();
        return result?.ToArray();

        void Add(ActivationView? active, ActivationState state, TurnView? actor)
        {
            if (actor?.Visible(board, seat) == true && TurnView.Of(active, state, actor.SourceLabel) is { } paused
                && paused.Visible(board, seat))
                (result ??= []).Add(paused);
        }
    }
}
