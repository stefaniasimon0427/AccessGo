from __future__ import annotations

import csv
import math
import os
import zipfile
from datetime import datetime, timedelta
from functools import lru_cache
from pathlib import Path
from typing import Any
from zoneinfo import ZoneInfo

from fastapi import APIRouter, Query

router = APIRouter(prefix="/api/transit", tags=["Chennai transit"])
IST = ZoneInfo("Asia/Kolkata")
DEFAULT_FEED = Path(__file__).resolve().parents[1] / "data" / "chennai_gtfs.zip"


def _feed_path() -> Path:
    configured = os.getenv("CHENNAI_GTFS_PATH")
    return Path(configured).expanduser() if configured else DEFAULT_FEED


def _read_csv(zf: zipfile.ZipFile, filename: str) -> list[dict[str, str]]:
    # Supports standard GTFS zip files and a single enclosing folder.
    candidates = [n for n in zf.namelist() if n == filename or n.endswith("/" + filename)]
    if not candidates:
        return []
    with zf.open(candidates[0]) as raw:
        import io
        return list(csv.DictReader(io.TextIOWrapper(raw, encoding="utf-8-sig", newline="")))


@lru_cache(maxsize=1)
def _load_feed(path_str: str, mtime_ns: int) -> dict[str, Any]:
    path = Path(path_str)
    with zipfile.ZipFile(path) as zf:
        # Keep stop_times compact and indexed by stop ID. Large Chennai GTFS feeds
        # can contain more than a million rows; retaining every CSV row as a dict
        # wastes substantial memory on a developer laptop.
        stop_times_by_stop: dict[str, list[tuple[str, str, str]]] = {}
        stops_by_trip: dict[str, list[tuple[int, str, str, str]]] = {}
        candidates = [n for n in zf.namelist() if n == "stop_times.txt" or n.endswith("/stop_times.txt")]
        if candidates:
            import io
            with zf.open(candidates[0]) as raw:
                reader = csv.DictReader(io.TextIOWrapper(raw, encoding="utf-8-sig", newline=""))
                for row in reader:
                    sid = row.get("stop_id", "")
                    trip_id = row.get("trip_id", "")
                    departure = row.get("departure_time", "")
                    arrival = row.get("arrival_time", "")
                    if sid:
                        stop_times_by_stop.setdefault(sid, []).append((trip_id, departure, arrival))
                    if sid and trip_id:
                        try:
                            sequence = int(row.get("stop_sequence", "0"))
                        except ValueError:
                            sequence = 0
                        stops_by_trip.setdefault(trip_id, []).append((sequence, sid, arrival, departure))
        for trip_stops in stops_by_trip.values():
            trip_stops.sort(key=lambda item: item[0])
        return {
            "stops": _read_csv(zf, "stops.txt"),
            "routes": _read_csv(zf, "routes.txt"),
            "trips": _read_csv(zf, "trips.txt"),
            "stop_times_by_stop": stop_times_by_stop,
            "stops_by_trip": stops_by_trip,
            "calendar": _read_csv(zf, "calendar.txt"),
            "calendar_dates": _read_csv(zf, "calendar_dates.txt"),
            "agency": _read_csv(zf, "agency.txt"),
            "feed_info": _read_csv(zf, "feed_info.txt"),
        }


def _feed() -> dict[str, Any] | None:
    path = _feed_path()
    if not path.is_file():
        return None
    try:
        return _load_feed(str(path.resolve()), path.stat().st_mtime_ns)
    except (OSError, zipfile.BadZipFile, KeyError, UnicodeError):
        return None


def _service_ids(feed: dict[str, Any], day: datetime) -> set[str]:
    date_str = day.strftime("%Y%m%d")
    weekday = day.strftime("%A").lower()
    active: set[str] = set()
    for row in feed["calendar"]:
        try:
            start_ok = row.get("start_date", "") <= date_str <= row.get("end_date", "")
            if start_ok and row.get(weekday) == "1":
                active.add(row.get("service_id", ""))
        except Exception:
            continue
    for row in feed["calendar_dates"]:
        if row.get("date") != date_str:
            continue
        sid = row.get("service_id", "")
        if row.get("exception_type") == "1":
            active.add(sid)
        elif row.get("exception_type") == "2":
            active.discard(sid)
    return active


