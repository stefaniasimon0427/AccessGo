from contextlib import asynccontextmanager
from typing import Literal
from urllib.parse import quote
import httpx
from fastapi import FastAPI, Depends, HTTPException, Query
from fastapi.middleware.cors import CORSMiddleware
from supabase import Client
from .config import get_settings
from .dependencies import get_current_user, get_supabase
from .schemas import TripCreate, FeedbackCreate
from .transit import router as transit_router

settings = get_settings()
HTTP_TIMEOUT = httpx.Timeout(8.0, connect=4.0)
USER_AGENT = "AccessGoMobilityDemo/1.0 (student accessibility project)"

@asynccontextmanager
async def lifespan(app: FastAPI):
    yield

app = FastAPI(title="AccessGo API", version="0.2.0", description="Accessibility-first smart mobility API", lifespan=lifespan)
app.include_router(transit_router)

app.add_middleware(
    CORSMiddleware,
    allow_origins=settings.origins,
    allow_credentials=True,
    allow_methods=["GET", "POST", "PATCH", "DELETE", "OPTIONS"],
    allow_headers=["Authorization", "Content-Type"],
)

@app.get("/health")
def health():
    return {"status": "ok", "service": "accessgo-api", "region": "Tamil Nadu first"}

@app.get("/api/places")
async def search_places(q: str = Query(min_length=2, max_length=160)):
    """Live place search through OpenStreetMap Nominatim; results are geocoding, not transport data."""
    params = {"q": f"{q}, Tamil Nadu, India", "format": "jsonv2", "limit": 6, "countrycodes": "in", "addressdetails": 1}
    try:
        async with httpx.AsyncClient(timeout=HTTP_TIMEOUT, headers={"User-Agent": USER_AGENT}) as client:
            response = await client.get("https://nominatim.openstreetmap.org/search", params=params)
            response.raise_for_status()
            raw = response.json()
        return {"results": [{"name": item.get("display_name", q), "lat": float(item["lat"]), "lng": float(item["lon"]), "source": "OpenStreetMap"} for item in raw] , "data_status": "live"}
    except (httpx.HTTPError, ValueError, KeyError):
        return {"results": [], "data_status": "unavailable", "message": "Live place search is temporarily unavailable. You can still enter a place manually."}

async def osrm_route(origin: str, destination: str, profile: str):
    """Geocode endpoints and request an estimated walking/cycling/driving path from OSRM."""
    headers = {"User-Agent": USER_AGENT}
    async with httpx.AsyncClient(timeout=HTTP_TIMEOUT, headers=headers) as client:
        async def geocode(q: str):
            resp = await client.get("https://nominatim.openstreetmap.org/search", params={"q": f"{q}, Tamil Nadu, India", "format": "jsonv2", "limit": 1, "countrycodes": "in"})
            resp.raise_for_status()
            data = resp.json()
            if not data: return None
            return float(data[0]["lon"]), float(data[0]["lat"])
        a, b = await geocode(origin), await geocode(destination)
        if not a or not b: return None
        coords = f"{a[0]},{a[1]};{b[0]},{b[1]}"
        resp = await client.get(f"https://router.project-osrm.org/route/v1/{profile}/{coords}", params={"overview":"false", "steps":"false"})
        resp.raise_for_status()
        data = resp.json()
        if data.get("code") != "Ok" or not data.get("routes"): return None
        route = data["routes"][0]
        return {"duration_minutes": max(1, round(route["duration"] / 60)), "distance_km": round(route["distance"] / 1000, 1)}

