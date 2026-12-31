using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal StoryDoorPlacementView? DoorPlacementView(string? seat)
    {
        if (script.DoorPlacement is not { } rule || DoorPlacementActor(seat, rule) is null)
            return null;
        var placements = DoorPlacementHealth(rule) > 0 && Tracker(rule.ReserveTrackerId).Value > 0
            ? DoorPlacementEdges(rule.EdgeCount).Select(edges => edges[0]).ToArray() : [];
        var openings = state.PlacedDoors.Keys.ToArray();
        return placements.Length == 0 && openings.Length == 0
            ? null : new(rule.EdgeCount, rule.StrainCost, placements, openings);
    }

    internal string UseDoorPlacement(RuleBatchContext rules, string? edgeId, string? doorId)
    {
        if ((edgeId is null) == (doorId is null))
            throw new OperationError("请选择放门的起始地图边或要打开的门");
        if (script.DoorPlacement is not { } rule || DoorPlacementActor(rules.Seat, rule) is not { } actor)
            throw new OperationError("当前英雄不能放门或开门");

        var health = DoorPlacementHealth(rule);
        StoryDoor door;
        if (edgeId is not null)
        {
            if (health <= 0 || Tracker(rule.ReserveTrackerId).Value <= 0)
                throw new OperationError("当前没有可放置的门");
            var edges = DoorPlacementEdges(rule.EdgeCount).FirstOrDefault(edges => edges[0] == edgeId)
                ?? throw new OperationError("这条边放不了门，换条边");
            // 用新的门编号。领取过的剧本门可能仍有首开记录，也可能占用同一段边。
            door = new(RoomState.NewId(), edges, NameZh: "放置的门");
        }
        else
        {
            if (!state.PlacedDoors.TryGetValue(doorId!, out var placed))
                throw new OperationError("找不到英雄放置的门");
            door = placed;
        }

        FigureDamage.ChangeStrain(rules, actor.Id, StrainMode.Pay, rule.StrainCost);
        state.DoorPlacementActivationId = board.Activation!.Id;
        if (edgeId is null)
        {
            DoorObjects.Remove(board, door);
            ChangeDoorReserve(rule.ReserveTrackerId, 1);
            return $"{GroupDisplay.InSentence(room, board, actor)}打开并领取放置的门";
        }

        board.Map = board.Map with
        {
            Edges = [.. board.Map.Edges, .. door.EdgeIds.Select(id => new EdgeDef(id, "door", false))]
        };
        state.PlacedDoors.Add(door.Id, door);
        board.DoorObjects.Add(door.Id, new(RoomState.NewId(), health, 0, Locked: true)
        {
            AttackRules = new() { Defense = new() { Block = rule.Block } }
        });
        ChangeDoorReserve(rule.ReserveTrackerId, -1);
        return $"{GroupDisplay.InSentence(room, board, actor)}放置锁门";
    }

    private FigureView? DoorPlacementActor(string? seat, StoryDoorPlacement rule)
    {
        if (seat != "p2" || IsEnded || state.DeploymentWindowOpen
            || room.PendingBatch is not null || board.Phase != BoardState.ActivationPhase
            || board.Activation is not { Id: { } id, Seat: "p2", FigureId: { } figureId }
            || id == state.DoorPlacementActivationId || !state.LastTriggered.ContainsKey(rule.AfterEventId))
            return null;
        var actor = board.Figures.Find(figure => figure.Id == figureId && IsDeployed(figure));
        return actor is not null && FigureDamage.IsHero(room, board, actor)
            && FigureDamage.Endurance(room, board, actor) is { } endurance && endurance - actor.Strain >= rule.StrainCost
                ? actor : null;
    }

    private int DoorPlacementHealth(StoryDoorPlacement rule) =>
        (int)Math.Clamp(Amount(rule.Health), 0, int.MaxValue);

    private void ChangeDoorReserve(string id, int amount) =>
        SetTracker(id, Tracker(id).Value + amount, false);

    private IEnumerable<string[]> DoorPlacementEdges(int length)
    {
        var map = board.Map;
        var occupied = map.Edges.Select(edge => edge.Id).ToHashSet();
        var figures = board.Figures.Where(figure => IsDeployed(figure) && (figure.W > 1 || figure.H > 1)).ToArray();
        for (var y = 0; y < map.Height; y++)
        for (var x = 0; x < map.Width; x++)
        {
            if (x > 0 && length <= map.Height - y
                && Enumerable.Range(0, length).All(i => CanSeparate(x - 1, y + i, x, y + i, $"v:{x},{y + i}")))
                yield return Enumerable.Range(0, length).Select(i => $"v:{x},{y + i}").ToArray();
            if (y > 0 && length <= map.Width - x
                && Enumerable.Range(0, length).All(i => CanSeparate(x + i, y - 1, x + i, y, $"h:{x + i},{y}")))
                yield return Enumerable.Range(0, length).Select(i => $"h:{x + i},{y}").ToArray();
        }

        bool CanSeparate(int x1, int y1, int x2, int y2, string edge) =>
            PackageValidation.IsPlayableCell(map, x1, y1) && PackageValidation.IsPlayableCell(map, x2, y2)
            && !occupied.Contains(edge) && !figures.Any(figure => figure.X <= x1 && figure.Y <= y1
                && x2 < figure.X + figure.W && y2 < figure.Y + figure.H);
    }
}