def _gtfs_seconds(value: str) -> int | None:
    try:
        parts = value.split(":")
        if len(parts) != 3:
            return None
        # GTFS permits hours >= 24 for trips continuing after midnight.
        return int(parts[0]) * 3600 + int(parts[1]) * 60 + int(parts[2])
    except (TypeError, ValueError):
        return None


@router.get("/status")
def transit_status():
    path = _feed_path()
    feed = _feed()
    if feed is None:
        return {
            "city": "Chennai",
            "status": "not_configured",
            "data_type": "scheduled",
            "message": "No GTFS schedule file is installed. Live arrivals are not connected.",
            "source": "CUMTA / transport operator feed (configure a permitted feed locally)",
            "feed_file_present": path.is_file(),
            "last_updated": None,
            "counts": {"stops": 0, "routes": 0, "trips": 0},
            "live_vehicle_tracking": False,
        }
    mtime = datetime.fromtimestamp(path.stat().st_mtime, IST).isoformat(timespec="minutes")
    return {
        "city": "Chennai",
        "status": "scheduled_data_loaded",
        "data_type": "scheduled",
        "message": "Published GTFS timetable loaded. This is not live vehicle tracking.",
        "source": "Local GTFS file; see feed attribution and license before public deployment",
        "feed_file_present": True,
        "last_updated": mtime,
        "counts": {
            "stops": len(feed["stops"]),
            "routes": len(feed["routes"]),
            "trips": len(feed["trips"]),
        },
        "live_vehicle_tracking": False,
    }


@router.get("/stops")
def search_stops(q: str = Query(min_length=2, max_length=100), limit: int = Query(default=8, ge=1, le=20)):
    feed = _feed()
    if feed is None:
        return {"results": [], "status": "not_configured", "message": "Install a permitted Chennai GTFS schedule file to search transit stops."}
    needle = q.casefold().strip()
    matches = []
    for stop in feed["stops"]:
        name = stop.get("stop_name", "")
        if needle in name.casefold():
            try:
                lat = float(stop["stop_lat"]) if stop.get("stop_lat") else None
                lon = float(stop["stop_lon"]) if stop.get("stop_lon") else None
            except ValueError:
                lat = lon = None
            matches.append({
                "stop_id": stop.get("stop_id", ""),
                "name": name,
                "lat": lat,
                "lon": lon,
                "source_status": "scheduled_stop",
                "accessibility": "unknown",
            })
            if len(matches) >= limit:
                break
    return {"results": matches, "status": "scheduled_data_loaded", "data_type": "scheduled", "live": False}


