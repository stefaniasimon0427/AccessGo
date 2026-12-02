import { FormEvent, useEffect, useState } from 'react';
import { Accessibility, AlertTriangle, ArrowRight, BusFront, CheckCircle2, Clock3, Database, Footprints, RefreshCw, Search, TrainFront, Users } from 'lucide-react';

const API_BASE = (import.meta.env.VITE_API_BASE_URL as string | undefined) ?? 'http://localhost:8000';

type TransitStatus = {
  city: string; status: string; data_type: string; message: string; source: string;
  last_updated: string | null; counts: { stops: number; routes: number; trips: number }; live_vehicle_tracking: boolean;
};
type Stop = { stop_id: string; name: string; lat: number | null; lon: number | null; accessibility: string };
type Departure = { trip_id: string; route_id: string; route_name: string; route_type: string; scheduled_time: string; minutes_until: number; data_type: string; live: boolean; accessibility: string };
type JourneyLeg = { route_name: string; route_type: string; from_stop: string; to_stop: string; departure_time: string; arrival_time: string };
type Journey = { id: string; transfer_count: number; origin_stop: string; destination_stop: string; departure_time: string; arrival_time: string; duration_minutes: number; legs: JourneyLeg[]; accessibility: string; data_type: string; live: boolean; accessibility_note: string };
type ApiJourneyLeg = { trip_id: string; route_name: string; route_type: string; origin_stop_name: string; destination_stop_name: string; scheduled_departure: string; scheduled_arrival: string };
type ApiJourney = { legs: ApiJourneyLeg[]; transfers: number; duration_minutes: number; accessibility: string; data_type: string; live: boolean; warnings?: string[] };
type ApiJourneyResponse = { results: ApiJourney[]; status: string; message?: string };

async function getJson<T>(path: string): Promise<T> {
  const response = await fetch(`${API_BASE}${path}`);
  if (!response.ok) {
    const body = await response.json().catch(() => ({}));
    const detail = typeof body.detail === 'string'
      ? body.detail
      : Array.isArray(body.detail)
        ? body.detail.map((item: { msg?: string }) => item.msg).filter(Boolean).join('; ')
        : '';
    throw new Error(detail || `Transit service returned ${response.status}`);
  }
  return response.json() as Promise<T>;
}
function clock(value: string) { return new Date(value).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }); }
function modeName(type: string) {
  const n = Number(type);
  if (n === 1) return 'Metro / rail';
  if (n === 2) return 'Rail';
  if (n === 3) return 'Bus';
  if (n === 4) return 'Ferry';
  return 'Transit';
}

