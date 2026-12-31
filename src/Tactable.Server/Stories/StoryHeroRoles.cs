using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal const string HeroRoleChoiceKind = "story.assignRole";
    private sealed record HeroRoleChoice(PlacementFrame[] Frames, ChoiceContinuation Signals);

    // 换图后到重新部署前，英雄暂时没有坐标。按持有的标记总数分配，已激活也保留名额。
    private bool CanServe(FigureView figure) =>
        figure.Owner == "p2" && state.HeroGroups.Contains(figure.GroupId)
        && !figure.Defeated && !figure.IsWithdrawn && !state.EvacuatedFigures.Contains(figure.Id)
        && StoryVisibility.CanSeeFigure(board, figure.Id, "p2");

    public FigureView? HeroForRole(string id) =>
        state.HeroRoles.TryGetValue(id, out var hero)
            ? board.Figures.Find(figure => figure.Id == hero.FigureId && CanServe(figure)) : null;

    private bool HasRoleSlot(FigureView figure) => CanServe(figure)
        && board.Groups.Find(group => group.Id == figure.GroupId) is { } group
        && state.HeroRoles.Values.Count(role => group.FigureIds.Contains(role.FigureId)) < group.ActivationTokens;

    private StoryLog? AssignHeroRole(StoryAction action, string? timing)
    {
        if (state.HeroRoles.ContainsKey(action.Id!))
            return null;
        var chooser = action.ChooseSeat ?? "p2";
        var options = board.Figures.Where(figure => HasRoleSlot(figure) && StoryVisibility.CanSeeFigure(board, figure.Id, chooser))
            .Select(figure => new ChoiceOptionView(figure.Id, GroupDisplay.InSentence(room, board, figure, chooser))).ToArray();
        if (options.Length == 0)
            return new(action.Type, $"没有英雄可担任{action.RoleLabel}", chooser);

        var data = new HeroRoleChoice([.. placementFrames], SaveChoiceSignals(timing));
        batch!.Ask(chooser, HeroRoleChoiceKind, $"哪名英雄担任{action.RoleLabel}？", options,
            HeroRoleChoiceKind, JsonSerializer.SerializeToElement(data, Database.Json), source: ChoiceSource.Mission(room));
        return null;
    }

    public void ResumeHeroRole(string option, JsonElement data)
    {
        var pending = data.Deserialize<HeroRoleChoice>(Database.Json)!;
        RestoreChoiceSignals(pending.Signals);
        placementFrames.AddRange(pending.Frames);
        var frame = placementFrames[^1];
        var action = script.Events.Single(item => item.Id == frame.EventId).Actions![frame.NextAction - 1];
        var chooser = action.ChooseSeat ?? "p2";
        var figure = board.Figures.Find(item => item.Id == option && HasRoleSlot(item)
            && StoryVisibility.CanSeeFigure(board, item.Id, chooser));
        if (figure is null || !state.HeroRoles.TryAdd(action.Id!, new(option, action.RoleLabel!, action.BlockDeclarationWhenGuarded)))
            throw new OperationError("不能为该英雄分配此岗位");
        RecordAction(frame, new(action.Type, $"{GroupDisplay.InSentence(room, board, figure, chooser)}担任{action.RoleLabel}", chooser));
        CheckResult(frame.Timing);
        ResumeActionFrames(pending.Signals.Timing);
    }
}
