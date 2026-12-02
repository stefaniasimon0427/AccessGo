using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AccessGo.Api.Configuration;
using AccessGo.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace AccessGo.Api.Tests;

internal sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
    : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken) =>
        Task.FromResult(responder(request));
}

public sealed class AccessGoWebApplicationFactory(
    Dictionary<string, string?>? configOverrides = null,
    Func<HttpRequestMessage, HttpResponseMessage>? routingHandler = null,
    Func<HttpRequestMessage, HttpResponseMessage>? supabaseHandler = null)
    : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) =>
        {
            var defaults = new Dictionary<string, string?>
            {
                ["SUPABASE_URL"] = "https://example.supabase.co",
                ["SUPABASE_ANON_KEY"] = "test-anon-key",
                ["SUPABASE_SERVICE_ROLE_KEY"] = "test-service-key",
                ["FRONTEND_ORIGINS"] = "http://localhost:5173"
            };
            if (configOverrides is not null)
            {
                foreach (var kv in configOverrides)
                {
                    defaults[kv.Key] = kv.Value;
                }
            }
            config.AddInMemoryCollection(defaults);
        });

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<AppSettings>();
            services.AddSingleton(sp => AppSettings.FromConfiguration(sp.GetRequiredService<IConfiguration>()));

            if (routingHandler is not null)
            {
                services.AddHttpClient<RoutingService>()
                    .ConfigurePrimaryHttpMessageHandler(() => new StubHttpMessageHandler(routingHandler));
            }

            if (supabaseHandler is not null)
            {
                services.AddHttpClient<SupabaseService>()
                    .ConfigurePrimaryHttpMessageHandler(() => new StubHttpMessageHandler(supabaseHandler));
            }
        });
    }
}

