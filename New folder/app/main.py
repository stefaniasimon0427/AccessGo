from contextlib import asynccontextmanager
from uuid import uuid4
from fastapi import FastAPI, Depends, HTTPException, Query
from fastapi.middleware.cors import CORSMiddleware
from supabase import Client
from .config import get_settings
from .dependencies import get_current_user, get_supabase
from .schemas import TripCreate, FeedbackCreate

settings = get_settings()

@asynccontextmanager
async def lifespan(app: FastAPI):
    yield

app = FastAPI(title="AccessGo API", version="0.1.0", description="Accessibility-first smart mobility API", lifespan=lifespan)
app.add_middleware(
    CORSMiddleware,
    allow_origins=settings.origins,
    allow_credentials=True,
    allow_methods=["GET", "POST", "PATCH", "DELETE", "OPTIONS"],
    allow_headers=["Authorization", "Content-Type"],
)

@app.get("/health")
def health():
    return {"status": "ok", "service": "accessgo-api"}

@app.get("/api/routes")
def search_routes(
    origin: str = Query(min_length=1, max_length=180),
    destination: str = Query(min_length=1, max_length=180),
    wheelchair_accessible: bool = False,
):
    # DEMO ONLY: replace with a real GTFS/GTFS-Realtime or city transit provider.
    routes = [
        {"id":"demo-1","title":"Step-free public transit","mode":"Metro + walk","duration_minutes":32,"distance_km":8.4,"accessible":True,"crowd_level":"moderate","notes":["Step-free transfer information is illustrative","Confirm elevator status with the operator"],"is_demo":True},
        {"id":"demo-2","title":"Lower-transfer route","mode":"Bus + walk","duration_minutes":41,"distance_km":7.1,"accessible":False,"crowd_level":"unknown","notes":["Accessibility not verified","Check boarding conditions before travel"],"is_demo":True},
        {"id":"demo-3","title":"Direct cab option","mode":"Cab","duration_minutes":24,"distance_km":8.9,"accessible":False,"crowd_level":"low","notes":["Vehicle accessibility must be confirmed with provider"],"is_demo":True},
    ]
    if wheelchair_accessible:
        routes = [route for route in routes if route["accessible"]]
    return {"origin": origin, "destination": destination, "results": routes, "data_status": "demo"}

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
        if not result.data:
            raise RuntimeError("Empty insert result")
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
