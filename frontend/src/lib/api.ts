const baseUrl = (import.meta.env.VITE_API_BASE_URL as string | undefined) ?? 'http://localhost:8000';

async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers);
  headers.set('Content-Type', 'application/json');
  const response = await fetch(`${baseUrl}${path}`, { ...init, headers });
  if (!response.ok) {
    const body = await response.json().catch(() => ({}));
    throw new Error(body.detail ?? `Request failed (${response.status})`);
  }
  return response.json() as Promise<T>;
}

export type RouteOption = {
  id: string; title: string; mode: string; duration_minutes: number;
  distance_km: number; accessible: boolean; crowd_level: string;
  notes: string[]; is_demo: boolean; rank?: number; data_source?: string;
};
export type Trip = {
  id: string; origin: string; destination: string; mode: string;
  accessibility_needs: string[]; created_at: string;
};

export const api = {
  routes: (origin: string, destination: string, wheelchair: boolean, modes = 'all') =>
    request<{origin:string;destination:string;results:RouteOption[];data_status:string;message?:string}>(
      `/api/routes?origin=${encodeURIComponent(origin)}&destination=${encodeURIComponent(destination)}&wheelchair_accessible=${wheelchair}&modes=${encodeURIComponent(modes)}`
    ),
  me: () => request<{user:{id:string;email:string|null}}>('/api/me'),
  trips: () => request<{trips:Trip[]}>('/api/trips'),
  saveTrip: (payload: {origin:string;destination:string;mode:'bus'|'metro'|'cab'|'walk'|'mixed';accessibility_needs:string[]}) =>
    request<{trip:Trip}>('/api/trips', {method:'POST', body:JSON.stringify(payload)}),
  feedback: (payload:{category:'accessibility'|'route'|'vehicle'|'app'|'other';message:string}) =>
    request('/api/feedback', {method:'POST', body:JSON.stringify(payload)}),
};
