using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal sealed partial class RuleBatchContext
{
    // 单次插入移动或攻击不切换激活。当前行动者单独随待选保存，不影响原激活的余额和限次。
    internal void StartInsertedTurn(FigureView figure, InsertedAction order, int points = 0)
    {
        if (IsPreview)
            return;
        var actor = new TurnView(null, order.ChooseSeat ?? figure.Owner, figure.GroupId, figure.Id,
            order.MovementPointsOnly ? 0 : 1, points, order.PublicSource);
        batch.InsertedActor = actor;
        RecordTurn("insert", TurnView.Of(Board.Activation, Board.ActionState), actor);
    }

    private void FinishInsertedTurn()
    {
        if (batch.InsertedActor is not { } actor)
            return;
        // 单次机会没有独立激活。执行完或宣告失效后，剩余机会和专用移动点都不保留。
        batch.InsertedActor = null;
        ReturnTurn(actor with { ActionsLeft = 0, MovementPoints = 0 });
    }

    internal static TurnView? CurrentInsert(RuleBatch? pending) =>
        pending?.SuspendedAttacks?.LastOrDefault()?.Actor ?? pending?.InsertedActor;

    private TurnView? CurrentTurn() => CurrentInsert(batch) ?? TurnView.Of(Board.Activation, Board.ActionState);

    internal void ReturnTurn(TurnView? actor)
    {
        if (actor is null)
            return;
        var restored = Story?.IsEnded == true ? null : CurrentTurn();
        if (restored?.FigureId is { } id && Board.Figures.Find(f => f.Id == id) is not { Defeated: false, IsWithdrawn: false })
            restored = null;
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

    internal static TurnView[]? SuspendedTurns(BoardState board, RuleBatch? pending, string? seat)
    {
        List<TurnView>? result = null;
        var inserted = CurrentInsert(pending);
        // 子攻击有自己的待选和恢复点，不会替换 Board.Activation。
        if (pending?.SuspendedAttacks is { } frames)
        {
            for (var i = frames.Length - 1; i >= 0; i--)
            {
                var outer = i > 0 ? frames[i - 1].Actor : pending.InsertedActor;
                if (inserted?.Visible(board, seat) == true && outer?.Visible(board, seat) == true)
                    (result ??= []).Add(outer);
                inserted = outer ?? inserted;
            }
        }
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
