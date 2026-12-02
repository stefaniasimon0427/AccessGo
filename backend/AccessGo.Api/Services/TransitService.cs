using System.Globalization;
using System.IO.Compression;
using AccessGo.Api.Configuration;

namespace AccessGo.Api.Services;

internal sealed record StopTimeAtStop(string TripId, string DepartureTime, string ArrivalTime);

internal sealed record TripStopRow(int Sequence, string StopId, string ArrivalTime, string DepartureTime);

internal sealed class GtfsFeed
{
    public required List<Dictionary<string, string>> Stops { get; init; }
    public required List<Dictionary<string, string>> Routes { get; init; }
    public required List<Dictionary<string, string>> Trips { get; init; }
    public required Dictionary<string, List<StopTimeAtStop>> StopTimesByStop { get; init; }
    public required Dictionary<string, List<TripStopRow>> StopsByTrip { get; init; }
    public required List<Dictionary<string, string>> Calendar { get; init; }
    public required List<Dictionary<string, string>> CalendarDates { get; init; }
    public required List<Dictionary<string, string>> Agency { get; init; }
    public required List<Dictionary<string, string>> FeedInfo { get; init; }
}

public sealed class TransitService(
    AppSettings settings,
    IHostEnvironment hostEnvironment,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly Lock _cacheLock = new();
    private string? _cachedPath;
    private long _cachedMtimeTicks;
    private GtfsFeed? _cachedFeed;

    private static readonly TimeZoneInfo Ist = ResolveIstTimeZone();

    private static TimeZoneInfo ResolveIstTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("India Standard Time");
        }
    }

    internal string FeedPath()
    {
        if (!string.IsNullOrWhiteSpace(settings.ChennaiGtfsPath))
        {
            var configured = settings.ChennaiGtfsPath.Trim();
            if (configured.StartsWith('~'))
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                configured = Path.Combine(home, configured[1..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }
            return Path.GetFullPath(configured);
        }

        string[] candidates =
        [
            Path.GetFullPath(Path.Combine(hostEnvironment.ContentRootPath, "data", "chennai_gtfs.zip")),
            Path.GetFullPath(Path.Combine(hostEnvironment.ContentRootPath, "..", "data", "chennai_gtfs.zip")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "data", "chennai_gtfs.zip"))
        ];

        return candidates.FirstOrDefault(File.Exists) ?? candidates[1];
    }

    private GtfsFeed? GetFeed()
    {
        var path = FeedPath();
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            var mtimeTicks = File.GetLastWriteTimeUtc(fullPath).Ticks;

            lock (_cacheLock)
            {
                if (_cachedFeed is not null &&
                    string.Equals(_cachedPath, fullPath, StringComparison.OrdinalIgnoreCase) &&
                    _cachedMtimeTicks == mtimeTicks)
                {
                    return _cachedFeed;
                }

                var loaded = LoadFeed(fullPath);
                _cachedPath = fullPath;
                _cachedMtimeTicks = mtimeTicks;
                _cachedFeed = loaded;
                return loaded;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or KeyNotFoundException)
        {
            return null;
        }
    }

    private static GtfsFeed LoadFeed(string fullPath)
    {
        using var archive = ZipFile.OpenRead(fullPath);

        static ZipArchiveEntry? FindEntry(ZipArchive zf, string filename) =>
            zf.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName, filename, StringComparison.Ordinal) ||
                e.FullName.EndsWith("/" + filename, StringComparison.Ordinal));

        static List<Dictionary<string, string>> ReadCsv(ZipArchive zf, string filename)
        {
            var entry = FindEntry(zf, filename);
            if (entry is null)
            {
                return [];
            }
            using var stream = entry.Open();
            return GtfsCsvReader.ReadAllDictionaries(stream);
        }

        // Keep stop_times compact and indexed by stop ID. Large Chennai GTFS feeds
        // can contain more than a million rows; retaining every CSV row as a dict
        // wastes substantial memory on a developer laptop.
        var stopTimesByStop = new Dictionary<string, List<StopTimeAtStop>>(StringComparer.Ordinal);
        var stopsByTrip = new Dictionary<string, List<TripStopRow>>(StringComparer.Ordinal);

        var stopTimesEntry = FindEntry(archive, "stop_times.txt");
        if (stopTimesEntry is not null)
        {
            using var stream = stopTimesEntry.Open();
            GtfsCsvReader.StreamSelectedColumns(
                stream,
                ["stop_id", "trip_id", "departure_time", "arrival_time", "stop_sequence"],
                row =>
                {
                    var sid = row[0];
                    var tripId = row[1];
                    var departure = row[2];
                    var arrival = row[3];
                    var seqRaw = row[4];

                    if (!string.IsNullOrEmpty(sid))
                    {
                        if (!stopTimesByStop.TryGetValue(sid, out var list))
                        {
                            list = [];
                            stopTimesByStop[sid] = list;
                        }
                        list.Add(new StopTimeAtStop(tripId, departure, arrival));
                    }

                    if (!string.IsNullOrEmpty(sid) && !string.IsNullOrEmpty(tripId))
                    {
                        var sequence = int.TryParse(seqRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSeq)
                            ? parsedSeq
                            : 0;
                        if (!stopsByTrip.TryGetValue(tripId, out var tripList))
                        {
                            tripList = [];
                            stopsByTrip[tripId] = tripList;
                        }
                        tripList.Add(new TripStopRow(sequence, sid, arrival, departure));
                    }
                });
        }

        foreach (var key in stopsByTrip.Keys.ToList())
        {
            stopsByTrip[key] = stopsByTrip[key].OrderBy(item => item.Sequence).ToList();
        }

        return new GtfsFeed
        {
            Stops = ReadCsv(archive, "stops.txt"),
            Routes = ReadCsv(archive, "routes.txt"),
            Trips = ReadCsv(archive, "trips.txt"),
            StopTimesByStop = stopTimesByStop,
            StopsByTrip = stopsByTrip,
            Calendar = ReadCsv(archive, "calendar.txt"),
            CalendarDates = ReadCsv(archive, "calendar_dates.txt"),
            Agency = ReadCsv(archive, "agency.txt"),
            FeedInfo = ReadCsv(archive, "feed_info.txt")
        };
    }

    private static HashSet<string> ServiceIds(GtfsFeed feed, DateTimeOffset day)
    {
        var dateStr = day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var weekday = day.DayOfWeek.ToString().ToLowerInvariant();
        var active = new HashSet<string>(StringComparer.Ordinal);

        foreach (var row in feed.Calendar)
        {
            var startDate = row.GetValueOrDefault("start_date", "");
            var endDate = row.GetValueOrDefault("end_date", "");
            var startOk = string.CompareOrdinal(startDate, dateStr) <= 0 &&
                          string.CompareOrdinal(dateStr, endDate) <= 0;
            if (startOk && row.GetValueOrDefault(weekday, "") == "1")
            {
                active.Add(row.GetValueOrDefault("service_id", ""));
            }
        }

        foreach (var row in feed.CalendarDates)
        {
            if (row.GetValueOrDefault("date", "") != dateStr)
            {
                continue;
            }
            var sid = row.GetValueOrDefault("service_id", "");
            var exType = row.GetValueOrDefault("exception_type", "");
            if (exType == "1")
            {
                active.Add(sid);
            }
            else if (exType == "2")
            {
                active.Remove(sid);
            }
        }

        return active;
    }

    internal static int? GtfsSeconds(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }
        var parts = value.Split(':');
        if (parts.Length != 3)
        {
            return null;
        }
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ||
            !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var s))
        {
            return null;
        }
        // GTFS permits hours >= 24 for trips continuing after midnight.
        return h * 3600 + m * 60 + s;
    }

    private static string NonEmptyOr(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (!string.IsNullOrEmpty(c))
            {
                return c;
            }
        }
        return string.Empty;
    }

    private static string FormatIsoMinutes(DateTimeOffset dt) =>
        dt.ToString("yyyy-MM-dd'T'HH:mmzzz", CultureInfo.InvariantCulture);

    public object GetStatus()
    {
        var path = FeedPath();
        var feed = GetFeed();
        if (feed is null)
        {
            return new
            {
                city = "Chennai",
                status = "not_configured",
                data_type = "scheduled",
                message = "No GTFS schedule file is installed. Live arrivals are not connected.",
                source = "CUMTA / transport operator feed (configure a permitted feed locally)",
                feed_file_present = File.Exists(path),
                last_updated = (string?)null,
                counts = new { stops = 0, routes = 0, trips = 0 },
                live_vehicle_tracking = false
            };
        }

        var mtimeUtc = File.GetLastWriteTimeUtc(path);
        var mtimeIst = TimeZoneInfo.ConvertTime(new DateTimeOffset(mtimeUtc, TimeSpan.Zero), Ist);
        return new
        {
            city = "Chennai",
            status = "scheduled_data_loaded",
            data_type = "scheduled",
            message = "Published GTFS timetable loaded. This is not live vehicle tracking.",
            source = "Local GTFS file; see feed attribution and license before public deployment",
            feed_file_present = true,
            last_updated = FormatIsoMinutes(mtimeIst),
            counts = new
            {
                stops = feed.Stops.Count,
                routes = feed.Routes.Count,
                trips = feed.Trips.Count
            },
            live_vehicle_tracking = false
        };
    }

    public object SearchStops(string q, int limit)
    {
        var feed = GetFeed();
        if (feed is null)
        {
            return new
            {
                results = Array.Empty<object>(),
                status = "not_configured",
                message = "Install a permitted Chennai GTFS schedule file to search transit stops."
            };
        }

        var needle = q.Trim();
        var matches = new List<object>();
        foreach (var stop in feed.Stops)
        {
            var name = stop.GetValueOrDefault("stop_name", "");
            if (name.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                double? lat = null;
                double? lon = null;
                var latStr = stop.GetValueOrDefault("stop_lat", "");
                var lonStr = stop.GetValueOrDefault("stop_lon", "");
                if (!string.IsNullOrEmpty(latStr) && !string.IsNullOrEmpty(lonStr))
                {
                    if (double.TryParse(latStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedLat) &&
                        double.TryParse(lonStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedLon))
                    {
                        lat = parsedLat;
                        lon = parsedLon;
                    }
                }
                else if (string.IsNullOrEmpty(latStr) && !string.IsNullOrEmpty(lonStr))
                {
                    if (double.TryParse(lonStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedLon))
                    {
                        lon = parsedLon;
                    }
                }
                else if (!string.IsNullOrEmpty(latStr) && string.IsNullOrEmpty(lonStr))
                {
                    if (double.TryParse(latStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedLat))
                    {
                        lat = parsedLat;
                    }
                }

                matches.Add(new
                {
                    stop_id = stop.GetValueOrDefault("stop_id", ""),
                    name,
                    lat,
                    lon,
                    source_status = "scheduled_stop",
                    accessibility = "unknown"
                });

                if (matches.Count >= limit)
                {
                    break;
                }
            }
        }

        return new
        {
            results = matches,
            status = "scheduled_data_loaded",
            data_type = "scheduled",
            live = false
        };
    }

    public object GetDepartures(string stopId, int limit)
    {
        var feed = GetFeed();
        if (feed is null)
        {
            return new
            {
                results = Array.Empty<object>(),
                status = "not_configured",
                message = "No schedule feed is installed; no departure times can be shown.",
                live = false
            };
        }

        var now = TimeZoneInfo.ConvertTime(_timeProvider.GetUtcNow(), Ist);
        var midnight = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);
        var active = ServiceIds(feed, now);

        var routes = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var r in feed.Routes)
        {
            routes[r.GetValueOrDefault("route_id", "")] = r;
        }

        var trips = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var t in feed.Trips)
        {
            trips[t.GetValueOrDefault("trip_id", "")] = t;
        }

        var results = new List<(string ScheduledTime, object Payload)>();
        if (feed.StopTimesByStop.TryGetValue(stopId, out var stopEntries))
        {
            // Static GTFS stop times are scheduled times, never presented as live predictions.
            foreach (var entry in stopEntries)
            {
                if (!trips.TryGetValue(entry.TripId, out var trip))
                {
                    continue;
                }
                if (!active.Contains(trip.GetValueOrDefault("service_id", "")))
                {
                    continue;
                }
                var seconds = GtfsSeconds(NonEmptyOr(entry.DepartureTime, entry.ArrivalTime));
                if (seconds is null)
                {
                    continue;
                }
                var scheduled = midnight.AddSeconds(seconds.Value);
                if (scheduled < now)
                {
                    continue;
                }

                var routeId = trip.GetValueOrDefault("route_id", "");
                var route = routes.GetValueOrDefault(routeId);
                var routeName = route is not null
                    ? NonEmptyOr(route.GetValueOrDefault("route_short_name"), route.GetValueOrDefault("route_long_name"), "Transit service")
                    : "Transit service";
                var scheduledIso = FormatIsoMinutes(scheduled);
                var minutesUntil = Math.Max(0, (int)Math.Floor((scheduled - now).TotalSeconds / 60.0));

                results.Add((scheduledIso, new
                {
                    trip_id = trip.GetValueOrDefault("trip_id", ""),
                    route_id = routeId,
                    route_name = routeName,
                    route_type = route?.GetValueOrDefault("route_type", "") ?? "",
                    scheduled_time = scheduledIso,
                    minutes_until = minutesUntil,
                    data_type = "scheduled",
                    live = false,
                    accessibility = "unknown"
                }));
            }
        }

        results.Sort((a, b) => string.CompareOrdinal(a.ScheduledTime, b.ScheduledTime));
        return new
        {
            results = results.Take(limit).Select(item => item.Payload).ToList(),
            status = "scheduled_data_loaded",
            data_type = "scheduled",
            live = false,
            message = "Published schedule times only. Delays, cancellations, vehicle position and accessibility are not verified.",
            source = "Configured GTFS schedule",
            checked_at = FormatIsoMinutes(now)
        };
    }

    internal static double DistanceMeters((double Lat, double Lon) a, (double Lat, double Lon) b)
    {
        const double radius = 6_371_000;
        var p1 = a.Lat * Math.PI / 180.0;
        var p2 = b.Lat * Math.PI / 180.0;
        var dp = (b.Lat - a.Lat) * Math.PI / 180.0;
        var dl = (b.Lon - a.Lon) * Math.PI / 180.0;
        var sinDp = Math.Sin(dp / 2.0);
        var sinDl = Math.Sin(dl / 2.0);
        var h = sinDp * sinDp + Math.Cos(p1) * Math.Cos(p2) * sinDl * sinDl;
        return 2.0 * radius * Math.Asin(Math.Min(1.0, Math.Sqrt(h)));
    }

    public object PlanScheduledJourneys(
        string originStopId,
        string destinationStopId,
        int maxTransfers,
        int limit,
        int maxWalkM)
    {
        var feed = GetFeed();
        if (feed is null)
        {
            return new
            {
                results = Array.Empty<object>(),
                status = "not_configured",
                data_type = "scheduled",
                live = false,
                message = "Install a valid GTFS schedule to plan public-transport journeys."
            };
        }

        var stopById = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var row in feed.Stops)
        {
            stopById[row.GetValueOrDefault("stop_id", "")] = row;
        }

        if (!stopById.ContainsKey(originStopId) || !stopById.ContainsKey(destinationStopId))
        {
            return new
            {
                results = Array.Empty<object>(),
                status = "invalid_stop",
                data_type = "scheduled",
                live = false,
                message = "Origin or destination stop ID was not found in the installed feed."
            };
        }

        if (originStopId == destinationStopId)
        {
            return new
            {
                results = Array.Empty<object>(),
                status = "same_stop",
                data_type = "scheduled",
                live = false,
                message = "Choose two different stops."
            };
        }

        var now = TimeZoneInfo.ConvertTime(_timeProvider.GetUtcNow(), Ist);
        var midnight = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);
        var active = ServiceIds(feed, now);

        var trips = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var t in feed.Trips)
        {
            if (active.Contains(t.GetValueOrDefault("service_id", "")))
            {
                trips[t.GetValueOrDefault("trip_id", "")] = t;
            }
        }

        var routes = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var r in feed.Routes)
        {
            routes[r.GetValueOrDefault("route_id", "")] = r;
        }

        // Build a small geographic grid so nearby interchange lookup does not compare
        // every stop against every other stop. A 0.01-degree cell is roughly 1.1 km.
        var coords = new Dictionary<string, (double Lat, double Lon)>(StringComparer.Ordinal);
        var grid = new Dictionary<(int CellY, int CellX), List<string>>();
        foreach (var (sid, row) in stopById)
        {
            if (!double.TryParse(row.GetValueOrDefault("stop_lat", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
                !double.TryParse(row.GetValueOrDefault("stop_lon", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
            {
                continue;
            }
            if (!(lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180))
            {
                continue;
            }
            coords[sid] = (lat, lon);
            var cell = ((int)Math.Floor(lat / 0.01), (int)Math.Floor(lon / 0.01));
            if (!grid.TryGetValue(cell, out var cellStops))
            {
                cellStops = [];
                grid[cell] = cellStops;
            }
            cellStops.Add(sid);
        }

        var nearbyCache = new Dictionary<string, List<(string StopId, double Distance)>>(StringComparer.Ordinal);
        List<(string StopId, double Distance)> NearbyStops(string sid)
        {
            if (nearbyCache.TryGetValue(sid, out var cached))
            {
                return cached;
            }
            if (!coords.TryGetValue(sid, out var point))
            {
                var fallback = new List<(string, double)> { (sid, 0.0) };
                nearbyCache[sid] = fallback;
                return fallback;
            }

            var cellY = (int)Math.Floor(point.Lat / 0.01);
            var cellX = (int)Math.Floor(point.Lon / 0.01);
            // Include a 5x5 cell neighborhood to cover the 2 km maximum radius.
            var found = new List<(string StopId, double Distance)>();
            for (var dy = -2; dy <= 2; dy++)
            {
                for (var dx = -2; dx <= 2; dx++)
                {
                    if (!grid.TryGetValue((cellY + dy, cellX + dx), out var cellStops))
                    {
                        continue;
                    }
                    foreach (var other in cellStops)
                    {
                        var distance = DistanceMeters(point, coords[other]);
                        if (distance <= maxWalkM)
                        {
                            found.Add((other, distance));
                        }
                    }
                }
            }

            if (!found.Any(item => item.StopId == sid))
            {
                found.Add((sid, 0.0));
            }
            nearbyCache[sid] = found;
            return found;
        }

        var results = new List<(int DurationMinutes, int Transfers, string FirstDeparture, object Payload)>();
        var seen = new HashSet<(string, string, string, string)>();
        var originOptions = new List<(string TripId, int Seconds)>();

        if (feed.StopTimesByStop.TryGetValue(originStopId, out var originStopEntries))
        {
            foreach (var entry in originStopEntries)
            {
                if (!trips.ContainsKey(entry.TripId))
                {
                    continue;
                }
                var seconds = GtfsSeconds(NonEmptyOr(entry.DepartureTime, entry.ArrivalTime));
                if (seconds is not null && midnight.AddSeconds(seconds.Value) >= now)
                {
                    originOptions.Add((entry.TripId, seconds.Value));
                }
            }
        }
        originOptions.Sort((a, b) => a.Seconds.CompareTo(b.Seconds));

        string RouteName(Dictionary<string, string>? route) =>
            route is not null
                ? NonEmptyOr(route.GetValueOrDefault("route_short_name"), route.GetValueOrDefault("route_long_name"), "Transit service")
                : "Transit service";

        foreach (var (firstId, _) in originOptions)
        {
            if (!feed.StopsByTrip.TryGetValue(firstId, out var firstStops))
            {
                continue;
            }
            var startIndex = firstStops.FindIndex(item => item.StopId == originStopId);
            if (startIndex < 0)
            {
                continue;
            }
            var firstDepartOpt = GtfsSeconds(NonEmptyOr(firstStops[startIndex].DepartureTime, firstStops[startIndex].ArrivalTime));
            if (firstDepartOpt is null)
            {
                continue;
            }
            var firstDepart = firstDepartOpt.Value;
            var firstTrip = trips[firstId];
            var firstRouteId = firstTrip.GetValueOrDefault("route_id", "");
            var firstRoute = routes.GetValueOrDefault(firstRouteId);
            var firstDepartIso = FormatIsoMinutes(midnight.AddSeconds(firstDepart));

            // Direct journey on a single trip.
            TripStopRow? directEntry = null;
            for (var i = startIndex + 1; i < firstStops.Count; i++)
            {
                if (firstStops[i].StopId == destinationStopId)
                {
                    directEntry = firstStops[i];
                    break;
                }
            }

            if (directEntry is not null)
            {
                var arrivalOpt = GtfsSeconds(NonEmptyOr(directEntry.ArrivalTime, directEntry.DepartureTime));
                var key = (firstId, "", originStopId, destinationStopId);
                if (arrivalOpt is { } arrivalSeconds && arrivalSeconds >= firstDepart && seen.Add(key))
                {
                    var durationMinutes = Math.Max(0, (arrivalSeconds - firstDepart) / 60);
                    results.Add((durationMinutes, 0, firstDepartIso, new
                    {
                        legs = new[]
                        {
                            new
                            {
                                trip_id = firstId,
                                route_id = firstRouteId,
                                route_name = RouteName(firstRoute),
                                origin_stop_id = originStopId,
                                origin_stop_name = stopById[originStopId].GetValueOrDefault("stop_name", "Origin"),
                                destination_stop_id = destinationStopId,
                                destination_stop_name = stopById[destinationStopId].GetValueOrDefault("stop_name", "Destination"),
                                scheduled_departure = firstDepartIso,
                                scheduled_arrival = FormatIsoMinutes(midnight.AddSeconds(arrivalSeconds)),
                                route_type = firstRoute?.GetValueOrDefault("route_type", "") ?? ""
                            }
                        },
                        transfers = 0,
                        duration_minutes = durationMinutes,
                        accessibility = "unknown",
                        data_type = "scheduled",
                        live = false,
                        warnings = new[]
                        {
                            "Timetable only; delays and cancellations are not live.",
                            "Vehicle and stop accessibility are unverified."
                        }
                    }));
                }
            }

            if (maxTransfers < 1)
            {
                continue;
            }

            // One transfer: first trip can arrive at a stop, then the second service
            // may depart from that stop or a nearby stop within the configured radius.
            for (var i = startIndex + 1; i < firstStops.Count; i++)
            {
                var firstTransferSid = firstStops[i].StopId;
                var transferArrOpt = GtfsSeconds(firstStops[i].ArrivalTime);
                if (transferArrOpt is null)
                {
                    continue;
                }
                var transferArrSeconds = transferArrOpt.Value;

                foreach (var (secondOriginSid, walkDistance) in NearbyStops(firstTransferSid))
                {
                    if (secondOriginSid == originStopId)
                    {
                        continue;
                    }
                    // Estimate walking time conservatively at 70 metres/minute, with
                    // a 5-minute minimum interchange buffer.
                    var walkMinutes = Math.Max(5, (int)Math.Ceiling(walkDistance / 70.0));
                    var requiredDeparture = transferArrSeconds + walkMinutes * 60;

                    if (!feed.StopTimesByStop.TryGetValue(secondOriginSid, out var secondCandidates))
                    {
                        continue;
                    }

                    foreach (var secondCand in secondCandidates)
                    {
                        var secondId = secondCand.TripId;
                        if (secondId == firstId || !trips.TryGetValue(secondId, out var secondTrip))
                        {
                            continue;
                        }
                        var secondDepartOpt = GtfsSeconds(secondCand.DepartureTime);
                        if (secondDepartOpt is null || secondDepartOpt.Value < requiredDeparture)
                        {
                            continue;
                        }
                        var secondDepartSeconds = secondDepartOpt.Value;

                        if (!feed.StopsByTrip.TryGetValue(secondId, out var secondStops))
                        {
                            continue;
                        }
                        var secondIndex = secondStops.FindIndex(item => item.StopId == secondOriginSid);
                        if (secondIndex < 0)
                        {
                            continue;
                        }

                        TripStopRow? destEntry = null;
                        for (var j = secondIndex + 1; j < secondStops.Count; j++)
                        {
                            if (secondStops[j].StopId == destinationStopId)
                            {
                                destEntry = secondStops[j];
                                break;
                            }
                        }
                        if (destEntry is null)
                        {
                            continue;
                        }

                        var arrivalOpt = GtfsSeconds(NonEmptyOr(destEntry.ArrivalTime, destEntry.DepartureTime));
                        if (arrivalOpt is null || arrivalOpt.Value < secondDepartSeconds)
                        {
                            continue;
                        }
                        var arrivalSeconds = arrivalOpt.Value;

                        var key = (firstId, secondId, firstTransferSid, secondOriginSid);
                        if (!seen.Add(key))
                        {
                            continue;
                        }

                        var secondRouteId = secondTrip.GetValueOrDefault("route_id", "");
                        var secondRoute = routes.GetValueOrDefault(secondRouteId);
                        var durationMinutes = Math.Max(0, (arrivalSeconds - firstDepart) / 60);

                        var legs = new[]
                        {
                            new
                            {
                                trip_id = firstId,
                                route_id = firstRouteId,
                                route_name = RouteName(firstRoute),
                                origin_stop_id = originStopId,
                                origin_stop_name = stopById[originStopId].GetValueOrDefault("stop_name", originStopId),
                                destination_stop_id = firstTransferSid,
                                destination_stop_name = stopById[firstTransferSid].GetValueOrDefault("stop_name", firstTransferSid),
                                scheduled_departure = firstDepartIso,
                                scheduled_arrival = FormatIsoMinutes(midnight.AddSeconds(transferArrSeconds)),
                                route_type = firstRoute?.GetValueOrDefault("route_type", "") ?? ""
                            },
                            new
                            {
                                trip_id = secondId,
                                route_id = secondRouteId,
                                route_name = RouteName(secondRoute),
                                origin_stop_id = secondOriginSid,
                                origin_stop_name = stopById[secondOriginSid].GetValueOrDefault("stop_name", secondOriginSid),
                                destination_stop_id = destinationStopId,
                                destination_stop_name = stopById[destinationStopId].GetValueOrDefault("stop_name", destinationStopId),
                                scheduled_departure = FormatIsoMinutes(midnight.AddSeconds(secondDepartSeconds)),
                                scheduled_arrival = FormatIsoMinutes(midnight.AddSeconds(arrivalSeconds)),
                                route_type = secondRoute?.GetValueOrDefault("route_type", "") ?? ""
                            }
                        };

                        results.Add((durationMinutes, 1, firstDepartIso, new
                        {
                            legs,
                            transfers = 1,
                            transfer_stop_id = firstTransferSid,
                            transfer_stop_name = stopById[firstTransferSid].GetValueOrDefault("stop_name", firstTransferSid),
                            next_stop_id = secondOriginSid,
                            next_stop_name = stopById[secondOriginSid].GetValueOrDefault("stop_name", secondOriginSid),
                            walking_distance_m = (int)Math.Round(walkDistance, MidpointRounding.ToEven),
                            walking_time_minutes_estimate = walkMinutes,
                            transfer_buffer_minutes = walkMinutes,
                            duration_minutes = durationMinutes,
                            accessibility = "unknown",
                            data_type = "scheduled",
                            live = false,
                            warnings = new[]
                            {
                                "Nearby-stop interchange uses straight-line distance, not a verified pedestrian route.",
                                "Walking time is an estimate; crossings, station entrances and platform access are not modeled.",
                                "Vehicle and stop accessibility are unverified.",
                                "Timetable only; delays and cancellations are not live."
                            }
                        }));
                    }
                }
            }
        }

        results.Sort((a, b) =>
        {
            var durCmp = a.DurationMinutes.CompareTo(b.DurationMinutes);
            if (durCmp != 0) return durCmp;
            var trCmp = a.Transfers.CompareTo(b.Transfers);
            if (trCmp != 0) return trCmp;
            return string.CompareOrdinal(a.FirstDeparture, b.FirstDeparture);
        });

        return new
        {
            results = results.Take(limit).Select(item => item.Payload).ToList(),
            status = "scheduled_data_loaded",
            data_type = "scheduled",
            live = false,
            checked_at = FormatIsoMinutes(now),
            max_walk_m = maxWalkM,
            message = "Timetable-based direct and one-transfer options. Nearby interchanges are straight-line estimates, not verified walking routes. Not live routing; accessibility is unverified."
        };
    }
}
