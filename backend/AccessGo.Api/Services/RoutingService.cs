using System.Globalization;
using System.Text.Json;
using AccessGo.Api.Models;

namespace AccessGo.Api.Services;

public sealed class RoutingService(HttpClient httpClient)
{
    public async Task<object> SearchPlacesAsync(string q, CancellationToken ct)
    {
        var url =
            $"https://nominatim.openstreetmap.org/search?q={Uri.EscapeDataString($"{q}, Tamil Nadu, India")}&format=jsonv2&limit=6&countrycodes=in&addressdetails=1";

        try
        {
            using var response = await httpClient.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            var results = new List<object>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var name = item.TryGetProperty("display_name", out var displayProp) &&
                           displayProp.ValueKind == JsonValueKind.String
                    ? displayProp.GetString() ?? q
                    : q;
                var lat = double.Parse(item.GetProperty("lat").GetString()!, CultureInfo.InvariantCulture);
                var lng = double.Parse(item.GetProperty("lon").GetString()!, CultureInfo.InvariantCulture);
                results.Add(new
                {
                    name,
                    lat,
                    lng,
                    source = "OpenStreetMap"
                });
            }

            return new { results, data_status = "live" };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            return new
            {
                results = Array.Empty<object>(),
                data_status = "unavailable",
                message = "Live place search is temporarily unavailable. You can still enter a place manually."
            };
        }
    }

    private async Task<(int DurationMinutes, double DistanceKm)?> OsrmRouteAsync(
        string origin,
        string destination,
        string profile,
        CancellationToken ct)
    {
        async Task<(double Lon, double Lat)?> GeocodeAsync(string query)
        {
            var geocodeUrl =
                $"https://nominatim.openstreetmap.org/search?q={Uri.EscapeDataString($"{query}, Tamil Nadu, India")}&format=jsonv2&limit=1&countrycodes=in";
            using var resp = await httpClient.GetAsync(geocodeUrl, ct);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            {
                return null;
            }

            var first = doc.RootElement[0];
            var lon = double.Parse(first.GetProperty("lon").GetString()!, CultureInfo.InvariantCulture);
            var lat = double.Parse(first.GetProperty("lat").GetString()!, CultureInfo.InvariantCulture);
            return (lon, lat);
        }

        var a = await GeocodeAsync(origin);
        var b = await GeocodeAsync(destination);
        if (a is null || b is null)
        {
            return null;
        }

        var coords = string.Format(
            CultureInfo.InvariantCulture,
            "{0},{1};{2},{3}",
            a.Value.Lon, a.Value.Lat, b.Value.Lon, b.Value.Lat);
        var osrmUrl = $"https://router.project-osrm.org/route/v1/{profile}/{coords}?overview=false&steps=false";

        using var osrmResp = await httpClient.GetAsync(osrmUrl, ct);
        osrmResp.EnsureSuccessStatusCode();
        await using var osrmStream = await osrmResp.Content.ReadAsStreamAsync(ct);
        using var osrmDoc = await JsonDocument.ParseAsync(osrmStream, cancellationToken: ct);

        if (!osrmDoc.RootElement.TryGetProperty("code", out var codeProp) ||
            codeProp.GetString() != "Ok" ||
            !osrmDoc.RootElement.TryGetProperty("routes", out var routesProp) ||
            routesProp.ValueKind != JsonValueKind.Array ||
            routesProp.GetArrayLength() == 0)
        {
            return null;
        }

        var route = routesProp[0];
        var durationSeconds = route.GetProperty("duration").GetDouble();
        var distanceMeters = route.GetProperty("distance").GetDouble();

        var durationMinutes = Math.Max(1, (int)Math.Round(durationSeconds / 60.0, MidpointRounding.ToEven));
        var distanceKm = Math.Round(distanceMeters / 1000.0, 1, MidpointRounding.ToEven);
        return (durationMinutes, distanceKm);
    }

    public async Task<object> SearchRoutesAsync(
        string origin,
        string destination,
        bool wheelchairAccessible,
        string modes,
        CancellationToken ct)
    {
        var allowed = modes
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => part.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);
        if (allowed.Count == 0)
        {
            allowed.Add("all");
        }

        var results = new List<RouteResultDto>();
        var liveAvailable = false;
        (string Key, string Label, string Profile, string Mode)[] profiles =
        [
            ("driving", "Taxi / road", "driving", "taxi")
        ];

        foreach (var (key, label, profile, mode) in profiles)
        {
            if (!allowed.Contains("all") && !allowed.Contains(key) && !allowed.Contains(mode))
            {
                continue;
            }

            (int DurationMinutes, double DistanceKm)? route;
            try
            {
                route = await OsrmRouteAsync(origin, destination, profile, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
            {
                route = null;
            }

            if (route is not null)
            {
                liveAvailable = true;
                var title = key switch
                {
                    "walking" => "Walking route estimate",
                    "cycling" => "Cycling route estimate",
                    "driving" => "Road journey estimate",
                    _ => "Road journey estimate"
                };

                results.Add(new RouteResultDto
                {
                    Id = $"live-{key}",
                    Title = title,
                    Mode = label,
                    DurationMinutes = route.Value.DurationMinutes,
                    DistanceKm = route.Value.DistanceKm,
                    Accessible = false,
                    CrowdLevel = "unknown",
                    Notes =
                    [
                        "Live road-network estimate from OpenStreetMap/OSRM",
                        "Step-free access, traffic, fares and service status are not verified"
                    ],
                    IsDemo = false,
                    DataSource = "OSRM/OpenStreetMap"
                });
            }
        }

        // Walking and cycling are displayed as clearly labelled demo options because the public OSRM demo service does not provide reliable profiles for these modes.
        if (allowed.Contains("all") || allowed.Contains("walking") || allowed.Contains("walk"))
        {
            results.Add(new RouteResultDto
            {
                Id = "demo-walk",
                Title = "Walking route (illustrative)",
                Mode = "Walk",
                DurationMinutes = 35,
                DistanceKm = 2.4,
                Accessible = false,
                CrowdLevel = "unknown",
                Notes =
                [
                    "Illustrative estimate only; route geometry is not calculated",
                    "Footpath quality, crossings and step-free access are not verified"
                ],
                IsDemo = true,
                DataSource = "Demo"
            });
        }

        if (allowed.Contains("all") || allowed.Contains("cycling") || allowed.Contains("cycle"))
        {
            results.Add(new RouteResultDto
            {
                Id = "demo-cycle",
                Title = "Cycling route (illustrative)",
                Mode = "Cycle",
                DurationMinutes = 18,
                DistanceKm = 4.0,
                Accessible = false,
                CrowdLevel = "unknown",
                Notes =
                [
                    "Illustrative estimate only; route geometry is not calculated",
                    "Cycle lanes and road safety are not verified"
                ],
                IsDemo = true,
                DataSource = "Demo"
            });
        }

        // Public transport options are honest demo placeholders until a verified operator/GTFS feed is configured.
        RouteResultDto[] transit =
        [
            new RouteResultDto
            {
                Id = "demo-metro",
                Title = "Metro + walking (illustrative)",
                Mode = "Metro + walk",
                DurationMinutes = 32,
                DistanceKm = 8.4,
                Accessible = false,
                CrowdLevel = "unknown",
                Notes =
                [
                    "Illustrative journey only; no live Chennai Metro feed connected",
                    "Confirm lift/elevator and station access with the operator"
                ],
                IsDemo = true,
                DataSource = "Demo"
            },
            new RouteResultDto
            {
                Id = "demo-bus",
                Title = "Bus + walking (illustrative)",
                Mode = "Bus + walk",
                DurationMinutes = 41,
                DistanceKm = 7.1,
                Accessible = false,
                CrowdLevel = "unknown",
                Notes =
                [
                    "Illustrative journey only; no live bus timetable connected",
                    "Check boarding and wheelchair access with the operator"
                ],
                IsDemo = true,
                DataSource = "Demo"
            },
            new RouteResultDto
            {
                Id = "demo-train",
                Title = "Suburban train + walk (illustrative)",
                Mode = "Train + walk",
                DurationMinutes = 38,
                DistanceKm = 9.2,
                Accessible = false,
                CrowdLevel = "unknown",
                Notes =
                [
                    "Illustrative journey only; no live railway timetable connected",
                    "Verify platform, lift and service information before travel"
                ],
                IsDemo = true,
                DataSource = "Demo"
            }
        ];

        string[] transitKeys = ["metro", "bus", "train", "transit", "all"];
        if (transitKeys.Any(allowed.Contains))
        {
            foreach (var r in transit)
            {
                if (allowed.Contains("all") ||
                    (allowed.Contains("metro") && r.Mode.Contains("Metro", StringComparison.Ordinal)) ||
                    (allowed.Contains("bus") && r.Mode.Contains("Bus", StringComparison.Ordinal)) ||
                    (allowed.Contains("train") && r.Mode.Contains("Train", StringComparison.Ordinal)) ||
                    allowed.Contains("transit"))
                {
                    results.Add(r);
                }
            }
        }

        if (wheelchairAccessible)
        {
            // This control is a preference, not a strict filter. Never silently hide every
            // route when accessibility metadata is missing; label unverified options clearly.
            foreach (var result in results)
            {
                if (!result.Accessible)
                {
                    result.Notes =
                    [
                        "STEP-FREE ACCESS NOT VERIFIED — shown for comparison, not confirmed wheelchair-friendly",
                        .. result.Notes
                    ];
                }
            }
        }

        // Verified accessible routes rank first; unknown/unverified options remain visible.
        results.Sort((a, b) =>
        {
            var accCmp = (!a.Accessible).CompareTo(!b.Accessible);
            if (accCmp != 0) return accCmp;
            var durCmp = a.DurationMinutes.CompareTo(b.DurationMinutes);
            if (durCmp != 0) return durCmp;
            return a.DistanceKm.CompareTo(b.DistanceKm);
        });

        for (var i = 0; i < results.Count; i++)
        {
            results[i].Rank = i + 1;
        }

        var message =
            "Road estimates may be live. Public transport, walking and cycling entries marked DEMO are illustrative until verified feeds/routing profiles are connected. Accessibility is not independently verified.";
        if (wheelchairAccessible)
        {
            message = results.Any(r => r.Accessible)
                ? "Step-free preference is on: routes with verified step-free access are ranked first. Other options are labelled if access is unverified."
                : "Step-free preference is on, but no current route has verified step-free access data. Options are shown for comparison only and are NOT confirmed wheelchair-friendly. Confirm access with the operator before travelling.";
        }

        return new
        {
            origin,
            destination,
            results,
            data_status = liveAvailable ? "hybrid" : "demo",
            message
        };
    }
}
