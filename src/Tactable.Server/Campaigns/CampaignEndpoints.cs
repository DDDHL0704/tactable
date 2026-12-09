using System.Globalization;
using Microsoft.Net.Http.Headers;

namespace Tactable.Server.Campaigns;

internal static class CampaignEndpoints
{
    public static void MapCampaignEndpoints(this WebApplication app)
    {
        var endpoints = app.MapGroup("/api/campaigns");
        endpoints.MapGet("", (HttpRequest http, CampaignStore store) => store.List(Player(http)));
        endpoints.MapGet("/{id}", (string id, HttpRequest http, CampaignStore store) => Run(() =>
        {
            var player = Player(http);
            return store.Get(id, player) is { } campaign ? Results.Ok(CampaignView.Create(campaign, player)) : Results.NotFound();
        }));
        endpoints.MapPost("", (CreateCampaign request, HttpRequest http, CampaignStore store) => Run(() =>
        {
            var player = Player(http);
            var campaign = store.Create(request, player);
            return Results.Created($"/api/campaigns/{campaign.Id}", CampaignView.Create(campaign, player));
        }));
        endpoints.MapPost("/{id}/join", (string id, HttpRequest http, CampaignStore store) => Run(() =>
        {
            var player = Player(http);
            return Results.Ok(CampaignView.Create(store.Join(id, player), player));
        }));
        endpoints.MapPut("/{id}", (string id, UpdateCampaign request, HttpRequest http, CampaignStore store) => Run(() =>
        {
            var player = Player(http);
            return Results.Ok(CampaignView.Create(store.Update(id, request, player), player));
        }));
        endpoints.MapPut("/{id}/story/side-choices", (string id, SideChoicesRequest request, HttpRequest http, CampaignStore store) => Run(() =>
        {
            var player = Player(http);
            return Results.Ok(CampaignView.Create(store.RegisterChoices(id, request, player), player));
        }));
        endpoints.MapPost("/{id}/story/skip", (string id, SkipStoryStepRequest request, HttpRequest http, CampaignStore store) => Run(() =>
        {
            var player = Player(http);
            return Results.Ok(CampaignView.Create(store.SkipStep(id, request, player), player));
        }));
        var preparation = endpoints.MapGroup("/{id}/preparation");
        preparation.MapPost("/setup", (string id, SetupPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.setup", (campaign, seat) => PreparationRules.Setup(campaign, seat, request)));
        preparation.MapPost("/side-deck/join", (string id, HttpRequest http, CampaignStore store) => Run(() =>
        {
            var player = Player(http);
            return Results.Ok(CampaignView.Create(store.JoinSideDeck(id, player), player));
        }));
        preparation.MapPost("/side-deck", (string id, ChooseSideDeck request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.side-deck",
                (campaign, seat) => CampaignSideDeck.Choose(campaign, seat, request)));
        preparation.MapPost("/buy", (string id, BuyPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.buy", (campaign, seat) => PreparationRules.Buy(campaign, seat, request)));
        preparation.MapPost("/sell", (string id, SellPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.sell", (campaign, seat) => PreparationRules.Sell(campaign, seat, request)));
        preparation.MapPost("/undo", (string id, VersionPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.undo", PreparationRules.Undo));
        preparation.MapPost("/finish", (string id, VersionPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.finish", PreparationRules.Finish));
        preparation.MapPost("/resolve-agenda", (string id, ResolveAgendaPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.resolve-agenda",
                (campaign, seat) => PreparationRules.ResolveAgenda(campaign, seat, request)));
        preparation.MapPost("/adjust", (string id, AdjustPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.adjust", (campaign, seat) => PreparationRules.Adjust(campaign, seat, request)));
        endpoints.MapDelete("/{id}", (string id, HttpRequest http, CampaignStore store) => Run(() =>
        {
            store.Delete(id, Player(http), DeleteVersion(http));
            return Results.NoContent();
        }));
    }

    internal static Guid? Player(HttpRequest request) => Guid.TryParse(request.Headers["X-Player-Id"], out var player)
        && player != Guid.Empty ? player : null;

    public static IResult Error(CampaignException exception) => exception.Latest is { } campaign
        ? Results.Conflict(new { code = CampaignException.VersionConflict, error = exception.Message, campaign })
        : Results.Json(new { error = exception.Message }, statusCode: exception.StatusCode);

    private static IResult Prepare(string id, HttpRequest request, CampaignStore store, int? version, string operation,
        Func<Campaign, string, Campaign> change) => Run(() =>
    {
        var player = Player(request);
        return Results.Ok(CampaignView.Create(store.Prepare(id, player, version, operation, change), player));
    });

    private static int? DeleteVersion(HttpRequest request)
    {
        if (!request.Headers.TryGetValue(HeaderNames.IfMatch, out var values))
            return null;
        var tag = values.ToString().Trim();
        if (tag.Length >= 3 && tag[0] == '"' && tag[^1] == '"'
            && int.TryParse(tag.AsSpan(1, tag.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            return version;
        throw new CampaignException(StatusCodes.Status400BadRequest, "If-Match 须填写带引号的存档版本");
    }

    private static IResult Run(Func<IResult> action)
    {
        try
        {
            return action();
        }
        catch (CampaignException exception)
        {
            return Error(exception);
        }
    }
}
