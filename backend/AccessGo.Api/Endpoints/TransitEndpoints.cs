using AccessGo.Api.Services;

namespace AccessGo.Api.Endpoints;

public static class TransitEndpoints
{
    private static IResult ValidationError(params string[] messages) =>
        Results.UnprocessableEntity(new
        {
            detail = messages.Select(m => new { msg = m }).ToArray()
        });

    public static void MapTransitEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/transit");

        group.MapGet("/status", (TransitService transit) =>
            Results.Ok(transit.GetStatus()));

        group.MapGet("/stops", (string? q, int? limit, TransitService transit) =>
        {
            var resolvedLimit = limit ?? 8;
            var errors = new List<string>();
            if (string.IsNullOrEmpty(q) || q.Length < 2 || q.Length > 100)
            {
                errors.Add("q must be between 2 and 100 characters.");
            }
            if (resolvedLimit < 1 || resolvedLimit > 20)
            {
                errors.Add("limit must be between 1 and 20.");
            }
            if (errors.Count > 0)
            {
                return ValidationError([.. errors]);
            }

            return Results.Ok(transit.SearchStops(q!, resolvedLimit));
        });

        group.MapGet("/departures", (string? stop_id, int? limit, TransitService transit) =>
        {
            var resolvedLimit = limit ?? 8;
            var errors = new List<string>();
            if (string.IsNullOrEmpty(stop_id) || stop_id.Length < 1 || stop_id.Length > 160)
            {
                errors.Add("stop_id must be between 1 and 160 characters.");
            }
            if (resolvedLimit < 1 || resolvedLimit > 20)
            {
                errors.Add("limit must be between 1 and 20.");
            }
            if (errors.Count > 0)
            {
                return ValidationError([.. errors]);
            }

            return Results.Ok(transit.GetDepartures(stop_id!, resolvedLimit));
        });

        group.MapGet("/journeys", (
            string? origin_stop_id,
            string? destination_stop_id,
            int? max_transfers,
            int? limit,
            int? max_walk_m,
            TransitService transit) =>
        {
            var resolvedTransfers = max_transfers ?? 1;
            var resolvedLimit = limit ?? 5;
            var resolvedWalkM = max_walk_m ?? 800;

            var errors = new List<string>();
            if (string.IsNullOrEmpty(origin_stop_id) || origin_stop_id.Length < 1 || origin_stop_id.Length > 160)
            {
                errors.Add("origin_stop_id must be between 1 and 160 characters.");
            }
            if (string.IsNullOrEmpty(destination_stop_id) || destination_stop_id.Length < 1 || destination_stop_id.Length > 160)
            {
                errors.Add("destination_stop_id must be between 1 and 160 characters.");
            }
            if (resolvedTransfers < 0 || resolvedTransfers > 1)
            {
                errors.Add("max_transfers must be between 0 and 1.");
            }
            if (resolvedLimit < 1 || resolvedLimit > 10)
            {
                errors.Add("limit must be between 1 and 10.");
            }
            if (resolvedWalkM < 0 || resolvedWalkM > 2000)
            {
                errors.Add("max_walk_m must be between 0 and 2000.");
            }
            if (errors.Count > 0)
            {
                return ValidationError([.. errors]);
            }

            return Results.Ok(transit.PlanScheduledJourneys(
                origin_stop_id!,
                destination_stop_id!,
                resolvedTransfers,
                resolvedLimit,
                resolvedWalkM));
        });
    }
}