public class CoreEndpointsTests
{
    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json) =>
        new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    [Fact]
    public async Task Health_ReturnsExpectedMetadata()
    {
        await using var factory = new AccessGoWebApplicationFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ok", body.GetProperty("status").GetString());
        Assert.Equal("accessgo-api", body.GetProperty("service").GetString());
        Assert.Equal("Tamil Nadu first", body.GetProperty("region").GetString());
    }

    [Fact]
    public async Task Places_ReturnsLiveResults_AndFallsBackWhenUpstreamFails()
    {
        await using var liveFactory = new AccessGoWebApplicationFactory(
            routingHandler: _ => JsonResponse(
                HttpStatusCode.OK,
                """[{"display_name":"Chennai Central, Tamil Nadu","lat":"13.0827","lon":"80.2707"}]"""));
        using var liveClient = liveFactory.CreateClient();

        var liveResp = await liveClient.GetAsync("/api/places?q=Chennai");
        Assert.Equal(HttpStatusCode.OK, liveResp.StatusCode);
        var liveBody = await liveResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("live", liveBody.GetProperty("data_status").GetString());
        Assert.Equal(1, liveBody.GetProperty("results").GetArrayLength());
        Assert.Equal("OpenStreetMap", liveBody.GetProperty("results")[0].GetProperty("source").GetString());

        await using var failFactory = new AccessGoWebApplicationFactory(
            routingHandler: _ => JsonResponse(HttpStatusCode.BadGateway, "{}"));
        using var failClient = failFactory.CreateClient();

        var failResp = await failClient.GetAsync("/api/places?q=Chennai");
        Assert.Equal(HttpStatusCode.OK, failResp.StatusCode);
        var failBody = await failResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("unavailable", failBody.GetProperty("data_status").GetString());
        Assert.Equal(0, failBody.GetProperty("results").GetArrayLength());
    }

    [Fact]
    public async Task Places_ShortQuery_Returns422WithFastApiDetailArray()
    {
        await using var factory = new AccessGoWebApplicationFactory();
        using var client = factory.CreateClient();

        var resp = await client.GetAsync("/api/places?q=a");
        Assert.Equal((HttpStatusCode)422, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Array, body.GetProperty("detail").ValueKind);
        Assert.True(body.GetProperty("detail")[0].TryGetProperty("msg", out _));
    }

    [Fact]
    public async Task Routes_HybridAndWheelchairPreference_MatchesFastApiBehavior()
    {
        await using var factory = new AccessGoWebApplicationFactory(
            routingHandler: req =>
            {
                if (req.RequestUri!.Host.Contains("nominatim", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """[{"lat":"13.0827","lon":"80.2707"}]""");
                }
                return JsonResponse(
                    HttpStatusCode.OK,
                    """{"code":"Ok","routes":[{"duration":1200.0,"distance":8500.0}]}""");
            });
        using var client = factory.CreateClient();

        var resp = await client.GetAsync("/api/routes?origin=Anna+Nagar&destination=Chennai+Central&wheelchair_accessible=true&modes=all");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        var body = await resp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("hybrid", body.GetProperty("data_status").GetString());
        Assert.Contains("no current route has verified step-free access data", body.GetProperty("message").GetString());

        var results = body.GetProperty("results");
        Assert.Equal(6, results.GetArrayLength());
        Assert.Equal("demo-cycle", results[0].GetProperty("id").GetString());
        Assert.Equal(1, results[0].GetProperty("rank").GetInt32());
        Assert.StartsWith("STEP-FREE ACCESS NOT VERIFIED", results[0].GetProperty("notes")[0].GetString());
        Assert.Contains(results.EnumerateArray(), r => r.GetProperty("id").GetString() == "live-driving");
    }

    [Fact]
    public async Task AuthEndpoints_RequireBearerTokenAndSupabaseConfig()
    {
        await using var factory = new AccessGoWebApplicationFactory();
        using var client = factory.CreateClient();

        var unauthResp = await client.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthResp.StatusCode);
        var unauthBody = await unauthResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Sign in to continue.", unauthBody.GetProperty("detail").GetString());

        await using var unconfiguredFactory = new AccessGoWebApplicationFactory(
            configOverrides: new Dictionary<string, string?>
            {
                ["SUPABASE_URL"] = "",
                ["SUPABASE_ANON_KEY"] = "",
                ["SUPABASE_SERVICE_ROLE_KEY"] = ""
            });
        using var unconfiguredClient = unconfiguredFactory.CreateClient();
        unconfiguredClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "some-token");

        var unconfiguredResp = await unconfiguredClient.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unconfiguredResp.StatusCode);
    }

    [Fact]
    public async Task TripsAndFeedback_WithValidToken_ProxySupabaseCorrectly()
    {
        await using var factory = new AccessGoWebApplicationFactory(
            supabaseHandler: req =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path == "/auth/v1/user")
                {
                    return JsonResponse(HttpStatusCode.OK, """{"id":"user-123","email":"rider@example.com"}""");
                }
                if (path == "/rest/v1/trips" && req.Method == HttpMethod.Get)
                {
                    return JsonResponse(HttpStatusCode.OK, """[{"id":"trip-1","origin":"A","destination":"B","mode":"metro","accessibility_needs":["wheelchair"],"created_at":"2026-12-02T10:00:00Z"}]""");
                }
                if (path == "/rest/v1/trips" && req.Method == HttpMethod.Post)
                {
                    return JsonResponse(HttpStatusCode.Created, """[{"id":"trip-2","origin":"A","destination":"B","mode":"bus","accessibility_needs":[],"created_at":"2026-12-02T10:05:00Z"}]""");
                }
                if (path == "/rest/v1/feedback" && req.Method == HttpMethod.Post)
                {
                    return JsonResponse(HttpStatusCode.Created, """[{"id":"fb-1","category":"route","message":"Helpful signage"}]""");
                }
                if (path == "/rest/v1/alerts" && req.Method == HttpMethod.Get)
                {
                    return JsonResponse(HttpStatusCode.OK, """[]""");
                }
                return JsonResponse(HttpStatusCode.NotFound, "{}");
            });

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "valid-jwt");

        var meResp = await client.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);
        var meBody = await meResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("user-123", meBody.GetProperty("user").GetProperty("id").GetString());

        var tripsResp = await client.GetAsync("/api/trips");
        Assert.Equal(HttpStatusCode.OK, tripsResp.StatusCode);
        var tripsBody = await tripsResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, tripsBody.GetProperty("trips").GetArrayLength());

        var createTripResp = await client.PostAsJsonAsync("/api/trips", new
        {
            origin = "A",
            destination = "B",
            mode = "bus",
            accessibility_needs = Array.Empty<string>()
        });
        Assert.Equal(HttpStatusCode.Created, createTripResp.StatusCode);

        var badTripResp = await client.PostAsJsonAsync("/api/trips", new
        {
            origin = "",
            destination = "B",
            mode = "spaceship"
        });
        Assert.Equal((HttpStatusCode)422, badTripResp.StatusCode);

        var feedbackResp = await client.PostAsJsonAsync("/api/feedback", new
        {
            category = "route",
            message = "Helpful signage"
        });
        Assert.Equal(HttpStatusCode.Created, feedbackResp.StatusCode);

        var alertsResp = await client.GetAsync("/api/alerts");
        Assert.Equal(HttpStatusCode.OK, alertsResp.StatusCode);
    }
}
