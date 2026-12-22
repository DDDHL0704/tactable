using Tactable.Server.Content;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private const string ReduceEntryCost = "entry.reduce";

    private IEnumerable<InteractionCandidate> EntryChecks(FigureView actor)
    {
        if (board.Activation is not { Id: not null } activation || activation.FigureId != actor.Id
            || activation.Seat != seat || board.ActionState.IsInsertedAction)
            yield break;
        foreach (var definition in TokenEntryCosts.Active(room, board, actor).Select(item => item.Definition).DistinctBy(d => d.Id))
        {
            var id = TokenEntryCosts.RuleId(definition);
            if (definition.EntryCost?.Attribute is not { } attribute
                || board.ActionState.EntryDiscounts?.ContainsKey(id) == true)
                continue;
            var unit = Find(room.Package.Units, actor.UnitDefId, unit => unit.Id, "单位");
            if (!FigureRules.CanTestAttribute(FigureRules.CurrentFace(unit, actor.IsWounded), attribute))
                continue;
            var check = new AttributeCheck(attribute, 1, RetainSuccesses: false);
            var rule = new InteractionRule(id, InteractionTargetKind.Figure, ReduceEntryCost, actor.Id, check,
                MovementPointCost: 0);
            yield return new(new("figure", actor.Id), rule,
                $"检定{AttributeNames.Display(attribute)}，降低进入{definition.NameZh ?? definition.Name}格的费用");
        }
    }

    internal string? EntryCheckLabel(FigureView actor) => EntryChecks(actor).FirstOrDefault()?.Label;
}
