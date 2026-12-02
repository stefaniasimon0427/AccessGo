from datetime import datetime
from typing import Literal
from pydantic import BaseModel, Field

class TripCreate(BaseModel):
    origin: str = Field(min_length=1, max_length=180)
    destination: str = Field(min_length=1, max_length=180)
    mode: Literal["bus", "metro", "cab", "walk", "mixed"] = "mixed"
    accessibility_needs: list[str] = Field(default_factory=list, max_length=12)

class FeedbackCreate(BaseModel):
    category: Literal["accessibility", "route", "vehicle", "app", "other"] = "other"
    message: str = Field(min_length=3, max_length=2000)

class RouteResult(BaseModel):
    id: str
    title: str
    mode: str
    duration_minutes: int
    distance_km: float
    accessible: bool
    crowd_level: Literal["low", "moderate", "high", "unknown"]
    notes: list[str]
    is_demo: bool = True
