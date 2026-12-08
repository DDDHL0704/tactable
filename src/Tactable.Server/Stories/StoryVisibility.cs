using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal static class StoryVisibility
{
    public static bool Allows(string? audience, string? seat) =>
        audience is null or "all" || seat == "p1" || seat == audience;

    public static string? Intersect(string? first, string? second)
    {
        if (first is null or "all")
            return second;
        if (second is null or "all" || first == second)
            return first;
        return "p1";
    }

    public static bool CanSeeToken(StoryState story, string tokenId, string? seat) =>
        Allows(story.Tokens.GetValueOrDefault(tokenId)?.Audience, seat);

    public static bool CanSeeGroup(BoardState board, string groupId, string? seat) =>
        seat == "p1" || board.Story?.UnrevealedReserveGroups.ContainsKey(groupId) != true;

    public static bool CanSeeFigure(BoardState board, string figureId, string? seat) =>
        seat == "p1" || board.Story?.UnrevealedReserveGroups.Values.Any(ids => ids.Contains(figureId)) != true;

    public static TokenView RequireToken(BoardState board, string tokenId, string seat)
    {
        var token = board.Tokens.Find(token => token.Id == tokenId);
        if (token is null || !CanSeeToken(board.Story!, tokenId, seat))
            throw new OperationError("找不到标记物");
        return token;
    }

    public static IReadOnlyList<LogEntry> Log(RoomState room, string? seat) => room.Log
        .Where(entry => Allows(entry.Audience, seat)).Select(entry => entry with { Audience = null }).ToArray();

    public static StoryView? View(RoomState room, string? seat)
    {
        if (room.Board.Story is not { } story)
            return null;
        var script = room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId).Script!;
        var definitions = script.Events.ToDictionary(item => item.Id);
        var events = story.Events.Where(item => Allows(definitions[item.Id].Audience, seat)).Select(item =>
        {
            var definition = definitions[item.Id];
            return new StoryEventView(item.Id, item.Seq, new(definition.Name, definition.NameZh), definition.Story,
                item.Actions.Where(action => Allows(action.Audience, seat)).Select(action => action.Text).ToArray());
        }).ToArray();
        var objectives = story.Objectives.Where(objective => Allows(objective.Audience ?? objective.Seat, seat)).ToArray();
        var result = script.Results.FirstOrDefault(result => result.Id == story.ResultId);
        var stage = script.FindMapStage(story.MapStageId, room.Board.Map)!;
        return new(story.StorybookId, story.MissionId, story.MissionNo, script.Briefing, objectives, events, stage.Doors ?? [])
        {
            MapStageId = script.MapStages is { Length: > 0 } ? story.MapStageId : null,
            Opening = story.Opening,
            Result = result is null ? null : new(result.Id, result.Winner, result.Story,
                story.Resolution?.Epilogue, story.Resolution?.After, story.Resolution?.RewardPreview),
            Script = seat == "p1" ? script : null,
            Pending = seat == "p1" ? StoryEngine.Pending(room)
                .Select(item => new StoryPending(item.Id, new(item.Name, item.NameZh), item.Hint!)).ToArray() : null,
            SetupNotes = seat == "p1" ? story.SetupNotes.ToArray() : null,
            ActiveRegions = seat == "p1" ? story.ActiveRegions.ToArray() : null,
            DeployRegions = (stage.Regions ?? [])
                .Where(region => region.Deployment is not null && story.ActiveRegions.Contains(region.Id)).ToArray()
        };
    }

    public static TokenView[] Tokens(BoardState board, string? seat) => board.Tokens
        .Where(token => CanSeeToken(board.Story!, token.Id, seat))
        .Select(token => token.FaceUp || seat == "p1" ? token : token with { DefId = null, Label = "暗面标记", Color = null })
        .ToArray();
}
