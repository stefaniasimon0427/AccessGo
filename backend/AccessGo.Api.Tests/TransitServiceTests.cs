using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AccessGo.Api.Configuration;
using AccessGo.Api.Services;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace AccessGo.Api.Tests;

internal sealed class FakeHostEnvironment(string contentRootPath) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = Environments.Development;
    public string ApplicationName { get; set; } = "AccessGo.Api.Tests";
    public string ContentRootPath { get; set; } = contentRootPath;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

internal sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => utcNow;
}

public class TransitServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"accessgo-gtfs-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private string CreateSampleGtfsZip()
    {
        Directory.CreateDirectory(_tempDir);
        var zipPath = Path.Combine(_tempDir, "sample_gtfs.zip");

        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        WriteEntry(archive, "stops.txt", """
            stop_id,stop_name,stop_lat,stop_lon
            A,Alpha Station,13.0000,80.2000
            B,Beta Hub,13.0050,80.2000
            B2,Beta Bus Stand,13.0055,80.2005
            C,Central Terminal,13.0200,80.2100
            """);
        WriteEntry(archive, "routes.txt", """
            route_id,route_short_name,route_long_name,route_type
            R1,M1,Metro Line 1,1
            R2,B2,Express Bus 2,3
            """);
        WriteEntry(archive, "calendar.txt", """
            service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date
            S1,1,1,1,1,1,1,1,20200101,20301231
            """);
        WriteEntry(archive, "calendar_dates.txt", """
            date,service_id,exception_type
            """);
        WriteEntry(archive, "trips.txt", """
            trip_id,route_id,service_id
            T1,R1,S1
            T2,R2,S1
            T3,R1,S1
            """);
        WriteEntry(archive, "stop_times.txt", """
            trip_id,arrival_time,departure_time,stop_id,stop_sequence
            T1,10:00:00,10:00:00,A,1
            T1,10:15:00,10:15:00,B,2
            T2,10:22:00,10:22:00,B2,1
            T2,10:40:00,10:40:00,C,2
            T3,10:05:00,10:05:00,A,1
            T3,10:55:00,10:55:00,C,2
            """);
        WriteEntry(archive, "agency.txt", "agency_id,agency_name\nAG1,CMRL\n");
        WriteEntry(archive, "feed_info.txt", "feed_publisher_name\nTest\n");

        return zipPath;
    }

    private static void WriteEntry(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content.TrimStart() + "\n");
    }

    [Fact]
    public void SyntheticGtfs_StatusStopsDeparturesAndJourneys_MatchAlgorithm()
    {
        var zipPath = CreateSampleGtfsZip();
        // 09:30 IST == 04:00 UTC
        var fixedNowUtc = new DateTimeOffset(2026, 12, 2, 4, 0, 0, TimeSpan.Zero);
        var settings = new AppSettings { ChennaiGtfsPath = zipPath };
        var service = new TransitService(settings, new FakeHostEnvironment(_tempDir), new FixedTimeProvider(fixedNowUtc));

        var statusJson = JsonSerializer.SerializeToElement(service.GetStatus());
        Assert.Equal("scheduled_data_loaded", statusJson.GetProperty("status").GetString());
        Assert.Equal(4, statusJson.GetProperty("counts").GetProperty("stops").GetInt32());
        Assert.Equal(2, statusJson.GetProperty("counts").GetProperty("routes").GetInt32());
        Assert.Equal(3, statusJson.GetProperty("counts").GetProperty("trips").GetInt32());

        var stopsJson = JsonSerializer.SerializeToElement(service.SearchStops("beta", 8));
        Assert.Equal(2, stopsJson.GetProperty("results").GetArrayLength());

        var depsJson = JsonSerializer.SerializeToElement(service.GetDepartures("A", 8));
        var deps = depsJson.GetProperty("results");
        Assert.Equal(2, deps.GetArrayLength());
        Assert.Equal("T1", deps[0].GetProperty("trip_id").GetString());
        Assert.Equal(30, deps[0].GetProperty("minutes_until").GetInt32());
        Assert.Equal("T3", deps[1].GetProperty("trip_id").GetString());

        // With 1 transfer allowed, nearby transfer T1(A->B) + T2(B2->C) takes 40 min vs direct T3 50 min.
        var oneTransferJson = JsonSerializer.SerializeToElement(
            service.PlanScheduledJourneys("A", "C", maxTransfers: 1, limit: 5, maxWalkM: 800));
        var options = oneTransferJson.GetProperty("results");
        Assert.Equal(2, options.GetArrayLength());
        Assert.Equal(1, options[0].GetProperty("transfers").GetInt32());
        Assert.Equal(40, options[0].GetProperty("duration_minutes").GetInt32());
        Assert.Equal(0, options[1].GetProperty("transfers").GetInt32());
        Assert.Equal(50, options[1].GetProperty("duration_minutes").GetInt32());

        // With max_transfers=0, only direct T3 is returned.
        var directOnlyJson = JsonSerializer.SerializeToElement(
            service.PlanScheduledJourneys("A", "C", maxTransfers: 0, limit: 5, maxWalkM: 800));
        Assert.Equal(1, directOnlyJson.GetProperty("results").GetArrayLength());
        Assert.Equal(0, directOnlyJson.GetProperty("results")[0].GetProperty("transfers").GetInt32());
    }

    [Fact]
    public void MissingGtfsFeed_ReturnsNotConfigured()
    {
        var settings = new AppSettings { ChennaiGtfsPath = Path.Combine(_tempDir, "missing.zip") };
        var service = new TransitService(settings, new FakeHostEnvironment(_tempDir));

        var statusJson = JsonSerializer.SerializeToElement(service.GetStatus());
        Assert.Equal("not_configured", statusJson.GetProperty("status").GetString());
        Assert.False(statusJson.GetProperty("feed_file_present").GetBoolean());
    }

    [Fact]
    public async Task RealChennaiGtfsEndpoint_LoadsSuccessfully()
    {
        await using var factory = new AccessGoWebApplicationFactory();
        using var client = factory.CreateClient();

        var statusResp = await client.GetAsync("/api/transit/status");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        var status = await statusResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("scheduled_data_loaded", status.GetProperty("status").GetString());
        Assert.True(status.GetProperty("counts").GetProperty("stops").GetInt32() > 0);
        Assert.True(status.GetProperty("counts").GetProperty("trips").GetInt32() > 0);

        var stopsResp = await client.GetAsync("/api/transit/stops?q=Central&limit=5");
        Assert.Equal(HttpStatusCode.OK, stopsResp.StatusCode);
        var stops = await stopsResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(stops.GetProperty("results").GetArrayLength() > 0);
    }
}
