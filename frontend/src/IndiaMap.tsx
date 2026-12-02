import { FormEvent, useEffect, useState } from 'react';
import { Map, Search, MapPin } from "lucide-react";
import { MapContainer, TileLayer, Marker, Popup, useMap, useMapEvents } from 'react-leaflet';
import L from 'leaflet';
import 'leaflet/dist/leaflet.css';

type Place = { name: string; lat: number; lng: number; source?: string };
const tamilNaduCenter: [number, number] = [10.7905, 78.7047];
const markerIcon = L.icon({
  iconUrl: 'https://unpkg.com/leaflet@1.9.4/dist/images/marker-icon.png',
  iconRetinaUrl: 'https://unpkg.com/leaflet@1.9.4/dist/images/marker-icon-2x.png',
  shadowUrl: 'https://unpkg.com/leaflet@1.9.4/dist/images/marker-shadow.png',
  iconSize: [25, 41], iconAnchor: [12, 41],
});

function MapClickHandler({ onSelect }: { onSelect: (lat: number, lng: number) => void }) {
  useMapEvents({ click(event) { onSelect(event.latlng.lat, event.latlng.lng); } });
  return null;
}
function FocusPlace({ place }: { place: Place | null }) {
  const map = useMap();
  useEffect(() => {
    if (place) map.flyTo([place.lat, place.lng], 13, { duration: 0.7 });
  }, [map, place]);
  return null;
}

export default function IndiaMap() {
  const [query, setQuery] = useState('');
  const [places, setPlaces] = useState<Place[]>([]);
  const [selected, setSelected] = useState<Place | null>(null);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('Search a Tamil Nadu place or click the map to inspect coordinates.');

  async function search(e: FormEvent) {
    e.preventDefault();
    if (query.trim().length < 2) { setMessage('Enter at least 2 characters to search.'); return; }
    setBusy(true); setMessage('Searching OpenStreetMap…');
    try {
      const base = (import.meta.env.VITE_API_BASE_URL as string | undefined) ?? 'http://localhost:8000';
      const response = await fetch(`${base}/api/places?q=${encodeURIComponent(query.trim())}`);
      if (!response.ok) throw new Error('Place search is temporarily unavailable.');
      const data = await response.json();
      setPlaces(data.results ?? []);
      if (data.results?.length) {
        const first = data.results[0]; setSelected(first); setMessage(`${data.results.length} place results · ${data.data_status === 'live' ? 'OpenStreetMap data' : 'live search unavailable'}`);
      } else setMessage(data.message ?? 'No matching places found. Try a nearby town or landmark.');
    } catch { setMessage('Live place search is unavailable. The map still works; try again in a moment.'); }
    finally { setBusy(false); }
  }

  return <section className="map-panel" aria-label="Tamil Nadu interactive map">
    <div className="map-heading"><div><span className="eyebrow muted">EXPLORE THE REGION</span><h2>Tamil Nadu map</h2></div><span className="map-live-label">Place search · OSM</span></div>
    <form className="map-search" onSubmit={search}>
      <input value={query} onChange={e => setQuery(e.target.value)} placeholder="Search Chennai, Madurai, Coimbatore…" aria-label="Search a place in Tamil Nadu" />
      <button type="submit" disabled={busy}>{busy ? 'Searching…' : 'Search places'}</button>
    </form>
    <p className="map-status" role="status">{message}</p>
    {places.length > 0 && <div className="place-results">{places.map((place, i) => <button type="button" key={`${place.lat}-${place.lng}-${i}`} onClick={() => setSelected(place)}><MapPin size={15}/><span>{place.name}</span></button>)}</div>}
    <div className="map-canvas"><MapContainer center={tamilNaduCenter} zoom={7} scrollWheelZoom style={{ height: '100%', width: '100%' }}>
      <TileLayer attribution='&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap contributors</a>' url="https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png" />
      <FocusPlace place={selected}/>
      {places.map((place, i) => <Marker key={`${place.lat}-${place.lng}-${i}`} position={[place.lat, place.lng]} icon={markerIcon}><Popup><strong>{place.name}</strong><br/>Place result from OpenStreetMap.</Popup></Marker>)}
      <MapClickHandler onSelect={(lat, lng) => { const place = { name: 'Selected map point', lat, lng }; setSelected(place); setMessage(`Selected coordinates: ${lat.toFixed(5)}, ${lng.toFixed(5)} · not an accessibility verification.`); }}/>
    </MapContainer></div>
    {selected && <p className="selected-place"><MapPin size={15}/> {selected.name} · {selected.lat.toFixed(4)}, {selected.lng.toFixed(4)}</p>}
    <p className="map-disclaimer">Map tiles and place search require an internet connection. Place listings do not verify wheelchair access, live transit, fares or operating status.</p>
  </section>;
}
