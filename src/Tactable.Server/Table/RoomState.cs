using Tactable.Server.Content;

namespace Tactable.Server.Table;

internal sealed record SeatState(string Label, Guid? PlayerId = null, string? Nickname = null);
internal sealed record ZoneState(string Id, string? Owner, string Kind, string Name, string Visibility, List<CardView> Cards)
{
    public ZoneView View(string? seat)
    {
        var visible = Visibility == "all" || (Visibility == "owner" && seat is not null && seat == Owner);
        return new(Id, Owner, Kind, Name, Visibility, Cards.Count,
            Cards.Select((card, index) => visible ? card : new CardView(index.ToString(), null, false, false)).ToArray());
    }
}

internal sealed record BoardState(MapDef Map, int Round, string Initiative)
{
    public List<GroupView> Groups { get; init; } = [];
    public List<FigureView> Figures { get; init; } = [];
    public List<TokenView> Tokens { get; init; } = [];
    public List<ZoneState> Zones { get; init; } = [];
    public List<TrackerView> Trackers { get; init; } = [];
}

internal sealed record RoomState(
    string RoomId, string Code, string Name, string Mode, PackageDef Package, string ScenarioId,
    DateTimeOffset UpdatedAt, Dictionary<string, SeatState> Seats, BoardState Board)
{
    public long Seq { get; init; }
    public List<LogEntry> Log { get; init; } = [];
    public List<ChatEntry> Chat { get; init; } = [];

    public string? SeatOf(Guid player) => Seats.FirstOrDefault(entry => entry.Value.PlayerId == player).Key;

    public TableView View(Guid player, HashSet<Guid> connected)
    {
        var seat = SeatOf(player);
        return new(RoomId, Code, Name, Mode, Package.Id, ScenarioId, Seq, Board.Round, Board.Initiative,
            seat, SeatViews(connected), Board.Map, Board.Groups, Board.Figures, Board.Tokens,
            Board.Zones.Select(zone => zone.View(seat)).ToArray(), Board.Trackers, [], Log, Chat);
    }

    public Dictionary<string, SeatView> SeatViews(HashSet<Guid> connected) =>
        Seats.ToDictionary(pair => pair.Key, pair => new SeatView(pair.Value.Label,
            pair.Value.PlayerId?.ToString(), pair.Value.Nickname,
            pair.Value.PlayerId is { } player && connected.Contains(player)));

    public static RoomState Create(CreateRoom request, PackageDef package, ScenarioDef scenario, string code)
    {
        var campaign = request.Mode == "campaign";
        var definitions = package.Tokens.ToDictionary(token => token.Id);
        var board = new BoardState(package.Maps.Single(map => map.Id == scenario.MapId), 1, campaign ? "p2" : "p1")
        {
            Tokens = scenario.Tokens.Select(token =>
            {
                var definition = definitions[token.DefId];
                return new TokenView(NewId(), definition.Id, definition.Name, definition.Color, token.X, token.Y, true, null);
            }).ToList()
        };

        return new(NewId(), code, request.Name.Trim(), request.Mode, package, scenario.Id, DateTimeOffset.UtcNow,
            new()
            {
                ["p1"] = new(campaign ? "指挥官" : "红方"),
                ["p2"] = new(campaign ? "英雄方" : "蓝方")
            }, board);
    }

    public static string NewId() => Guid.NewGuid().ToString("N");
}

internal sealed record CreateRoom(string Name, string Mode, string PackageId, string ScenarioId);
internal sealed record RoomSummary(
    string RoomId, string Code, string Name, string Mode, string PackageId,
    Dictionary<string, SeatView> Seats, DateTimeOffset UpdatedAt);
