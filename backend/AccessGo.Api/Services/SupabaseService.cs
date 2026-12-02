using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AccessGo.Api.Configuration;
using AccessGo.Api.Exceptions;
using AccessGo.Api.Models;

namespace AccessGo.Api.Services;

public sealed class SupabaseService(HttpClient httpClient, AppSettings settings)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<AuthenticatedUser> GetCurrentUserAsync(string? authorizationHeader, CancellationToken ct)
    {
        var token = ExtractBearerToken(authorizationHeader);
        if (token is null)
        {
            throw new ApiHttpException(401, "Sign in to continue.");
        }

        if (string.IsNullOrEmpty(settings.SupabaseUrl) || string.IsNullOrEmpty(settings.SupabaseAnonKey))
        {
            throw new ApiHttpException(503, "Supabase auth is not configured.");
        }

        var baseUrl = settings.SupabaseUrl.TrimEnd('/');
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/auth/v1/user");
        request.Headers.Add("apikey", settings.SupabaseAnonKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        try
        {
            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new ApiHttpException(401, "Invalid or expired access token.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            if (!root.TryGetProperty("id", out var idElement))
            {
                throw new ApiHttpException(401, "Invalid or expired access token.");
            }

            var id = idElement.GetString();
            if (string.IsNullOrEmpty(id))
            {
                throw new ApiHttpException(401, "Invalid or expired access token.");
            }

            string? email = root.TryGetProperty("email", out var emailElement) &&
                            emailElement.ValueKind == JsonValueKind.String
                ? emailElement.GetString()
                : null;

            return new AuthenticatedUser(id, email);
        }
        catch (ApiHttpException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ApiHttpException(401, "Invalid or expired access token.", ex);
        }
    }

    public async Task<JsonElement> ListTripsAsync(string userId, CancellationToken ct)
    {
        var baseUrl = RequireServiceRoleBaseUrl();
        var url = $"{baseUrl}/rest/v1/trips?select=*&user_id=eq.{Uri.EscapeDataString(userId)}&order=created_at.desc";
        try
        {
            using var request = CreateServiceRoleRequest(HttpMethod.Get, url);
            using var response = await httpClient.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            return await ParseJsonElementAsync(response, ct);
        }
        catch (ApiHttpException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ApiHttpException(500, "Could not load trips. Check the Supabase schema.", ex);
        }
    }

    public async Task<JsonElement> CreateTripAsync(string userId, TripCreateRequest payload, CancellationToken ct)
    {
        var baseUrl = RequireServiceRoleBaseUrl();
        var url = $"{baseUrl}/rest/v1/trips";
        var record = new Dictionary<string, object?>
        {
            ["user_id"] = userId,
            ["origin"] = payload.Origin,
            ["destination"] = payload.Destination,
            ["mode"] = payload.Mode,
            ["accessibility_needs"] = payload.AccessibilityNeeds ?? []
        };

        try
        {
            using var request = CreateServiceRoleRequest(HttpMethod.Post, url, record, preferRepresentation: true);
            using var response = await httpClient.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            var data = await ParseJsonElementAsync(response, ct);
            if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() == 0)
            {
                throw new InvalidOperationException("Empty insert result");
            }
            return data[0].Clone();
        }
        catch (ApiHttpException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ApiHttpException(500, "Could not save trip. Check the Supabase schema.", ex);
        }
    }

    public async Task<object> SubmitFeedbackAsync(string userId, FeedbackCreateRequest payload, CancellationToken ct)
    {
        var baseUrl = RequireServiceRoleBaseUrl();
        var url = $"{baseUrl}/rest/v1/feedback";
        var record = new Dictionary<string, object?>
        {
            ["user_id"] = userId,
            ["category"] = payload.Category,
            ["message"] = payload.Message
        };

        try
        {
            using var request = CreateServiceRoleRequest(HttpMethod.Post, url, record, preferRepresentation: true);
            using var response = await httpClient.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            var data = await ParseJsonElementAsync(response, ct);
            if (data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0)
            {
                return data[0].Clone();
            }
            return new Dictionary<string, bool> { ["submitted"] = true };
        }
        catch (ApiHttpException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ApiHttpException(500, "Could not submit feedback. Check the Supabase schema.", ex);
        }
    }

    public async Task<JsonElement> ListAlertsAsync(string userId, CancellationToken ct)
    {
        var baseUrl = RequireServiceRoleBaseUrl();
        var url = $"{baseUrl}/rest/v1/alerts?select=*&user_id=eq.{Uri.EscapeDataString(userId)}&order=created_at.desc&limit=50";
        try
        {
            using var request = CreateServiceRoleRequest(HttpMethod.Get, url);
            using var response = await httpClient.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            return await ParseJsonElementAsync(response, ct);
        }
        catch (ApiHttpException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ApiHttpException(500, "Could not load alerts. Check the Supabase schema.", ex);
        }
    }

    private string RequireServiceRoleBaseUrl()
    {
        if (string.IsNullOrEmpty(settings.SupabaseUrl) || string.IsNullOrEmpty(settings.SupabaseServiceRoleKey))
        {
            throw new ApiHttpException(503, "Supabase is not configured. Set backend environment variables.");
        }
        return settings.SupabaseUrl.TrimEnd('/');
    }

    private HttpRequestMessage CreateServiceRoleRequest(
        HttpMethod method,
        string url,
        object? jsonBody = null,
        bool preferRepresentation = false)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("apikey", settings.SupabaseServiceRoleKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.SupabaseServiceRoleKey);
        if (preferRepresentation)
        {
            request.Headers.Add("Prefer", "return=representation");
        }
        if (jsonBody is not null)
        {
            var json = JsonSerializer.Serialize(jsonBody, JsonOptions);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        return request;
    }

    private static async Task<JsonElement> ParseJsonElementAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return doc.RootElement.Clone();
    }

    private static string? ExtractBearerToken(string? header)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }
        var parts = header.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !parts[0].Equals("Bearer", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return string.IsNullOrWhiteSpace(parts[1]) ? null : parts[1].Trim();
    }
}