export default function TransitPanel() {
  const [status, setStatus] = useState<TransitStatus | null>(null);
  const [query, setQuery] = useState('');
  const [stops, setStops] = useState<Stop[]>([]);
  const [selected, setSelected] = useState<Stop | null>(null);
  const [departures, setDepartures] = useState<Departure[]>([]);
  const [message, setMessage] = useState('');
  const [loading, setLoading] = useState(false);
  const [origin, setOrigin] = useState('');
  const [destination, setDestination] = useState('');
  const [originMatches, setOriginMatches] = useState<Stop[]>([]);
  const [destinationMatches, setDestinationMatches] = useState<Stop[]>([]);
  const [originStopId, setOriginStopId] = useState('');
  const [destinationStopId, setDestinationStopId] = useState('');
  const [matchingStopsLoading, setMatchingStopsLoading] = useState(false);
  const [wheelchair, setWheelchair] = useState(true);
  const [fewerTransfers, setFewerTransfers] = useState(true);
  const [journeys, setJourneys] = useState<Journey[]>([]);
  const [journeyMessage, setJourneyMessage] = useState('');
  const [journeyLoading, setJourneyLoading] = useState(false);

  async function refreshStatus() {
    try { setStatus(await getJson<TransitStatus>('/api/transit/status')); }
    catch { setStatus({ city: 'Chennai', status: 'offline', data_type: 'unavailable', message: 'Could not reach the AccessGo API. Start the backend and try again.', source: 'AccessGo API', last_updated: null, counts: { stops: 0, routes: 0, trips: 0 }, live_vehicle_tracking: false }); }
  }
  useEffect(() => { void refreshStatus(); }, []);

  async function searchStops(event: FormEvent) {
    event.preventDefault();
    if (query.trim().length < 2) { setMessage('Enter at least two letters of a stop name.'); return; }
    setLoading(true); setMessage(''); setSelected(null); setDepartures([]);
    try {
      const data = await getJson<{ results: Stop[]; status: string; message?: string }>(`/api/transit/stops?q=${encodeURIComponent(query.trim())}`);
      setStops(data.results); if (!data.results.length) setMessage(data.message ?? 'No matching stops found in the installed schedule feed.');
    } catch (error) { setMessage(error instanceof Error ? error.message : 'Could not search stops.'); }
    finally { setLoading(false); }
  }
  async function chooseStop(stop: Stop) {
    setSelected(stop); setDepartures([]); setLoading(true); setMessage('');
    try {
      const data = await getJson<{ results: Departure[]; message?: string; status: string }>(`/api/transit/departures?stop_id=${encodeURIComponent(stop.stop_id)}`);
      setDepartures(data.results); setMessage(data.message ?? (data.results.length ? '' : 'No upcoming scheduled departures were found for this stop today.'));
    } catch (error) { setMessage(error instanceof Error ? error.message : 'Could not load departures.'); }
    finally { setLoading(false); }
  }
  async function findJourneyStops() {
    if (origin.trim().length < 2 || destination.trim().length < 2) {
      setJourneyMessage('Enter at least two letters for both stops.');
      return;
    }
    setMatchingStopsLoading(true);
    setJourneyMessage('Finding matching stops…');
    setJourneys([]);
    setOriginMatches([]);
    setDestinationMatches([]);
    setOriginStopId('');
    setDestinationStopId('');
    try {
      const [fromData, toData] = await Promise.all([
        getJson<{ results: Stop[] }>(`/api/transit/stops?q=${encodeURIComponent(origin.trim())}&limit=8`),
        getJson<{ results: Stop[] }>(`/api/transit/stops?q=${encodeURIComponent(destination.trim())}&limit=8`)
      ]);
      setOriginMatches(fromData.results);
      setDestinationMatches(toData.results);
      if (!fromData.results.length || !toData.results.length) {
        setJourneyMessage('No matching stops found for one or both locations. Try a more specific stop name.');
      } else {
        setJourneyMessage('Choose the exact origin and destination stops from the lists below.');
      }
    } catch (error) {
      setJourneyMessage(error instanceof Error ? error.message : 'Could not search for stops.');
    } finally {
      setMatchingStopsLoading(false);
    }
  }

  async function planJourney(event: FormEvent) {
    event.preventDefault();
    if (!originStopId || !destinationStopId) {
      setJourneyMessage('Search for stops and select an exact origin and destination first.');
      return;
    }
    if (originStopId === destinationStopId) {
      setJourneyMessage('Choose two different stops.');
      return;
    }
    setJourneyLoading(true);
    setJourneyMessage('Searching the installed timetable…');
    setJourneys([]);
    try {
      const qs = new URLSearchParams({
        origin_stop_id: originStopId,
        destination_stop_id: destinationStopId,
        max_transfers: fewerTransfers ? '0' : '1',
        limit: '5'
      });
      const data = await getJson<ApiJourneyResponse>(`/api/transit/journeys?${qs.toString()}`);
      const mapped: Journey[] = (data.results ?? []).map((item, index) => {
        const first = item.legs[0];
        const last = item.legs[item.legs.length - 1];
        return {
          id: `${first?.trip_id ?? 'journey'}-${index}`,
          transfer_count: item.transfers,
          origin_stop: first?.origin_stop_name ?? origin,
          destination_stop: last?.destination_stop_name ?? destination,
          departure_time: first?.scheduled_departure ?? '',
          arrival_time: last?.scheduled_arrival ?? '',
          duration_minutes: item.duration_minutes,
          legs: item.legs.map(leg => ({
            route_name: leg.route_name,
            route_type: leg.route_type,
            from_stop: leg.origin_stop_name,
            to_stop: leg.destination_stop_name,
            departure_time: leg.scheduled_departure,
            arrival_time: leg.scheduled_arrival
          })),
          accessibility: item.accessibility,
          data_type: item.data_type,
          live: item.live,
          accessibility_note: (item.warnings ?? []).join(' ')
        };
      });
      setJourneys(mapped);
      if (!mapped.length) {
        setJourneyMessage(data.message ?? 'No scheduled journey was found between these selected stops. Try another nearby stop.');
      } else {
        setJourneyMessage(`${mapped.length} scheduled option${mapped.length === 1 ? '' : 's'} found. Accessibility is not verified.`);
      }
    } catch (error) {
      setJourneyMessage(error instanceof Error ? error.message : 'Could not plan this journey.');
    } finally {
      setJourneyLoading(false);
    }
  }

  return (
    <section className="transit-panel" aria-labelledby="chennai-transit-heading">
      <div className="transit-panel-head">
        <span className="transit-icon"><BusFront size={21} /></span>
        <div><p className="eyebrow muted">CHENNAI TRANSIT DATA</p><h2 id="chennai-transit-heading">Accessible transit planner</h2><p className="transit-subtitle">Plan scheduled journeys from the installed Chennai GTFS feed, then inspect individual stops and departures.</p></div>
        <button type="button" className="transit-refresh" onClick={() => void refreshStatus()} aria-label="Refresh transit data status" title="Refresh status"><RefreshCw size={17} /></button>
      </div>

      <div className={`transit-status ${status?.status === 'scheduled_data_loaded' ? 'is-loaded' : 'is-warning'}`} role="status">
        {status?.status === 'scheduled_data_loaded' ? <Database size={17} /> : <AlertTriangle size={17} />}
        <div><strong>{status?.status === 'scheduled_data_loaded' ? 'Published schedule loaded' : status?.status === 'offline' ? 'Backend unavailable' : 'Schedule feed not configured'}</strong>
          <p>{status?.message ?? 'Checking transit data status…'}</p>
          {status?.status === 'scheduled_data_loaded' && <small>{status.counts.stops.toLocaleString()} stops · {status.counts.routes.toLocaleString()} routes · Local feed file updated {status.last_updated ?? 'unknown'}</small>}
        </div>
      </div>

      <div className="transit-journey-card">
        <div className="transit-subhead"><span className="transit-mini-icon"><ArrowRight size={18} /></span><div><h3>Plan a Chennai journey</h3><p>Find direct or one-transfer scheduled options in the installed feed.</p></div></div>
        <form onSubmit={planJourney} className="transit-journey-form">
          <label htmlFor="journey-origin">From area or stop name</label><input id="journey-origin" value={origin} onChange={e => { setOrigin(e.target.value); setOriginStopId(''); setOriginMatches([]); }} placeholder="e.g. Tambaram" minLength={2} />
          <label htmlFor="journey-destination">To area or stop name</label><input id="journey-destination" value={destination} onChange={e => { setDestination(e.target.value); setDestinationStopId(''); setDestinationMatches([]); }} placeholder="e.g. Guindy" minLength={2} />
          <button className="primary-button transit-plan-button" type="button" onClick={() => void findJourneyStops()} disabled={matchingStopsLoading}>
            <Search size={17} />{matchingStopsLoading ? 'Finding stops…' : 'Find matching stops'}
          </button>
          {originMatches.length > 0 && <><label htmlFor="journey-origin-select">Choose origin stop</label><select id="journey-origin-select" value={originStopId} onChange={e => setOriginStopId(e.target.value)}><option value="">Select an origin stop</option>{originMatches.map(stop => <option key={stop.stop_id} value={stop.stop_id}>{stop.name} ({stop.stop_id})</option>)}</select></>}
          {destinationMatches.length > 0 && <><label htmlFor="journey-destination-select">Choose destination stop</label><select id="journey-destination-select" value={destinationStopId} onChange={e => setDestinationStopId(e.target.value)}><option value="">Select a destination stop</option>{destinationMatches.map(stop => <option key={stop.stop_id} value={stop.stop_id}>{stop.name} ({stop.stop_id})</option>)}</select></>}
          <div className="transit-preference-grid">
            <label className="transit-check"><input type="checkbox" checked={wheelchair} onChange={e => setWheelchair(e.target.checked)} /><span><Accessibility size={17} /><b>Wheelchair needs</b><small>Show access unknown warnings</small></span></label>
            <label className="transit-check"><input type="checkbox" checked={fewerTransfers} onChange={e => setFewerTransfers(e.target.checked)} /><span><Footprints size={17} /><b>Fewer transfers</b><small>Prefer simpler journeys</small></span></label>
          </div>
          <button className="primary-button transit-plan-button" type="submit" disabled={journeyLoading || !originStopId || !destinationStopId}><Search size={17} />{journeyLoading ? 'Planning…' : 'Find scheduled journeys'}</button>
        </form>
        {journeyMessage && <p className="transit-message" role="status">{journeyMessage}</p>}
        {journeys.length > 0 && <div className="transit-journey-results" aria-label="Scheduled journey options">{journeys.map((journey, index) => <article className="transit-journey-result" key={journey.id}>
          <div className="journey-result-top"><span className="journey-option-label">OPTION {index + 1}</span><span className="journey-duration"><Clock3 size={15} /> {journey.duration_minutes} min</span></div>
          <div className="journey-time-line"><strong>{clock(journey.departure_time)}</strong><span className="journey-line"/><strong>{clock(journey.arrival_time)}</strong></div>
          <div className="journey-stops-line"><span>{journey.origin_stop}</span><span>{journey.destination_stop}</span></div>
          <div className="journey-result-tags"><span><Users size={14} /> {journey.transfer_count === 0 ? 'Direct' : `${journey.transfer_count} transfer`}</span><span><Database size={14} /> Scheduled · not live</span><span className="unknown-tag"><AlertTriangle size={14} /> Access unknown</span></div>
          <div className="journey-legs">{journey.legs.map((leg, i) => <div className="journey-leg" key={`${journey.id}-${i}`}><span className="journey-leg-icon">{Number(leg.route_type) === 3 ? <BusFront size={17} /> : <TrainFront size={17} />}</span><div><b>{leg.route_name} <small>{modeName(leg.route_type)}</small></b><p>{leg.from_stop} → {leg.to_stop}</p><small>{clock(leg.departure_time)} – {clock(leg.arrival_time)}</small></div></div>)}</div>
          <p className="journey-access-note"><AlertTriangle size={15} /> {journey.accessibility_note}</p>
        </article>)}</div>}
      </div>

      <div className="transit-subhead stops-subhead"><span className="transit-mini-icon"><Search size={18} /></span><div><h3>Stops & departures</h3><p>Search a stop to inspect published departure times.</p></div></div>
      <form className="transit-search" onSubmit={searchStops}><label htmlFor="transit-stop-search">Find a Chennai bus, metro or rail stop</label><div className="transit-search-row"><input id="transit-stop-search" value={query} onChange={e => setQuery(e.target.value)} placeholder="e.g. Central, Guindy, T. Nagar" minLength={2} /><button className="primary-button" type="submit" disabled={loading}><Search size={17} /> {loading ? 'Searching…' : 'Search stops'}</button></div></form>
      {stops.length > 0 && <div className="transit-stop-list" aria-label="Matching stops">{stops.map(stop => <button type="button" key={stop.stop_id} className={selected?.stop_id === stop.stop_id ? 'transit-stop selected' : 'transit-stop'} onClick={() => void chooseStop(stop)}><span><span className="transit-marker" aria-hidden="true">•</span>{stop.name}</span><small>Accessibility unknown</small></button>)}</div>}
      {selected && <div className="transit-departures"><h3><TrainFront size={18} /> Scheduled departures · {selected.name}</h3>{departures.length > 0 ? <div className="departure-list">{departures.map((d, i) => <div className="departure-row" key={`${d.trip_id}-${i}`}><span className="departure-mode">{Number(d.route_type) === 3 ? <BusFront size={16} /> : <TrainFront size={16} />} {d.route_name}</span><strong>{clock(d.scheduled_time)}</strong><span className="departure-countdown"><Clock3 size={14} /> {d.minutes_until === 0 ? 'Due now (scheduled)' : `In ${d.minutes_until} min`}</span><small>Scheduled · live status unavailable</small></div>)}</div> : null}</div>}
      {message && <p className="transit-message" role="status">{message}</p>}
      <p className="transit-footnote"><CheckCircle2 size={15} /> Published timetable data only. This feed does not confirm live vehicle locations, delays, cancellations, fares, walking links, lift status or accessible boarding. Always verify critical access details with the operator.</p>
    </section>
  );
}
