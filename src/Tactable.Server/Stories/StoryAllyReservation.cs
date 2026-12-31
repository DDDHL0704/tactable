using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal sealed record AllyReservation(string UnitDefId, string GroupId);

internal sealed partial class StoryEngine
{
    internal const string AllyReservationChoice = "story.reserveAlly";

    private StoryLog? ChooseReservedAlly(StoryAction action, string? timing)
    {
        var options = room.Package.Units.Where(unit => action.UnitDefIds!.Contains(unit.Id)
                && !board.Groups.Any(group => group.UnitDefId == unit.Id)
                && !script.Setup!.Groups.Any(group => group.UnitDefId == unit.Id))
            .Select(unit => new ChoiceOptionView(unit.Id, ContentName.Display(unit.Name, unit.NameZh))).ToArray();
        if (options.Length == 0)
            throw new OperationError("没有可暂置的盟友");
        var pending = new ActionContinuation([.. placementFrames], SaveChoiceSignals(timing));
        batch!.Ask("p2", AllyReservationChoice, "哪名盟友先留在场外？", options, AllyReservationChoice,
            JsonSerializer.SerializeToElement(pending, Database.Json), source: ChoiceSource.Mission(room), hideOptionCount: true);
        return null;
    }

    internal void ResumeAllyReservation(string option, JsonElement data)
    {
        var pending = data.Deserialize<ActionContinuation>(Database.Json)!;
        RestoreChoiceSignals(pending.Signals);
        placementFrames.AddRange(pending.Frames);
        var frame = placementFrames[^1];
        var action = script.Setup!.Actions![frame.NextAction - 1];
        var unit = room.Package.Units.Single(item => item.Id == option);
        var group = BoardActions.AddGroup(board, unit, "p2", ContentName.Display(unit.Name, unit.NameZh));
        // 选择结果公开。落位前沿用预备组的隔离，落位后仍保留对手的阵容限制。
        state.UnrevealedReserveGroups.Add(group.Id, group.FigureIds);
        state.SetAsideAllies.Add(action.ReservationId!, new(unit.Id, group.Id));
        RecordAction(frame, new(action.Type, $"暂置盟友 {group.Label}"));
        ResumeActionFrames(pending.Signals.Timing);
    }

    private FigureView[] ReservedAllyFigures(string id) =>
        state.SetAsideAllies.TryGetValue(id, out var ally) && state.UnrevealedReserveGroups.ContainsKey(ally.GroupId)
            ? board.Figures.Where(figure => figure.GroupId == ally.GroupId).ToArray() : [];
}
