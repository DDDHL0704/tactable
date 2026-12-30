using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static IEnumerable<FigureView> VisibleFigures(RuleBatchContext rules, FigureView observer, string owner) =>
        rules.Board.Figures.Where(f => f.Owner == owner && InPlay(f) && !f.IsIncapacitated
            && StoryVisibility.CanSeeGroup(rules.Board, f.GroupId, observer.Owner)
            && (observer.Id == f.Id || CanFigureSee(rules.Room, rules.Board, observer, f)));
}

internal sealed partial class EffectExecution
{
    private void PreventMutualAttacks()
    {
        if (Board.Figures.Find(f => f.Id == Source.FigureId) is not { } observer)
            return;

        ChoiceOptionView[] Options(string owner) => EffectRuntime.VisibleFigures(rules, observer, owner)
            .Select(f => new ChoiceOptionView(f.Id, GroupDisplay.InSentence(rules.Room, Board, f, Seat))).ToArray();

        var enemies = Options(EffectRuntime.Opponent(Seat));
        var enemy = Pick("enemy", enemies, "选择视线内的一枚敌方棋子", always: true);
        if (enemy is null)
            return;
        var allies = Options(Seat);
        var ally = Pick("ally", allies, "选择视线内的一枚友方棋子", always: true);
        if (ally is null)
            return;
        Board.Effects.AttackProhibitions.Add(new(enemy, ally));
        state.Details.Add($"{enemies.Single(o => o.Id == enemy).Label}与{allies.Single(o => o.Id == ally).Label}本轮不能互相宣告攻击。");
        state.Changed = true;
    }
}