@app.get("/api/routes")
async def search_routes(
    origin: str = Query(min_length=1, max_length=180),
    destination: str = Query(min_length=1, max_length=180),
    wheelchair_accessible: bool = False,
    modes: str = "all",
):
    """Hybrid results: road-network estimates where available; public transit remains labelled demo."""
    allowed = {part.strip().lower() for part in modes.split(",") if part.strip()}
    if not allowed: allowed = {"all"}
    results = []
    live_available = False
    profiles = [("driving", "Taxi / road", "driving", "taxi")]
    for key, label, profile, mode in profiles:
        if "all" not in allowed and key not in allowed and mode not in allowed: continue
        try:
            route = await osrm_route(origin, destination, profile)
        except (httpx.HTTPError, ValueError, KeyError):
            route = None
        if route:
            live_available = True
            results.append({"id": f"live-{key}", "title": {"walking":"Walking route estimate", "cycling":"Cycling route estimate", "driving":"Road journey estimate"}[key], "mode": label, **route, "accessible": False if key != "walking" else False, "crowd_level": "unknown", "notes": ["Live road-network estimate from OpenStreetMap/OSRM", "Step-free access, traffic, fares and service status are not verified"], "is_demo": False, "data_source": "OSRM/OpenStreetMap"})

    # Walking and cycling are displayed as clearly labelled demo options because the public OSRM demo service does not provide reliable profiles for these modes.
    active_modes = allowed
    if "all" in active_modes or "walking" in active_modes or "walk" in active_modes:
        results.append({"id":"demo-walk", "title":"Walking route (illustrative)", "mode":"Walk", "duration_minutes":35, "distance_km":2.4, "accessible":False, "crowd_level":"unknown", "notes":["Illustrative estimate only; route geometry is not calculated", "Footpath quality, crossings and step-free access are not verified"], "is_demo":True, "data_source":"Demo"})
    if "all" in active_modes or "cycling" in active_modes or "cycle" in active_modes:
        results.append({"id":"demo-cycle", "title":"Cycling route (illustrative)", "mode":"Cycle", "duration_minutes":18, "distance_km":4.0, "accessible":False, "crowd_level":"unknown", "notes":["Illustrative estimate only; route geometry is not calculated", "Cycle lanes and road safety are not verified"], "is_demo":True, "data_source":"Demo"})

    # Public transport options are honest demo placeholders until a verified operator/GTFS feed is configured.
    transit = [
        {"id":"demo-metro", "title":"Metro + walking (illustrative)", "mode":"Metro + walk", "duration_minutes":32, "distance_km":8.4, "accessible":False, "crowd_level":"unknown", "notes":["Illustrative journey only; no live Chennai Metro feed connected", "Confirm lift/elevator and station access with the operator"], "is_demo":True, "data_source":"Demo"},
        {"id":"demo-bus", "title":"Bus + walking (illustrative)", "mode":"Bus + walk", "duration_minutes":41, "distance_km":7.1, "accessible":False, "crowd_level":"unknown", "notes":["Illustrative journey only; no live bus timetable connected", "Check boarding and wheelchair access with the operator"], "is_demo":True, "data_source":"Demo"},
        {"id":"demo-train", "title":"Suburban train + walk (illustrative)", "mode":"Train + walk", "duration_minutes":38, "distance_km":9.2, "accessible":False, "crowd_level":"unknown", "notes":["Illustrative journey only; no live railway timetable connected", "Verify platform, lift and service information before travel"], "is_demo":True, "data_source":"Demo"},
    ]
    transit_keys = {"metro", "bus", "train", "transit", "all"}
    if allowed & transit_keys:
        results.extend([r for r in transit if "all" in allowed or ("metro" in allowed and "Metro" in r["mode"]) or ("bus" in allowed and "Bus" in r["mode"]) or ("train" in allowed and "Train" in r["mode"]) or "transit" in allowed])
    if wheelchair_accessible:
        # This control is a preference, not a strict filter. Never silently hide every
        # route when accessibility metadata is missing; label unverified options clearly.
        for result in results:
            if result.get("accessible") is not True:
                result["notes"] = [
                    "STEP-FREE ACCESS NOT VERIFIED — shown for comparison, not confirmed wheelchair-friendly",
                    *result.get("notes", []),
                ]
    # Verified accessible routes rank first; unknown/unverified options remain visible.
    results.sort(key=lambda r: (not (r.get("accessible") is True), r["duration_minutes"], r["distance_km"]))
    for index, result in enumerate(results, start=1): result["rank"] = index
    message = "Road estimates may be live. Public transport, walking and cycling entries marked DEMO are illustrative until verified feeds/routing profiles are connected. Accessibility is not independently verified."
    if wheelchair_accessible:
        if any(result.get("accessible") is True for result in results):
            message = "Step-free preference is on: routes with verified step-free access are ranked first. Other options are labelled if access is unverified."
        else:
            message = "Step-free preference is on, but no current route has verified step-free access data. Options are shown for comparison only and are NOT confirmed wheelchair-friendly. Confirm access with the operator before travelling."
    return {"origin": origin, "destination": destination, "results": results, "data_status": "hybrid" if live_available else "demo", "message": message}

@app.get("/api/me")
def me(user: dict = Depends(get_current_user)):
    return {"user": user}

@app.get("/api/trips")
def list_trips(user: dict = Depends(get_current_user), db: Client = Depends(get_supabase)):
    try:
        result = db.table("trips").select("*").eq("user_id", user["id"]).order("created_at", desc=True).execute()
        return {"trips": result.data or []}
    except Exception as exc:
        raise HTTPException(status_code=500, detail="Could not load trips. Check the Supabase schema.") from exc

@app.post("/api/trips", status_code=201)
def create_trip(payload: TripCreate, user: dict = Depends(get_current_user), db: Client = Depends(get_supabase)):
    record = {"user_id": user["id"], **payload.model_dump()}
    try:
        result = db.table("trips").insert(record).execute()
        if not result.data: raise RuntimeError("Empty insert result")
        return {"trip": result.data[0]}
    except Exception as exc:
        raise HTTPException(status_code=500, detail="Could not save trip. Check the Supabase schema.") from exc

@app.post("/api/feedback", status_code=201)
def submit_feedback(payload: FeedbackCreate, user: dict = Depends(get_current_user), db: Client = Depends(get_supabase)):
    try:
        result = db.table("feedback").insert({"user_id": user["id"], **payload.model_dump()}).execute()
        return {"feedback": result.data[0] if result.data else {"submitted": True}}
    except Exception as exc:
        raise HTTPException(status_code=500, detail="Could not submit feedback. Check the Supabase schema.") from exc

@app.get("/api/alerts")
def list_alerts(user: dict = Depends(get_current_user), db: Client = Depends(get_supabase)):
    try:
        result = db.table("alerts").select("*").eq("user_id", user["id"]).order("created_at", desc=True).limit(50).execute()
        return {"alerts": result.data or []}
    except Exception as exc:
        raise HTTPException(status_code=500, detail="Could not load alerts. Check the Supabase schema.") from exc
