using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Net.Http.Headers;
using Tactable.Server.Table;

namespace Tactable.Server.Campaigns;

internal static class CampaignEndpoints
{
    public static void MapCampaignEndpoints(this WebApplication app)
    {
        var endpoints = app.MapGroup("/api/campaigns");
        endpoints.MapGet("/{id}/recovery-code", (string id, HttpContext http, CampaignStore store) =>
            OwnCode(id, http, store, rotate: false));
        endpoints.MapPost("/{id}/recovery-code/rotate", (string id, HttpContext http, CampaignStore store) =>
            OwnCode(id, http, store, rotate: true));
        endpoints.MapPost("/recover", Recover);
        endpoints.MapGet("", (HttpRequest http, CampaignStore store) => store.List(Player(http)));
        endpoints.MapGet("/active-choices", (HttpRequest http, HttpResponse response, RoomService rooms) =>
        {
            response.Headers.CacheControl = "private, no-store";
            return rooms.ActiveCampaignChoices(Player(http));
        });
        endpoints.MapGet("/{id}", (string id, HttpRequest http, CampaignStore store) => Run(() =>
        {
            var player = Player(http);
            return store.Get(id, player) is { } campaign ? Results.Ok(CampaignView.Create(campaign, player)) : Results.NotFound();
        }));
        endpoints.MapGet("/{id}/package", (string id, HttpRequest http, CampaignStore store) => Run(() =>
        {
            http.HttpContext.Response.Headers.CacheControl = "private, no-store";
            var player = Player(http);
            if (store.Get(id, player) is not { Story: { } story } campaign
                || CampaignStoryView.Create(campaign, player) is not { } view)
                return Results.NotFound();

            // 预选剧情任务也只展示本席实际拿到的候选，不能把整本书的分支一起给出去。
            var options = view.Choice?.Options;
            return Results.Ok(Content.PackageEndpoints.PlayerPackage(story.Package, (book, mission) =>
                book.Id == story.StorybookId && (mission.Id == view.Active
                    || view.ChoicesBy is null && view.Next.Contains(mission.Id)
                    || options?.Any(option => option.Id == $"mission:{mission.Id}") == true)));
        }));
        endpoints.MapPost("", (CreateCampaign request, HttpRequest http, CampaignStore store) => Run(() =>
        {
            var player = Player(http);
            var campaign = store.Create(request, player);
            return Results.Created($"/api/campaigns/{campaign.Id}", CampaignView.Create(campaign, player));
        }));
        endpoints.MapPost("/{id}/join", (string id, HttpRequest http, RoomService rooms) =>
            Join(id, http, rooms, sideDeckOnly: false));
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
        endpoints.MapPost("/{id}/story/choice", ResolveBranch);
        var preparation = endpoints.MapGroup("/{id}/preparation");
        preparation.MapPost("/setup", (string id, SetupPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.setup", (campaign, seat) => PreparationRules.Setup(campaign, seat, request)));
        preparation.MapPost("/side-deck/join", (string id, HttpRequest http, RoomService rooms) =>
            Join(id, http, rooms, sideDeckOnly: true));
        preparation.MapPost("/side-deck", (string id, ChooseSideDeck request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.side-deck",
                (campaign, seat) => CampaignSideDeck.Choose(campaign, seat, request)));
        preparation.MapPost("/buy", (string id, BuyPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.buy", (campaign, seat) => PreparationRules.Buy(campaign, seat, request)));
        preparation.MapPost("/sell", (string id, SellPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.sell", (campaign, seat) => PreparationRules.Sell(campaign, seat, request)));
        preparation.MapPost("/undo", (string id, VersionPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.undo", PreparationRules.Undo));
        preparation.MapPost("/finish-class", (string id, VersionPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.finish-class", PreparationRules.FinishClass));
        preparation.MapPost("/finish", (string id, VersionPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.finish", PreparationRules.Finish));
        preparation.MapPost("/resolve-agenda", (string id, ResolveAgendaPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.resolve-agenda",
                (campaign, seat) => PreparationRules.ResolveAgenda(campaign, seat, request)));
        preparation.MapPut("/loadout-editing", (string id, SetLoadoutEditing request, HttpRequest http, CampaignStore store) => Run(() =>
        {
            store.SetLoadoutEditing(id, Player(http), request);
            return Results.NoContent();
        }));
        preparation.MapPut("/loadout", (string id, SetMissionLoadout request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.loadout", (campaign, seat) => CampaignLoadout.Set(campaign, seat, request)));
        preparation.MapPost("/adjust", (string id, AdjustPreparation request, HttpRequest http, CampaignStore store) =>
            Prepare(id, http, store, request.Version, "preparation.adjust", (campaign, seat) => PreparationRules.Adjust(campaign, seat, request)));
        endpoints.MapDelete("/{id}", (string id, HttpRequest http, CampaignStore store) => Run(() =>
        {
            store.Delete(id, Player(http), DeleteVersion(http));
            return Results.NoContent();
        }));
    }

    private static async Task<IResult> Join(string id, HttpRequest http, RoomService rooms, bool sideDeckOnly)
    {
        try
        {
            var player = Player(http);
            return Results.Ok(CampaignView.Create(await rooms.JoinCampaign(id, player, sideDeckOnly), player));
        }
        catch (CampaignException exception)
        {
            return Error(exception);
        }
    }

    private static IResult InvalidPlayer() =>
        Results.BadRequest(new { code = "invalid_player", error = "请提供有效的玩家编号" });

    private static IResult OwnCode(string id, HttpContext http, CampaignStore store, bool rotate)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (Player(http.Request) is not { } player)
            return InvalidPlayer();
        return store.OwnCode(id, player, rotate) is { } code ? Results.Ok(code)
            : Results.Json(new { code = "seat_required", error = "仅本席可查看或更换恢复码" }, statusCode: 403);
    }

    private static async Task<IResult> Recover(RecoverSeat request, HttpContext http, RoomService rooms)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (Player(http.Request) is not { } player)
            return InvalidPlayer();
        var address = http.Connection.RemoteIpAddress?.MapToIPv6() ?? IPAddress.IPv6None;
        var (seat, retryAfter) = await rooms.RecoverSeat(request, player, address);
        if (retryAfter > 0)
        {
            http.Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
            return Results.Json(new { code = "recovery_limited", error = "尝试过多，请稍后再试" }, statusCode: 429);
        }
        return seat is not null ? Results.Ok(seat)
            : Results.Json(new { code = "recovery_failed", error = "无法恢复席位" }, statusCode: 403);
    }

    private static async Task<IResult> ResolveBranch(string id, ChooseStoryBranch request, HttpRequest http,
        CampaignStore store, RoomService rooms)
    {
        try
        {
            var player = Player(http);
            var campaign = store.Get(id, player) ?? throw new CampaignException(StatusCodes.Status404NotFound, "找不到战役存档");
            CampaignStore.CheckVersion(campaign, request.Version, player);
            if (request.ChoiceId?.StartsWith("agenda:", StringComparison.Ordinal) == true)
                return Prepare(id, http, store, request.Version, "preparation.agenda-choice",
                    (current, seat) => PreparationRules.ChooseAgenda(current, seat, request));
            if (request.ChoiceId?.StartsWith("preparation:", StringComparison.Ordinal) == true)
                return Prepare(id, http, store, request.Version, "preparation.effect-choice",
                    (current, seat) => PreparationEffects.Choose(current, seat, request));
            if (campaign.Story?.NeedsReservation == true)
                return Results.Ok(CampaignView.Create(store.ReserveMission(id, request, player), player));
            var branch = CampaignBranch.Require(campaign, request, player);

            // 跳过和开房都在写事务中再检查版本，两个并发请求只能成功一个。
            if (request.OptionId == "skip")
                return Results.Ok(CampaignView.Create(store.SkipStep(id, new(branch.StepId, request.Version), player), player));

            var missionId = request.OptionId["mission:".Length..];
            var name = branch.Options.Single(option => option.Id == request.OptionId).Label;
            var room = await rooms.Create(new(name[..Math.Min(80, name.Length)], "campaign", null, null,
                id, missionId, request.Version), player);
            return Results.Ok(new { room.RoomId, room.Code });
        }
        catch (CampaignException exception)
        {
            return Error(exception);
        }
        catch (HubException exception)
        {
            return Results.BadRequest(new { error = exception.Message });
        }
    }

    internal static Guid? Player(HttpRequest request) => Guid.TryParse(request.Headers["X-Player-Id"], out var player)
        && player != Guid.Empty ? player : null;

    public static IResult Error(CampaignException exception) => exception.Latest is { } campaign
        ? Results.Conflict(new { code = CampaignException.VersionConflict, error = exception.Message, campaign })
        : exception.Code is { } code
            ? Results.Json(new { code, error = exception.Message }, statusCode: exception.StatusCode)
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
