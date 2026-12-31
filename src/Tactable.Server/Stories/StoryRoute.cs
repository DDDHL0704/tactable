using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    // 公开过的进区条款才能预报。只问触发条件，不调用 AfterOperation、揭图或写已触发次数。
    internal void RouteEvents(FigureView mover, MovementFootprint before, MovementFootprint after,
        HashSet<string> seen, List<RouteEvent> events)
    {
        if (batch is null || state.EarlyRevealedEvents.Count == 0 && state.Events.Count == 0)
            return;
        foreach (var item in script.Events)
        {
            if (item.Mode == "manual" || item.Audience is not (null or "all")
                || item.When is not { Type: "figure", State: "entered", RegionId: { } region }
                || item.When.Refs is not null || seen.Contains("story:" + item.Id)
                || !state.EarlyRevealedEvents.ContainsKey(item.Id) && !state.Events.Any(e =>
                    e.Id == item.Id && StoryVisibility.CanSeeEvent(item, e.Actions, null))
                || !Regions.Any(r => r.Id == region && !r.PrivateLocation) || !CanRun(item))
                continue;
            batch.RegionMovement = new(board.Map.Id, mover.Id, before.Cell, [after.Cell])
                { StartFootprint = before, Footprints = [after] };
            if (!Matches(item.When, null))
                continue;
            var cells = Regions.Single(r => r.Id == region).Cells;
            var at = after.Cells().Except(before.Cells()).FirstOrDefault(c =>
                cells.Any(p => p[0] == c.X && p[1] == c.Y), after.Cell);
            var label = item.NameZh ?? item.Name;
            // 提前揭示只公开标题和提示，不能预先展开事件正文。
            if (state.EarlyRevealedEvents.ContainsKey(item.Id) || item.Choice is not null)
                events.Add(new(at, "reaction", SourceLabel: label, Possible: true));
            else
                foreach (var action in item.Actions ?? [])
                {
                    if (action.Audience is not (null or "all"))
                        continue;
                    if (action.Type == "figure.adjust" && action.Selector?.Match == "entered" && action.Damage is > 0)
                        events.Add(new(at, "damage", SourceLabel: label, Amount: action.Damage, TargetId: mover.Id));
                    else if (action.Type == "map.switch" || action.Type == "figure.evacuate" && action.Selector?.Match == "entered")
                        events.Add(new(at, "stop", SourceLabel: label));
                    else
                        events.Add(new(at, "reaction", SourceLabel: label, Possible: true));
                }
            seen.Add("story:" + item.Id);
        }
    }
}
