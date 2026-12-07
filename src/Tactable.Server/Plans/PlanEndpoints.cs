using Tactable.Server.Content;

namespace Tactable.Server.Plans;

internal static class PlanEndpoints
{
    public static void MapPlanEndpoints(this WebApplication app)
    {
        var endpoints = app.MapGroup("/api/plans");
        endpoints.MapGet("", (string packageId, HttpRequest request, PlanStore store) =>
            WithPlayer(request, player => Results.Ok(store.List(player, packageId))));
        endpoints.MapGet("/{id:guid}", (Guid id, HttpRequest request, PlanStore store) =>
            WithPlayer(request, player => store.Get(player, id) is { } plan ? Results.Ok(plan) : Results.NotFound()));
        endpoints.MapPut("/{id:guid}", (Guid id, SavePlan plan, HttpRequest request, PlanStore store, PackageStore packages) =>
            WithPlayer(request, player =>
            {
                if (id == Guid.Empty || !Valid(plan))
                    return Results.BadRequest(new { error = "请填写方案名称、内容包及有效的单位或卡牌数量" });
                if (packages.Get(plan.PackageId) is null)
                    return Results.BadRequest(new { error = "找不到内容包" });
                return store.Save(player, id, plan) is { } saved ? Results.Ok(saved) : Results.NotFound();
            }));
        endpoints.MapDelete("/{id:guid}", (Guid id, HttpRequest request, PlanStore store) =>
            WithPlayer(request, player => store.Delete(player, id) ? Results.NoContent() : Results.NotFound()));
    }

    private static IResult WithPlayer(HttpRequest request, Func<Guid, IResult> action)
    {
        return Guid.TryParse(request.Headers["X-Player-Id"], out var player) && player != Guid.Empty
            ? action(player) : Results.BadRequest(new { error = "X-Player-Id 须为玩家 UUID" });
    }

    private static bool Valid(SavePlan plan) =>
        !string.IsNullOrWhiteSpace(plan.Name) && !string.IsNullOrWhiteSpace(plan.PackageId)
        && plan.Groups is not null && plan.Cards is not null
        && (plan.Groups.Length > 0 || plan.Cards.Length > 0)
        && plan.Groups.All(group => group is { Count: > 0 } && !string.IsNullOrWhiteSpace(group.UnitDefId))
        && plan.Cards.All(card => card is { Count: > 0 } && !string.IsNullOrWhiteSpace(card.CardDefId));
}
