namespace Tactable.Server.Campaigns;

internal static class CampaignEndpoints
{
    public static void MapCampaignEndpoints(this WebApplication app)
    {
        var endpoints = app.MapGroup("/api/campaigns");
        endpoints.MapGet("", (CampaignStore store) => store.List());
        endpoints.MapGet("/{id}", (string id, CampaignStore store) =>
            store.Get(id) is { } campaign ? Results.Ok(campaign) : Results.NotFound());
        endpoints.MapPost("", (CreateCampaign request, CampaignStore store) => Run(() =>
        {
            var campaign = store.Create(request);
            return Results.Created($"/api/campaigns/{campaign.Id}", campaign);
        }));
        endpoints.MapPut("/{id}", (string id, UpdateCampaign request, CampaignStore store) =>
            Run(() => Results.Ok(store.Update(id, request))));
        endpoints.MapDelete("/{id}", (string id, CampaignStore store) => Run(() =>
        {
            store.Delete(id);
            return Results.NoContent();
        }));
    }

    public static IResult Error(CampaignException exception) =>
        Results.Json(new { error = exception.Message }, statusCode: exception.StatusCode);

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
