using AccessGo.Api.Models;
using AccessGo.Api.Services;

namespace AccessGo.Api.Endpoints;

public static class CoreEndpoints
{
    private static IResult ValidationError(params string[] messages) =>
        Results.UnprocessableEntity(new
        {
            detail = messages.Select(m => new { msg = m }).ToArray()
        });

    public static void MapCoreEndpoints(this WebApplication app)
    {
        app.MapGet("/health", () => Results.Ok(new
        {
            status = "ok",
            service = "accessgo-api",
            region = "Tamil Nadu first"
        }));

        app.MapGet("/api/places", async (
            string? q,
            RoutingService routingService,
            CancellationToken ct) =>
        {
            if (string.IsNullOrEmpty(q) || q.Length < 2 || q.Length > 160)
            {
                return ValidationError("q must be between 2 and 160 characters.");
            }

            var result = await routingService.SearchPlacesAsync(q, ct);
            return Results.Ok(result);
        });

        app.MapGet("/api/routes", async (
            string? origin,
            string? destination,
            bool? wheelchair_accessible,
            string? modes,
            RoutingService routingService,
            CancellationToken ct) =>
        {
            var errors = new List<string>();
            if (string.IsNullOrEmpty(origin) || origin.Length < 1 || origin.Length > 180)
            {
                errors.Add("origin must be between 1 and 180 characters.");
            }
            if (string.IsNullOrEmpty(destination) || destination.Length < 1 || destination.Length > 180)
            {
                errors.Add("destination must be between 1 and 180 characters.");
            }
            if (errors.Count > 0)
            {
                return ValidationError([.. errors]);
            }

            var result = await routingService.SearchRoutesAsync(
                origin!,
                destination!,
                wheelchair_accessible ?? false,
                modes ?? "all",
                ct);
            return Results.Ok(result);
        });

        app.MapGet("/api/me", async (
            HttpContext httpContext,
            SupabaseService supabase,
            CancellationToken ct) =>
        {
            var user = await supabase.GetCurrentUserAsync(httpContext.Request.Headers.Authorization, ct);
            return Results.Ok(new { user });
        });

        app.MapGet("/api/trips", async (
            HttpContext httpContext,
            SupabaseService supabase,
            CancellationToken ct) =>
        {
            var user = await supabase.GetCurrentUserAsync(httpContext.Request.Headers.Authorization, ct);
            var trips = await supabase.ListTripsAsync(user.Id, ct);
            return Results.Ok(new { trips });
        });

        app.MapPost("/api/trips", async (
            TripCreateRequest payload,
            HttpContext httpContext,
            SupabaseService supabase,
            CancellationToken ct) =>
        {
            var errors = payload.Validate();
            if (errors.Count > 0)
            {
                return ValidationError([.. errors]);
            }

            var user = await supabase.GetCurrentUserAsync(httpContext.Request.Headers.Authorization, ct);
            var trip = await supabase.CreateTripAsync(user.Id, payload, ct);
            return Results.Json(new { trip }, statusCode: StatusCodes.Status201Created);
        });

        app.MapPost("/api/feedback", async (
            FeedbackCreateRequest payload,
            HttpContext httpContext,
            SupabaseService supabase,
            CancellationToken ct) =>
        {
            var errors = payload.Validate();
            if (errors.Count > 0)
            {
                return ValidationError([.. errors]);
            }

            var user = await supabase.GetCurrentUserAsync(httpContext.Request.Headers.Authorization, ct);
            var feedback = await supabase.SubmitFeedbackAsync(user.Id, payload, ct);
            return Results.Json(new { feedback }, statusCode: StatusCodes.Status201Created);
        });

        app.MapGet("/api/alerts", async (
            HttpContext httpContext,
            SupabaseService supabase,
            CancellationToken ct) =>
        {
            var user = await supabase.GetCurrentUserAsync(httpContext.Request.Headers.Authorization, ct);
            var alerts = await supabase.ListAlertsAsync(user.Id, ct);
            return Results.Ok(new { alerts });
        });
    }
}
