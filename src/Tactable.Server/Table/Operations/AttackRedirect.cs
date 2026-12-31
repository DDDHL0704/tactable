using Tactable.Geometry;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private const string AttackRedirectChoice = "attack.redirect";

    internal static AttackPosition[] AttackReplacementPositions(RuleBatchContext rules, string? attackId, string figureId,
        bool ignoreRange = false)
    {
        var board = rules.Board;
        if (board.Attack is not { Position: { Target.Kind: "figure" } position, TargetReplaced: false, Completion: null } state
            || state.Id != attackId || position.Target.Id == figureId
            || board.Figures.Find(figure => figure.Id == figureId) is not { } target || !CanBeAttacked(target)
            || !StoryVisibility.CanSeeFigure(board, figureId, state.Seat)
            || board.Figures.Find(figure => figure.Id == state.AttackerId) is not { } attacker || !CanBeAttacked(attacker)
            || !FigureRules.CanBeTargeted(board, target)
            || !ResumeAttack(rules).IsHostileAttackTarget(attacker, target))
            return [];

        var actions = ResumeAttack(rules);
        var geometry = TableGeometry.For(board, rules.Room.Package, attacker);
        return actions.AssessTarget(geometry, attacker, actions.CurrentAttackDefinition(attacker),
            new("figure", figureId), weapon: state.Weapon, sight: state.Sight, ignoreRange: ignoreRange).Positions;
    }

    internal static void ReplaceAttackTarget(RuleBatchContext rules, AttackPosition position, bool ignoreRange)
    {
        var actions = ResumeAttack(rules);
        var state = actions.CurrentAttack;
        rules.Board.Attack = state with
        {
            Position = position,
            RedirectedFrom = state.RedirectedFrom ?? state.Position?.Target,
            TargetReplaced = true,
            TargetReplacementIgnoreRange = ignoreRange
        };
        var figure = rules.Board.Figures.Single(item => item.Id == position.Target.Id);
        rules.Log(RuleTiming.AttackReplaceTarget, $"{GroupDisplay.InSentence(rules.Room, rules.Board, figure)}成为本次攻击的新目标",
            actions.AttackAudience(state.AttackerId, position.Target));
    }

    private bool OfferAttackRedirect(RuleBatchContext rules)
    {
        var target = CurrentAttack.Position!.Target;
        if (target.Kind != "figure" || AttackScenario?.AttackRedirects is not { Length: > 0 } redirects)
            return false;

        var defender = board.Figures.Single(figure => figure.Id == target.Id);
        var redirect = redirects.LastOrDefault(rule => rule.UnitDefId == defender.UnitDefId);
        if (redirect is null)
            return false;

        var attacker = RequireAttacker(CurrentAttack.AttackerId, continuingAttack: true);
        var geometry = TableGeometry.For(board, room.Package, attacker);
        var defenseGeometry = TableGeometry.For(board, room.Package, defender);
        var attack = CurrentAttackDefinition(attacker);
        var candidates = board.Figures.Where(figure => figure.Owner == defender.Owner && figure.Id != defender.Id
                && IsAttackFigure(figure) && FigureDamage.IsHero(room, board, figure)
                && (!redirect.HealthyOnly || !figure.IsWounded)
                && StoryVisibility.CanSeeFigure(board, figure.Id, seat)
                && defenseGeometry.IsAdjacent(MeasureTarget.ForFigure(defender.Id), MeasureTarget.ForFigure(figure.Id)))
            .Select(figure => AssessTarget(geometry, attacker, attack, new("figure", figure.Id), weapon: CurrentAttack.Weapon, sight: CurrentAttack.Sight))
            .Where(candidate => candidate.Positions.Length > 0).ToArray();
        var options = candidates.SelectMany(candidate => candidate.Positions.Select(position =>
        {
            var cell = position.Cell!.Value;
            return (Label: $"{TargetChoiceLabel(candidate)}（{CellLabel.For(cell.X, cell.Y)}）{position.PositionLabel}", Cell: cell);
        })).Select((target, index) => Option(index, target.Label) with { Cell = target.Cell }).ToArray();
        if (options.Length == 0)
            return false;

        board.Attack = CurrentAttack with { Candidates = candidates };
        rules.Ask(defender.Owner, AttackRedirectChoice, $"哪名相邻英雄愿受{redirect.Strain}疲劳，改由自己挨打？",
            [new(Pass, "保留原目标"), .. options], AttackRedirectChoice, source: ChoiceSource.Mission(room));
        return true;
    }

    private void ResolveAttackRedirect(RuleBatchContext rules, string option)
    {
        var state = CurrentAttack;
        var position = state.Position!;
        if (option != Pass)
        {
            var original = board.Figures.Single(figure => figure.Id == position.Target.Id);
            state = state with { RedirectedFrom = state.RedirectedFrom ?? position.Target };
            var redirect = AttackScenario!.AttackRedirects!.Last(rule => rule.UnitDefId == original.UnitDefId);
            position = state.Candidates.SelectMany(candidate => candidate.Positions).ElementAt(ChoiceIndex(option));
            var replacement = FigureDamage.ChangeStrain(rules, position.Target.Id, StrainMode.Suffer, redirect.Strain);
            rules.Log(RuleTiming.AttackDeclare, $"{GroupDisplay.InSentence(room, board, replacement)}承受 {redirect.Strain} 点疲劳并替代攻击目标",
                AttackAudience(state.AttackerId, position.Target), changes: rules.TakeChanges(replacement.Id));
        }

        board.Attack = state with { Position = position, Candidates = [] };
        BeginAttackDeclaration(rules);
    }
}
