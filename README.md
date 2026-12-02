# AccessGo — Smart Mobility Web App

A starter monorepo for an accessibility-first mobility web app:
- `frontend/`: React + Vite + TypeScript + Supabase Auth
- `backend/`: FastAPI + Supabase/Postgres
- `supabase/schema.sql`: tables, indexes, and Row Level Security policies

**Important:** route data included in the UI is demo data. Live vehicle positions, verified wheelchair accessibility, ticketing/payments, and emergency dispatch need integrations with real providers and operational partners.

## 1. Requirements
- Node.js 20+
- Python 3.11+
- A Supabase project

## 2. Configure Supabase
1. Create a project at https://supabase.com.
2. Open SQL Editor and run `supabase/schema.sql`.
3. In Project Settings → API, copy the Project URL, anon/publishable key, and service-role key.
4. Keep the service-role key only in the backend `.env`. Never put it in the frontend.

## 3. Run the backend
```bash
cd backend
python -m venv .venv
# Windows PowerShell:
.venv\Scripts\Activate.ps1
# macOS/Linux:
# source .venv/bin/activate
pip install -r requirements.txt
copy .env.example .env   # Windows; on macOS/Linux: cp .env.example .env
# Fill in SUPABASE_URL, SUPABASE_SERVICE_ROLE_KEY, SUPABASE_ANON_KEY
uvicorn app.main:app --reload --port 8000
```
API docs: http://localhost:8000/docs

## 4. Run the frontend
In a second terminal:
```bash
cd frontend
npm install
copy .env.example .env   # Windows; on macOS/Linux: cp .env.example .env
# Fill in VITE_SUPABASE_URL and VITE_SUPABASE_ANON_KEY
npm run dev
```
Open the URL printed by Vite (usually http://localhost:5173).

## 5. Figma Make code: preserve your design
1. Export/download the Figma Make source.
2. Keep a backup of this starter before merging.
3. Copy the exported screens/components/assets into `frontend/src/figma/` (create this folder).
4. Install any packages named in the exported project's `package.json`; resolve version conflicts rather than replacing blindly.
5. Keep `src/lib/supabase.ts` and `src/lib/api.ts` as the integration layer.
6. In `App.tsx`, replace the starter layout with the exported root component, then connect its controls to `api.ts` and Supabase Auth.
7. Copy exported images/fonts into `frontend/public/` and update their paths.
8. Compare each screen side-by-side with Figma at mobile and desktop widths. Preserve original spacing, typography, colours, icons, and responsive breakpoints.
Do not paste the entire export over this repo without reviewing it: Figma exports can include their own routing, CSS, and dependencies.

## 6. Environment variables
Backend `.env`:
- `SUPABASE_URL`
- `SUPABASE_ANON_KEY`
- `SUPABASE_SERVICE_ROLE_KEY` (server only)
- `FRONTEND_ORIGINS` (comma-separated origins)

Frontend `.env`:
- `VITE_SUPABASE_URL`
- `VITE_SUPABASE_ANON_KEY`
- `VITE_API_BASE_URL=http://localhost:8000`

## 7. Current API
- `GET /health`
- `GET /api/routes?origin=...&destination=...&wheelchair_accessible=true`
- `GET /api/me` (requires Supabase access token)
- `GET /api/trips` (requires auth)
- `POST /api/trips` (requires auth)
- `POST /api/feedback` (requires auth)
- `GET /api/alerts` (requires auth)

The route endpoint returns clearly labelled demo results until a transit provider is connected.