@router.get("/departures")
def stop_departures(stop_id: str = Query(min_length=1, max_length=160), limit: int = Query(default=8, ge=1, le=20)):
    feed = _feed()
    if feed is None:
        return {"results": [], "status": "not_configured", "message": "No schedule feed is installed; no departure times can be shown.", "live": False}
    now = datetime.now(IST)
    active = _service_ids(feed, now)
    routes = {r.get("route_id", ""): r for r in feed["routes"]}
    trips = {t.get("trip_id", ""): t for t in feed["trips"]}
    results = []
    # Static GTFS stop times are scheduled times, never presented as live predictions.
    for trip_id, departure_time, arrival_time in feed["stop_times_by_stop"].get(stop_id, []):
        trip = trips.get(trip_id, {})
        if trip.get("service_id") not in active:
            continue
        seconds = _gtfs_seconds(departure_time or arrival_time)
        if seconds is None:
            continue
        scheduled = now.replace(hour=0, minute=0, second=0, microsecond=0) + timedelta(seconds=seconds)
        if scheduled < now:
            continue
        route = routes.get(trip.get("route_id", ""), {})
        results.append({
            "trip_id": trip.get("trip_id", ""),
            "route_id": trip.get("route_id", ""),
            "route_name": route.get("route_short_name") or route.get("route_long_name") or "Transit service",
            "route_type": route.get("route_type", ""),
            "scheduled_time": scheduled.isoformat(timespec="minutes"),
            "minutes_until": max(0, int((scheduled - now).total_seconds() // 60)),
            "data_type": "scheduled",
            "live": False,
            "accessibility": "unknown",
        })
    results.sort(key=lambda item: item["scheduled_time"])
    return {
        "results": results[:limit],
        "status": "scheduled_data_loaded",
        "data_type": "scheduled",
        "live": False,
        "message": "Published schedule times only. Delays, cancellations, vehicle position and accessibility are not verified.",
        "source": "Configured GTFS schedule",
        "checked_at": now.isoformat(timespec="minutes"),
    }


def _distance_m(a: tuple[float, float], b: tuple[float, float]) -> float:
    """Approximate straight-line distance between two lat/lon points."""
    lat1, lon1 = a
    lat2, lon2 = b
    radius = 6_371_000
    p1, p2 = math.radians(lat1), math.radians(lat2)
    dp = math.radians(lat2 - lat1)
    dl = math.radians(lon2 - lon1)
    h = math.sin(dp / 2) ** 2 + math.cos(p1) * math.cos(p2) * math.sin(dl / 2) ** 2
    return 2 * radius * math.asin(min(1.0, math.sqrt(h)))


@router.get("/journeys")
def plan_scheduled_journeys(
    origin_stop_id: str = Query(min_length=1, max_length=160),
    destination_stop_id: str = Query(min_length=1, max_length=160),
    max_transfers: int = Query(default=1, ge=0, le=1),
    limit: int = Query(default=5, ge=1, le=10),
    max_walk_m: int = Query(default=800, ge=0, le=2000),
):
    """Find direct or one-transfer journeys using indexed scheduled GTFS data."""
    from bisect import bisect_left

    feed = _feed()
    if feed is None:
        return {"results": [], "status": "not_configured", "data_type": "scheduled",
                "live": False, "message": "Install a valid GTFS schedule to plan public-transport journeys."}

    stop_by_id = {row.get("stop_id", ""): row for row in feed["stops"]}
    if origin_stop_id not in stop_by_id or destination_stop_id not in stop_by_id:
        return {"results": [], "status": "invalid_stop", "data_type": "scheduled", "live": False,
                "message": "Origin or destination stop ID was not found in the installed feed."}
    if origin_stop_id == destination_stop_id:
        return {"results": [], "status": "same_stop", "data_type": "scheduled", "live": False,
                "message": "Choose two different stops."}

    now = datetime.now(IST)
    midnight = now.replace(hour=0, minute=0, second=0, microsecond=0)
    active = _service_ids(feed, now)
    trips = {t.get("trip_id", ""): t for t in feed["trips"] if t.get("service_id") in active}
    routes = {r.get("route_id", ""): r for r in feed["routes"]}
    stop_times_by_stop = feed.get("stop_times_by_stop", {})
    trip_stops = feed.get("stops_by_trip", {})

    # Build O(1) stop-position lookups and sorted departures once per request.
    positions: dict[str, dict[str, int]] = {}
    departures: dict[str, list[tuple[int, str]]] = {}
    for trip_id, rows in trip_stops.items():
        if trip_id not in trips:
            continue
        pos = {}
        for i, row in enumerate(rows):
            pos.setdefault(row[1], i)
        positions[trip_id] = pos
    for sid, entries in stop_times_by_stop.items():
        indexed = []
        for trip_id, dep, arr in entries:
            if trip_id not in trips:
                continue
            sec = _gtfs_seconds(dep or arr)
            if sec is not None:
                indexed.append((sec, trip_id))
        indexed.sort()
        departures[sid] = indexed

    # Spatial grid for nearby interchange stops.
    coords: dict[str, tuple[float, float]] = {}
    grid: dict[tuple[int, int], list[str]] = {}
    for sid, row in stop_by_id.items():
        try:
            lat, lon = float(row.get("stop_lat", "")), float(row.get("stop_lon", ""))
        except (TypeError, ValueError):
            continue
        if not (-90 <= lat <= 90 and -180 <= lon <= 180):
            continue
        coords[sid] = (lat, lon)
        grid.setdefault((math.floor(lat / 0.01), math.floor(lon / 0.01)), []).append(sid)

    nearby_cache: dict[str, list[tuple[str, float]]] = {}
    def nearby_stops(sid: str) -> list[tuple[str, float]]:
        if sid in nearby_cache:
            return nearby_cache[sid]
        point = coords.get(sid)
        if point is None:
            nearby_cache[sid] = [(sid, 0.0)]
            return nearby_cache[sid]
        cy, cx = math.floor(point[0] / 0.01), math.floor(point[1] / 0.01)
        found = []
        for dy in (-2, -1, 0, 1, 2):
            for dx in (-2, -1, 0, 1, 2):
                for other in grid.get((cy + dy, cx + dx), []):
                    distance = _distance_m(point, coords[other])
                    if distance <= max_walk_m:
                        found.append((other, distance))
        if not any(x[0] == sid for x in found):
            found.append((sid, 0.0))
        nearby_cache[sid] = found
        return found

    origin_departures = departures.get(origin_stop_id, [])
    now_seconds = int((now - midnight).total_seconds())
    first_start = bisect_left(origin_departures, (now_seconds, ""))
    # Bound the search workload on large feeds; departures are chronological.
    origin_options = origin_departures[first_start:first_start + 120]

    results: list[dict[str, Any]] = []
    seen: set[tuple[str, str, str, str]] = set()

    for first_depart, first_id in origin_options:
        first_stops = trip_stops.get(first_id, [])
        start_index = positions.get(first_id, {}).get(origin_stop_id)
        if start_index is None:
            continue
        first_trip = trips[first_id]
        first_route = routes.get(first_trip.get("route_id", ""), {})
        first_depart_row = first_stops[start_index]
        actual_depart = _gtfs_seconds(first_depart_row[3] or first_depart_row[2])
        if actual_depart is None:
            continue

        dest_index = positions.get(first_id, {}).get(destination_stop_id)
        if dest_index is not None and dest_index > start_index:
            dest_row = first_stops[dest_index]
            arr = _gtfs_seconds(dest_row[2] or dest_row[3])
            key = (first_id, "", origin_stop_id, destination_stop_id)
            if arr is not None and arr >= actual_depart and key not in seen:
                seen.add(key)
                results.append({
                    "legs": [{
                        "trip_id": first_id, "route_id": first_trip.get("route_id", ""),
                        "route_name": first_route.get("route_short_name") or first_route.get("route_long_name") or "Transit service",
                        "origin_stop_id": origin_stop_id, "origin_stop_name": stop_by_id[origin_stop_id].get("stop_name", "Origin"),
                        "destination_stop_id": destination_stop_id, "destination_stop_name": stop_by_id[destination_stop_id].get("stop_name", "Destination"),
                        "scheduled_departure": (midnight + timedelta(seconds=actual_depart)).isoformat(timespec="minutes"),
                        "scheduled_arrival": (midnight + timedelta(seconds=arr)).isoformat(timespec="minutes"),
                        "route_type": first_route.get("route_type", "")
                    }],
                    "transfers": 0, "duration_minutes": max(0, int((arr - actual_depart) / 60)),
                    "accessibility": "unknown", "data_type": "scheduled", "live": False,
                    "warnings": ["Timetable only; delays and cancellations are not live.", "Vehicle and stop accessibility are unverified."]
                })

        if max_transfers == 0:
            continue

        for transfer_row in first_stops[start_index + 1:]:
            transfer_sid = transfer_row[1]
            transfer_arr = _gtfs_seconds(transfer_row[2] or transfer_row[3])
            if transfer_arr is None:
                continue
            for second_sid, walk_distance in nearby_stops(transfer_sid):
                if second_sid == origin_stop_id:
                    continue
                walk_minutes = max(5, math.ceil(walk_distance / 70))
                required = transfer_arr + walk_minutes * 60
                indexed = departures.get(second_sid, [])
                begin = bisect_left(indexed, (required, ""))
                # A small chronological candidate window avoids quadratic scans
                # while retaining the earliest practical connecting services.
                for second_depart, second_id in indexed[begin:begin + 40]:
                    if second_id == first_id:
                        continue
                    second_pos = positions.get(second_id, {})
                    second_index = second_pos.get(second_sid)
                    dest_pos = second_pos.get(destination_stop_id)
                    if second_index is None or dest_pos is None or dest_pos <= second_index:
                        continue
                    second_stops = trip_stops[second_id]
                    arrival = _gtfs_seconds(second_stops[dest_pos][2] or second_stops[dest_pos][3])
                    if arrival is None or arrival < second_depart:
                        continue
                    key = (first_id, second_id, transfer_sid, second_sid)
                    if key in seen:
                        continue
                    seen.add(key)
                    second_trip = trips[second_id]
                    second_route = routes.get(second_trip.get("route_id", ""), {})
                    results.append({
                        "legs": [
                            {
                                "trip_id": first_id, "route_id": first_trip.get("route_id", ""),
                                "route_name": first_route.get("route_short_name") or first_route.get("route_long_name") or "Transit service",
                                "origin_stop_id": origin_stop_id, "origin_stop_name": stop_by_id[origin_stop_id].get("stop_name", origin_stop_id),
                                "destination_stop_id": transfer_sid, "destination_stop_name": stop_by_id[transfer_sid].get("stop_name", transfer_sid),
                                "scheduled_departure": (midnight + timedelta(seconds=actual_depart)).isoformat(timespec="minutes"),
                                "scheduled_arrival": (midnight + timedelta(seconds=transfer_arr)).isoformat(timespec="minutes"),
                                "route_type": first_route.get("route_type", "")
                            },
                            {
                                "trip_id": second_id, "route_id": second_trip.get("route_id", ""),
                                "route_name": second_route.get("route_short_name") or second_route.get("route_long_name") or "Transit service",
                                "origin_stop_id": second_sid, "origin_stop_name": stop_by_id[second_sid].get("stop_name", second_sid),
                                "destination_stop_id": destination_stop_id, "destination_stop_name": stop_by_id[destination_stop_id].get("stop_name", destination_stop_id),
                                "scheduled_departure": (midnight + timedelta(seconds=second_depart)).isoformat(timespec="minutes"),
                                "scheduled_arrival": (midnight + timedelta(seconds=arrival)).isoformat(timespec="minutes"),
                                "route_type": second_route.get("route_type", "")
                            }
                        ],
                        "transfers": 1, "transfer_stop_id": transfer_sid,
                        "transfer_stop_name": stop_by_id[transfer_sid].get("stop_name", transfer_sid),
                        "next_stop_id": second_sid, "next_stop_name": stop_by_id[second_sid].get("stop_name", second_sid),
                        "walking_distance_m": round(walk_distance),
                        "walking_time_minutes_estimate": walk_minutes,
                        "transfer_buffer_minutes": walk_minutes,
                        "duration_minutes": max(0, int((arrival - actual_depart) / 60)),
                        "accessibility": "unknown", "data_type": "scheduled", "live": False,
                        "warnings": [
                            "Nearby-stop interchange uses straight-line distance, not a verified pedestrian route.",
                            "Walking time is an estimate; crossings, station entrances and platform access are not modeled.",
                            "Vehicle and stop accessibility are unverified.",
                            "Timetable only; delays and cancellations are not live."
                        ]
                    })
                    if len(results) >= 100:
                        break
                if len(results) >= 100:
                    break
            if len(results) >= 100:
                break

    results.sort(key=lambda item: (item["duration_minutes"], item["transfers"], item["legs"][0]["scheduled_departure"]))
    return {
        "results": results[:limit], "status": "scheduled_data_loaded", "data_type": "scheduled",
        "live": False, "checked_at": now.isoformat(timespec="minutes"), "max_walk_m": max_walk_m,
        "message": "Timetable-based direct and one-transfer options. Nearby interchanges are straight-line estimates, not verified walking routes. Not live routing; accessibility is unverified."
    }
