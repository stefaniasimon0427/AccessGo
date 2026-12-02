from fastapi import Depends, HTTPException
from fastapi.security import HTTPAuthorizationCredentials, HTTPBearer
from supabase import create_client, Client
from .config import get_settings

bearer = HTTPBearer(auto_error=False)

def get_supabase() -> Client:
    settings = get_settings()
    if not settings.supabase_url or not settings.supabase_service_role_key:
        raise HTTPException(status_code=503, detail="Supabase is not configured. Set backend environment variables.")
    return create_client(settings.supabase_url, settings.supabase_service_role_key)

def get_current_user(
    credentials: HTTPAuthorizationCredentials | None = Depends(bearer),
    settings=Depends(get_settings),
) -> dict:
    if not credentials:
        raise HTTPException(status_code=401, detail="Sign in to continue.")
    if not settings.supabase_url or not settings.supabase_anon_key:
        raise HTTPException(status_code=503, detail="Supabase auth is not configured.")
    try:
        auth_client = create_client(settings.supabase_url, settings.supabase_anon_key)
        response = auth_client.auth.get_user(credentials.credentials)
        user = getattr(response, "user", None)
        if not user:
            raise ValueError("No user returned")
        return {"id": str(user.id), "email": user.email}
    except Exception:
        raise HTTPException(status_code=401, detail="Invalid or expired access token.")
