using System.Text.Json.Serialization;

namespace AccessGo.Api.Models;

public sealed record AuthenticatedUser(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("email")] string? Email);

public sealed class TripCreateRequest
{
    private static readonly HashSet<string> AllowedModes = ["bus", "metro", "cab", "walk", "mixed"];

    [JsonPropertyName("origin")]
    public string? Origin { get; init; }

    [JsonPropertyName("destination")]
    public string? Destination { get; init; }

    [JsonPropertyName("mode")]
    public string Mode { get; init; } = "mixed";

    [JsonPropertyName("accessibility_needs")]
    public List<string>? AccessibilityNeeds { get; init; }

    public List<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(Origin) || Origin.Length < 1 || Origin.Length > 180)
        {
            errors.Add("origin must be between 1 and 180 characters.");
        }
        if (string.IsNullOrEmpty(Destination) || Destination.Length < 1 || Destination.Length > 180)
        {
            errors.Add("destination must be between 1 and 180 characters.");
        }
        if (!AllowedModes.Contains(Mode))
        {
            errors.Add("mode must be one of: bus, metro, cab, walk, mixed.");
        }
        if (AccessibilityNeeds is { Count: > 12 })
        {
            errors.Add("accessibility_needs must contain at most 12 items.");
        }
        return errors;
    }
}

public sealed class FeedbackCreateRequest
{
    private static readonly HashSet<string> AllowedCategories = ["accessibility", "route", "vehicle", "app", "other"];

    [JsonPropertyName("category")]
    public string Category { get; init; } = "other";

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    public List<string> Validate()
    {
        var errors = new List<string>();
        if (!AllowedCategories.Contains(Category))
        {
            errors.Add("category must be one of: accessibility, route, vehicle, app, other.");
        }
        if (string.IsNullOrEmpty(Message) || Message.Length < 3 || Message.Length > 2000)
        {
            errors.Add("message must be between 3 and 2000 characters.");
        }
        return errors;
    }
}

public sealed class RouteResultDto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("title")]
    public required string Title { get; init; }

    [JsonPropertyName("mode")]
    public required string Mode { get; init; }

    [JsonPropertyName("duration_minutes")]
    public required int DurationMinutes { get; init; }

    [JsonPropertyName("distance_km")]
    public required double DistanceKm { get; init; }

    [JsonPropertyName("accessible")]
    public required bool Accessible { get; init; }

    [JsonPropertyName("crowd_level")]
    public required string CrowdLevel { get; init; }

    [JsonPropertyName("notes")]
    public required List<string> Notes { get; set; }

    [JsonPropertyName("is_demo")]
    public bool IsDemo { get; init; } = true;

    [JsonPropertyName("data_source")]
    public required string DataSource { get; init; }

    [JsonPropertyName("rank")]
    public int Rank { get; set; }
}
