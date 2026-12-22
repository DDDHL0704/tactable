using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Stories;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static bool ControlBlocked(RoomState room, BoardState board, FigureView figure)
    {
        if (room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.ControlCheck)) != true)
            return false;

        var window = new EffectWindow(figure.Owner, figure.Id, Values: Fields(
            ("control.figure", figure.Id), ("control.figureCost", FigureCost(room, board, figure))));
        var trigger = new RuleTrigger(RuleTiming.ControlCheck, figure.Id,
            JsonSerializer.SerializeToElement(window, Database.Json), figure.Owner);
        var rules = new RuleBatchContext(room, board, figure.Owner, null, ProjectedHooks,
            new("control-check"), preview: true);
        window = ReadWindow(rules, trigger);

        foreach (var source in Discover(rules, trigger))
        {
            var operation = source.Definition.Operations[0];
            var execution = new EffectExecution(rules, new(source, trigger, window));
            var applies = operation.Arguments?.TryGetValue("target", out var value) == true
                ? execution.MatchesFigureScope(value.Deserialize<TargetSpec>(Database.Json)!, figure.Id)
                : source.FigureId == figure.Id;
            if (applies && execution.Matches(source.Definition.Conditions))
                return true;
        }
        return false;
    }
}

internal sealed record ControlReduction(string Kind, string Id, string Seat);

internal sealed partial class EffectExecution
{
    private bool SourceControlsToken(string reference)
    {
        if (Board.Story is not { } story
            || Board.Figures.Find(item => item.Id == Source.FigureId) is not { } actor
            || !EffectRuntime.InPlay(actor) || actor.IsIncapacitated
            || MissionAffiliation.Seat(rules.Room.Package, actor) != Seat
            || Board.Tokens.Find(item => story.Tokens.GetValueOrDefault(item.Id)?.Ref == reference) is not { } token
            || !token.FaceUp || token.IsIncapacitated || token.CarrierFigureId is not null
            || !StoryVisibility.CanSeeToken(story, token.Id, null))
            return false;

        // 同阵营其他棋子控制标记时，来源本人也必须参与控制。
        var geometry = TableGeometry.For(Board, rules.Room.Package);
        return geometry.Distance(MeasureTarget.ForFigure(actor.Id),
                   TableGeometry.TokenEndpoint(rules.Room, Board, token)) is <= 1
            && !EffectRuntime.ControlBlocked(rules.Room, Board, actor)
            && TableGeometry.TokenController(rules.Room, Board, token, geometry) == Seat;
    }

    private void ClaimTerminals()
    {
        if (rules.Room.Mode != "skirmish")
            return;
        Board.Effects.TerminalController = Seat;
        state.Details.Add($"{rules.Room.Seats[Seat].Label}本轮控制所有终端。");
        state.Changed = true;
    }

    // 选择和判定使用同一组区域。剧本保留同名区域的定义，未揭示的区域也不能由地图补回。
    private IEnumerable<StoryRegion> ControlRegions()
    {
        var stage = CurrentStage();
        foreach (var region in StoryDeploymentCells.ResolveRegions(stage, Board))
            yield return region;
        foreach (var region in SkirmishRegions.For(rules.Room, Board, Seat))
            yield return region;
        if (rules.Room.Mode != "skirmish" || Board.Map.TileCells is not { } tiles)
            yield break;
        foreach (var (id, cells) in tiles)
        {
            if (stage?.Regions?.Any(region => region.Id == id) == true)
                continue;
            var label = $"{id}（{CellLabel.For(cells[0][0], cells[0][1])}）";
            yield return new StoryRegion(id, label, null, cells, null) { ControlTile = true };
        }
    }

    private void ReduceOpponentControl()
    {
        if (rules.Room.Mode != "skirmish" || Source.FigureId is not { } actor)
            return;
        var geometry = TableGeometry.For(Board, rules.Room.Package);
        var from = MeasureTarget.ForFigure(actor);
        var options = new List<ChoiceOptionView>();
        var scoring = SkirmishControl.Rule(rules.Room, Board);
        foreach (var token in Board.Tokens)
        {
            if (!token.FaceUp && !(scoring?.BackPoints is not null && scoring.TokenDefId == token.DefId)
                || Board.Interaction.Carriers.ContainsKey(token.Id)
                || geometry.Distance(from, TableGeometry.TokenEndpoint(rules.Room, Board, token)) is not (0 or 1))
                continue;
            var label = token.FaceUp ? token.Label : "背面任务标记";
            options.Add(new($"token:{token.Id}", $"{label}（{CellLabel.For(token.X, token.Y)}）") { Cell = new(token.X, token.Y) });
        }

        var tiles = ControlRegions().Where(region => region.ControlTile).ToArray();
        foreach (var tile in tiles)
            if (tile.Cells.Any(cell => geometry.Distance(from, MeasureTarget.At(new Cell(cell[0], cell[1]))) is 0 or 1))
                options.Add(new($"tile:{tile.Id}", $"板块「{ContentName.Display(tile.Name, tile.NameZh)}」"));
        // 旧场景只提供底图，不能把任意部署区或任务区域当成板块。
        if (tiles.Length == 0)
            options.Add(new("@manual", "板块未标注，手动结算"));

        var selected = Pick("controlTarget", [.. options], "选择所在或相邻的板块或标记", always: true);
        if (selected is null)
            return;
        if (selected == "@manual")
        {
            rules.Log(RuleTiming.CommandCardPlay, "板块未标注，请手动结算本轮的控制人数修正。");
            return;
        }
        var parts = selected.Split(':', 2);
        var opponent = EffectRuntime.Opponent(Seat);
        Board.Effects.ControlReductions.Add(new(parts[0], parts[1], opponent));
        var target = options.Single(option => option.Id == selected);
        state.Details.Add($"本轮计算{target.Label}的控制权时，{rules.Room.Seats[opponent].Label}少计一枚棋子。");
        state.Changed = true;
    }
}
