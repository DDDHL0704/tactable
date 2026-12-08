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
