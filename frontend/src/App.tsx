
import { FormEvent, useEffect, useState } from 'react';
import {
  Accessibility,
  Accessibility as AccessibilityIcon,
  ArrowDownUp,
  ArrowRight,
  Bell,
  BusFront,
  Check,
  ChevronRight,
  Clock3,
  Headphones,
  LogIn,
  LogOut,
  MapPin,
  MessageSquare,
  Navigation,
  ShieldCheck,
  TrainFront,
  Volume2,
  Type,
  Ear,
  Eye,
  Brain,
  HeartHandshake,
  Footprints,
  BellRing,
  X,
} from 'lucide-react';
import { supabase, supabaseConfigured } from './lib/supabase';
import { api, RouteOption, Trip } from './lib/api';
import IndiaMap from './IndiaMap';
import TransitPanel from './components/TransitPanel';

type Session = { access_token: string; user: { email?: string } } | null;

type AccessibilityPreference = { id: string; label: string; description: string; category: string; routeRelevant?: boolean };

const ACCESSIBILITY_GROUPS: { title: string; icon: string; items: AccessibilityPreference[] }[] = [
  { title: 'Mobility and wheelchair access', icon: 'mobility', items: [
    { id: 'wheelchair', label: 'Wheelchair or scooter access', description: 'Prefer routes with confirmed wheelchair-compatible facilities.', category: 'mobility', routeRelevant: true },
    { id: 'stepFree', label: 'Avoid stairs; require step-free paths', description: 'Prioritise routes with verified step-free access.', category: 'mobility', routeRelevant: true },
    { id: 'shortWalk', label: 'Limit walking distance', description: 'Prefer routes with less walking when that data is available.', category: 'mobility', routeRelevant: true },
    { id: 'avoidSlopes', label: 'Avoid steep slopes and uneven surfaces', description: 'Use surface and gradient information when available.', category: 'mobility', routeRelevant: true },
    { id: 'restStops', label: 'Rest stops and accessible toilets', description: 'Prefer routes near mapped rest areas and accessible toilets.', category: 'mobility', routeRelevant: true },
  ]},
  { title: 'Vision and reading', icon: 'vision', items: [
    { id: 'voiceGuidance', label: 'Voice guidance', description: 'Read route instructions aloud using your browser speech engine.', category: 'vision' },
    { id: 'largeText', label: 'Large text', description: 'Increase the interface text size.', category: 'vision' },
    { id: 'highContrast', label: 'High contrast', description: 'Increase contrast for readability.', category: 'vision' },
  ]},
  { title: 'Hearing and alerts', icon: 'hearing', items: [
    { id: 'visualAlerts', label: 'Visual alerts instead of audio', description: 'Keep important notices visible on screen.', category: 'hearing' },
    { id: 'onScreenAnnouncements', label: 'On-screen announcements', description: 'Prefer text-based service and journey messages.', category: 'hearing' },
  ]},
  { title: 'Older adults, fatigue and balance', icon: 'elderly', items: [
    { id: 'slowPace', label: 'Slower walking pace', description: 'Allow extra time in future walking and transfer estimates.', category: 'elderly', routeRelevant: true },
    { id: 'fewerTransfers', label: 'Fewer transfers', description: 'Prefer fewer changes when transfer data is available.', category: 'elderly', routeRelevant: true },
    { id: 'benchesShelter', label: 'Benches and sheltered rest stops', description: 'Prefer routes with mapped seating and shelter.', category: 'elderly', routeRelevant: true },
  ]},
  { title: 'Cognitive and sensory preferences', icon: 'cognitive', items: [
    { id: 'simpleInstructions', label: 'Simple step-by-step instructions', description: 'Use short, clear language and predictable steps.', category: 'cognitive' },
    { id: 'reducedMotion', label: 'Reduced motion and visual clutter', description: 'Reduce animated transitions and movement.', category: 'cognitive' },
    { id: 'quietRoutes', label: 'Quieter routes where known', description: 'Use crowd information only when supplied by the route data.', category: 'cognitive', routeRelevant: true },
  ]},
  { title: 'Communication and assistance', icon: 'communication', items: [
    { id: 'speechTools', label: 'Speech-to-text and text-to-speech', description: 'Use available browser speech features; microphone access requires your permission.', category: 'communication' },
    { id: 'caregiver', label: 'Companion or caregiver assistance', description: 'Show a reminder to plan with a trusted companion when desired.', category: 'communication' },
  ]},
];

const DEFAULT_PREFERENCES: Record<string, boolean> = {
  wheelchair: true, stepFree: true, shortWalk: true, avoidSlopes: true, restStops: true,
  voiceGuidance: true, largeText: true, highContrast: true,
  visualAlerts: true, onScreenAnnouncements: true,
  slowPace: true, fewerTransfers: true, benchesShelter: true,
  simpleInstructions: true, reducedMotion: false, quietRoutes: false,
  speechTools: true, caregiver: true,
};

const PREFS_STORAGE_KEY = 'accessgo.accessibilityPreferences.v1';

export default function App() {
  const [session, setSession] = useState<Session>(null);
  const [authOpen, setAuthOpen] = useState(false);
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [authMode, setAuthMode] = useState<'signin' | 'signup'>('signin');
  const [origin, setOrigin] = useState('Anna Nagar, Chennai');
  const [destination, setDestination] = useState('Chennai Central');
  const [preferences, setPreferences] = useState<Record<string, boolean>>(() => {
    try { return { ...DEFAULT_PREFERENCES, ...JSON.parse(localStorage.getItem(PREFS_STORAGE_KEY) ?? '{}') }; }
    catch { return DEFAULT_PREFERENCES; }
  });
  const wheelchair = preferences.wheelchair || preferences.stepFree;
  const highContrast = preferences.highContrast;
  const [transportMode, setTransportMode] = useState('all');
  const [routes, setRoutes] = useState<RouteOption[]>([]);
  const [expandedRouteId, setExpandedRouteId] = useState<string | null>(null);
  const [trips, setTrips] = useState<Trip[]>(() => {
    try { return JSON.parse(localStorage.getItem('accessgo.savedTrips') ?? '[]') as Trip[]; }
    catch { return []; }
  });
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
  const [activeTab, setActiveTab] = useState<
    'journey' | 'saved' | 'accessibility'
  >('journey');

  useEffect(() => {
    if (!supabase) return;

    supabase.auth.getSession().then(({ data }) => {
      setSession(data.session as Session);
    });

    const { data: listener } = supabase.auth.onAuthStateChange(
      (_event, next) => setSession(next as Session)
    );

    return () => listener.subscription.unsubscribe();
  }, []);

  useEffect(() => {
    if (!session) return;
    api.trips()
      .then(({ trips: cloudTrips }) => setTrips(cloudTrips))
      .catch((e) => setNotice(e instanceof Error ? e.message : 'Could not load saved journeys.'));
  }, [session]);

  useEffect(() => {
    try { localStorage.setItem(PREFS_STORAGE_KEY, JSON.stringify(preferences)); }
    catch { setNotice('Could not save accessibility preferences in this browser.'); }
    document.documentElement.classList.toggle('accessgo-large-text', !!preferences.largeText);
    document.documentElement.classList.toggle('accessgo-reduced-motion', !!preferences.reducedMotion);
    return () => {
      document.documentElement.classList.remove('accessgo-large-text', 'accessgo-reduced-motion');
    };
  }, [preferences]);

  function togglePreference(id: string, value: boolean) {
    setPreferences((current) => ({ ...current, [id]: value }));
  }

  function startSpeechInput(target: 'origin' | 'destination') {
    type RecognitionResult = { results: ArrayLike<ArrayLike<{ transcript: string }>> };
    type Recognition = { lang: string; interimResults: boolean; onresult: ((event: RecognitionResult) => void) | null; onerror: (() => void) | null; onend: (() => void) | null; start: () => void };
    const speechWindow = window as Window & { SpeechRecognition?: new () => Recognition; webkitSpeechRecognition?: new () => Recognition };
    const RecognitionCtor = speechWindow.SpeechRecognition ?? speechWindow.webkitSpeechRecognition;
    if (!RecognitionCtor) {
      setNotice('Speech-to-text is not supported in this browser. You can type the place name instead.');
      return;
    }
    const recognition = new RecognitionCtor();
    recognition.lang = 'en-IN';
    recognition.interimResults = false;
    recognition.onresult = (event) => {
      const transcript = event.results[0]?.[0]?.transcript?.trim();
      if (transcript) {
        if (target === 'origin') setOrigin(transcript);
        else setDestination(transcript);
        setNotice(`Voice input added to ${target === 'origin' ? 'starting point' : 'destination'}.`);
      }
    };
    recognition.onerror = () => setNotice('Voice input could not be captured. Check microphone permission or type the place instead.');
    recognition.start();
    setNotice('Listening… say the place name. Your browser may ask for microphone permission.');
  }

  function speakRoute(route: RouteOption) {
    if (!('speechSynthesis' in window)) {
      setNotice('Voice guidance is not supported by this browser.');
      return;
    }
    window.speechSynthesis.cancel();
    const instructions = `AccessGo route. From ${origin} to ${destination}. Mode: ${route.mode}. Estimated duration ${route.duration_minutes} minutes. Distance ${route.distance_km} kilometres. Accessibility status: ${route.accessible === true ? 'marked accessible by available data; verify with the operator' : 'not verified; confirm accessibility before travelling'}.`;
    window.speechSynthesis.speak(new SpeechSynthesisUtterance(instructions));
    setNotice('Reading route details aloud.');
  }

  function rankRoutes(items: RouteOption[]) {
    // Only use known fields. Unknown accessibility is not treated as accessible.
    return [...items].sort((a, b) => {
      const score = (r: RouteOption) => {
        let value = 0;
        if ((preferences.wheelchair || preferences.stepFree) && r.accessible === true) value += 100;
        // Do not penalise unknown accessibility: only positively rank explicitly marked accessible routes.
        if (preferences.quietRoutes && String(r.crowd_level).toLowerCase() === 'low') value += 15;
        if (preferences.quietRoutes && String(r.crowd_level).toLowerCase() === 'high') value -= 15;
        // Walking, transfer count, surface, rest facilities are not exposed by the current API schema,
        // so they are not guessed or used in ranking.
        return value;
      };
      return score(b) - score(a);
    });
  }

  useEffect(() => {
    try { localStorage.setItem('accessgo.savedTrips', JSON.stringify(trips)); }
    catch { setNotice('Could not save journeys in this browser. Check browser storage settings.'); }
  }, [trips]);

  async function searchRoutes(e?: FormEvent) {
    e?.preventDefault();

    if (!origin.trim() || !destination.trim()) {
      setNotice('Enter both your starting point and destination.');
      return;
    }

    setBusy(true);
    setNotice('');

    try {
      const result = await api.routes(
        origin.trim(),
        destination.trim(),
        wheelchair,
        transportMode
      );
      setRoutes(rankRoutes(result.results));
      setExpandedRouteId(null);
      setNotice((result.message ?? 'Route results loaded.') + ' Ranking uses only fields currently supplied by the route data. Walking distance, transfers, slopes, rest stops and facilities are not verified unless explicitly provided.');
    } catch (e) {
      setNotice(e instanceof Error ? e.message : 'Could not search routes.');
    } finally {
      setBusy(false);
    }
  }

  async function saveRoute(route: RouteOption) {
    if (session) {
      try {
        const mode = route.mode.toLowerCase().includes('metro')
          ? 'metro'
          : route.mode.toLowerCase().includes('bus')
            ? 'bus'
            : route.mode.toLowerCase().includes('cab') || route.mode.toLowerCase().includes('taxi')
              ? 'cab'
              : route.mode.toLowerCase().includes('walk')
                ? 'walk'
                : 'mixed';
        const saved = await api.saveTrip({
          origin,
          destination,
          mode,
          accessibility_needs: Object.entries(preferences)
            .filter(([, enabled]) => enabled)
            .map(([id]) => id),
        });
        setTrips((old) => [saved.trip, ...old.filter((trip) => trip.id !== saved.trip.id)]);
        setNotice('Journey saved to your account.');
      } catch (e) {
        setNotice(e instanceof Error ? e.message : 'Could not save journey.');
      }
      return;
    }

    const saved: Trip = {
      id: typeof crypto !== 'undefined' && 'randomUUID' in crypto ? crypto.randomUUID() : `${Date.now()}-${Math.random().toString(36).slice(2)}`,
      origin,
      destination,
      mode: route.mode,
      accessibility_needs: Object.entries(preferences).filter(([, enabled]) => enabled).map(([id]) => id),
      created_at: new Date().toISOString(),
    };
    setTrips((old) => [saved, ...old]);
    setNotice('Journey saved on this device. Sign in to save journeys to your account.');
  }

  async function authenticate(e: FormEvent) {
    e.preventDefault();
    if (!supabase) {
      setNotice('Add Supabase URL and anon key to frontend/.env first.');
      return;
    }
    const action = authMode === 'signin'
      ? supabase.auth.signInWithPassword({ email, password })
      : supabase.auth.signUp({ email, password });
    const { error } = await action;
    if (error) {
      setNotice(error.message);
    } else {
      setNotice(authMode === 'signup'
        ? 'Account created. Check your email if confirmation is enabled.'
        : 'Signed in successfully.');
      setAuthOpen(false);
      setPassword('');
    }
  }

  async function resetPassword() {
    if (!supabase) {
      setNotice('Supabase is not configured.');
      return;
    }
    if (!email.trim()) {
      setNotice('Enter your email address first.');
      return;
    }
    const { error } = await supabase.auth.resetPasswordForEmail(email.trim(), {
      redirectTo: `${window.location.origin}/`,
    });
    setNotice(error ? error.message : 'Password reset email sent. Check your inbox.');
  }

  async function signOut() {
    const { error } = await supabase?.auth.signOut() ?? { error: null };
    setNotice(error ? error.message : 'Signed out. Your device-saved journeys remain available here.');
  }

  return (
    <div className={highContrast ? 'app high-contrast' : 'app'}>
      <a className="skip-link" href="#main">
        Skip to main content
      </a>

      <header className="topbar">
        <a className="brand" href="#" aria-label="AccessGo home">
          <span className="brand-mark">
            <Navigation size={22} />
          </span>
          <span>
            Access<span className="brand-accent">Go</span>
            <small>MOVE FREELY</small>
          </span>
        </a>

        <nav className="desktop-nav" aria-label="Main navigation">
          <button
            className={activeTab === 'journey' ? 'nav-item active' : 'nav-item'}
            onClick={() => setActiveTab('journey')}
          >
            Plan a journey
          </button>
          <button
            className={activeTab === 'saved' ? 'nav-item active' : 'nav-item'}
            onClick={() => setActiveTab('saved')}
          >
            Saved journeys
          </button>
          <button
            className={
              activeTab === 'accessibility' ? 'nav-item active' : 'nav-item'
            }
            onClick={() => setActiveTab('accessibility')}
          >
            Accessibility
          </button>
        </nav>

        <div className="header-actions">
          <button
            className="icon-button"
            aria-label="Notifications"
            onClick={() => setNotice('You are all caught up. Live alerts are not configured in this demo yet.')}
          >
            <Bell size={19} />
          </button>

          {session ? (
            <button className="account-button" onClick={signOut}>
              <LogOut size={16} /> Sign out
            </button>
          ) : (
            <button className="account-button" onClick={() => setAuthOpen(true)}>
              <LogIn size={16} /> Sign in
            </button>
          )}
        </div>
      </header>

      <main id="main" className="main-shell">
        <section className="hero">
          <div className="hero-copy">
            <div className="eyebrow">
              <span className="status-dot" /> ACCESSIBLE MOBILITY, REIMAGINED
            </div>
            <h1>
              Your journey.
              <br />
              <em>Your way.</em>
            </h1>
            <p>
              Plan a journey that puts your comfort, confidence, and
              independence first.
            </p>
            <div className="hero-points">
              <span><Check size={15} /> Access-first routes</span>
              <span><Check size={15} /> Clear journey steps</span>
            </div>
          </div>

          <div className="hero-art" aria-hidden="true">
            <div className="art-orbit orbit-one" />
            <div className="art-orbit orbit-two" />
            <div className="art-sun" />
            <div className="art-person">
              <div className="person-head" />
              <div className="person-body" />
              <div className="person-wheel" />
            </div>
            <div className="floating-card">
              <span className="mini-icon">
                <AccessibilityIcon size={18} />
              </span>
              <span>
                <b>Access comes first</b>
                <small>Designed around you</small>
              </span>
              <Check className="floating-check" size={18} />
            </div>
            <div className="art-leaf leaf-one" />
            <div className="art-leaf leaf-two" />
          </div>
        </section>

        <div className="content-grid">
          <section className="primary-column">
            {activeTab === 'journey' && (
              <>
                <div className="section-heading">
                  <div>
                    <span className="eyebrow muted">LET'S GET YOU THERE</span>
                    <h2>Plan your journey</h2>
                  </div>
                  <span className="round-icon"><MapPin size={20} /></span>
                </div>

                <form className="journey-card" onSubmit={searchRoutes}>
                  <div className="field-stack">
                    <label htmlFor="origin">Starting point</label>
                    <div className="input-wrap">
                      <span className="pin origin-pin" />
                      <input
                        id="origin"
                        value={origin}
                        onChange={(e) => setOrigin(e.target.value)}
                        placeholder="Where are you now?"
                        required
                      />
                      <button
                        type="button"
                        className="swap-button"
                        aria-label="Swap origin and destination"
                        onClick={() => {
                          setOrigin(destination);
                          setDestination(origin);
                        }}
                      >
                        <ArrowDownUp size={17} />
                      </button>
                    </div>
                  </div>

                  <div className="route-connector">
                    <span /><span /><span />
                  </div>

                  <div className="field-stack">
                    <label htmlFor="destination">Where to?</label>
                    <div className="input-wrap">
                      <span className="pin destination-pin" />
                      <input
                        id="destination"
                        value={destination}
                        onChange={(e) => setDestination(e.target.value)}
                        placeholder="Enter destination"
                        required
                      />
                    </div>
                  </div>

                  <div className="field-stack transport-field">
                    <label htmlFor="transport-mode">Transport modes</label>
                    <select id="transport-mode" value={transportMode} onChange={(e) => setTransportMode(e.target.value)}>
                      <option value="all">All available modes</option>
                      <option value="bus,metro,train">Bus, metro and train</option>
                      <option value="driving,taxi">Taxi / road estimate</option>
                      <option value="walking">Walking</option>
                      <option value="cycling">Cycling</option>
                    </select>
                    <small className="field-help">Live road estimates depend on provider coverage. Public transport results are labelled demo until operator feeds are connected.</small>
                  </div>

                  <div className="preferences">
                    <label className="toggle-row">
                      <span className="toggle-icon">
                        <AccessibilityIcon size={18} />
                      </span>
                      <span>
                        <b>Prioritise step-free access</b>
                        <small>Prefer wheelchair-friendly routes</small>
                      </span>
                      <input
                        type="checkbox"
                        checked={wheelchair}
                        onChange={(e) => { togglePreference('wheelchair', e.target.checked); togglePreference('stepFree', e.target.checked); }}
                        aria-label="Prioritise step-free access"
                      />
                    </label>
                  </div>

                  <button className="primary-button" type="submit" disabled={busy}>
                    {busy ? 'Finding routes…' : 'Find accessible routes'}
                    <ArrowRight size={18} />
                  </button>
                </form>

                <div className="trust-strip">
                  <ShieldCheck size={18} />
                  <span>
                    Accessibility details should always be verified with the
                    transport operator.
                  </span>
                </div>

                <section className="routes-section" aria-live="polite">
                  <div className="section-heading compact">
                    <div>
                      <span className="eyebrow muted">YOUR OPTIONS</span>
                      <h2>
                        {routes.length ? 'Suggested routes' : 'Ready when you are'}
                      </h2>
                    </div>
                    {routes.length > 0 && (
                      <span className="result-count">
                        {routes.length} options
                      </span>
                    )}
                  </div>

                  {!routes.length ? (
                    <div className="empty-state">
                      <div className="empty-illustration">
                        <Navigation size={27} />
                      </div>
                      <b>A more thoughtful way to travel</b>
                      <p>
                        Enter your destination to explore route options tailored
                        to your needs.
                      </p>
                    </div>
                  ) : (
                    <div className="route-list">
                      {routes.map((route) => (
                        <article className="route-card" key={route.id}>
                          <div className="route-icon">
                            {route.mode.toLowerCase().includes('metro') ? (
                              <TrainFront size={21} />
                            ) : route.mode.toLowerCase().includes('bus') ? (
                              <BusFront size={21} />
                            ) : (
                              <Navigation size={21} />
                            )}
                          </div>
                          <div className="route-info">
                            <div className="route-title-line">
                              <h3>{route.rank ? `${route.rank}. ` : ''}{route.title}</h3>
                              {route.accessible && (
                                <span className="access-badge">
                                  <AccessibilityIcon size={13} /> Step-free
                                </span>
                              )}
                            </div>
                            <p>{route.mode} · {route.distance_km} km</p>
                            <div className="route-meta">
                              <span>
                                <Clock3 size={14} />
                                {route.duration_minutes} min
                              </span>
                              <span className={'crowd ' + route.crowd_level}>
                                <i />
                                {route.crowd_level} crowd
                              </span>
                            </div>
                            <small className="demo-note">
                              {route.is_demo ? 'DEMO · not live transit data' : `ROAD ESTIMATE · ${route.data_source ?? 'provider data'} · accessibility not verified`}
                            </small>
                            {route.notes?.length > 0 && <ul className="route-notes">{route.notes.slice(0, 2).map((note, i) => <li key={i}>{note}</li>)}</ul>}
                          </div>
                          <button
                            className="save-button"
                            type="button"
                            onClick={() => setExpandedRouteId((current) => current === route.id ? null : route.id)}
                            aria-label={`${expandedRouteId === route.id ? 'Hide' : 'View'} details for ${route.title}`}
                            aria-expanded={expandedRouteId === route.id}
                            title={expandedRouteId === route.id ? 'Hide route details' : 'View route details'}
                          >
                            <ChevronRight size={19} style={{ transform: expandedRouteId === route.id ? 'rotate(90deg)' : 'rotate(0deg)', transition: 'transform 160ms ease' }} />
                          </button>
                          {expandedRouteId === route.id && (
                            <div className="route-expanded" style={{ flexBasis: '100%', width: '100%', marginTop: 12, padding: '14px 16px', borderTop: '1px solid #e2e8e4', background: '#f8fbf9', borderRadius: 12 }}>
                              <h4 style={{ margin: '0 0 8px' }}>Route details</h4>
                              <p style={{ margin: '4px 0' }}><strong>From:</strong> {origin}</p>
                              <p style={{ margin: '4px 0' }}><strong>To:</strong> {destination}</p>
                              <p style={{ margin: '4px 0' }}><strong>Mode:</strong> {route.mode}</p>
                              <p style={{ margin: '4px 0' }}><strong>Estimated travel time:</strong> {route.duration_minutes} minutes · {route.distance_km} km</p>
                              <p style={{ margin: '8px 0' }}><strong>Accessibility:</strong> {route.accessible === true ? 'Marked step-free by the available data; confirm with the operator.' : 'Not verified. Contact the operator before relying on this route for wheelchair access.'}</p>
                              {route.notes?.length > 0 && <ul style={{ margin: '8px 0', paddingLeft: 20 }}>{route.notes.map((note, i) => <li key={i}>{note}</li>)}</ul>}
                              <div style={{ display: 'flex', gap: 10, flexWrap: 'wrap', marginTop: 12 }}>
                                <button type="button" className="primary-button" onClick={() => saveRoute(route)}>Save this journey</button>
                                {preferences.voiceGuidance && <button type="button" className="secondary-button" onClick={() => speakRoute(route)}>Read route aloud <Volume2 size={16} /></button>}
                                <a className="secondary-button" href={`https://www.google.com/maps/dir/?api=1&origin=${encodeURIComponent(origin)}&destination=${encodeURIComponent(destination)}&travelmode=transit`} target="_blank" rel="noreferrer">Open directions ↗</a>
                              </div>
                            </div>
                          )}
                        </article>
                      ))}
                    </div>
                  )}
                </section>
                <TransitPanel />
                <IndiaMap />
              </>
            )}

            {activeTab === 'saved' && (
              <section>
                <div className="section-heading">
                  <div>
                    <span className="eyebrow muted">YOUR SHORTLIST</span>
                    <h2>Saved journeys</h2>
                  </div>
                </div>

                {trips.length === 0 ? (
                  <div className="empty-state">
                    <b>No saved journeys yet</b>
                    <p>Search for a route and save it for next time. Guest journeys stay on this device; sign in to sync journeys to your account.</p>
                  </div>
                ) : (
                  <div className="route-list">
                    {trips.map((trip) => (
                      <article className="route-card" key={trip.id}>
                        <div className="route-icon"><Navigation size={20} /></div>
                        <div className="route-info">
                          <h3>{trip.destination}</h3>
                          <p>{trip.origin} → {trip.destination}</p>
                          <small>
                            {trip.mode} · Saved{' '}
                            {new Date(trip.created_at).toLocaleDateString()}
                          </small>
                        </div>
                      </article>
                    ))}
                  </div>
                )}
              </section>
            )}

            {activeTab === 'accessibility' && (
              <section className="inclusive-profile">
                <div className="section-heading">
                  <div>
                    <span className="eyebrow muted">MAKE IT YOURS</span>
                    <h2>Inclusive accessibility profile</h2>
                    <p className="profile-intro">Choose any combination that helps you travel. Your preferences are saved only in this browser on this device; no sign-in is needed.</p>
                  </div>
                  <span className="round-icon"><Accessibility size={20} /></span>
                </div>
                <div className="profile-actions">
                  <button type="button" className="secondary-button" onClick={() => setPreferences(DEFAULT_PREFERENCES)}>Restore recommended defaults</button>
                  <button type="button" className="secondary-button" onClick={() => { setPreferences({}); setNotice('Accessibility preferences cleared.'); }}>Clear all</button>
                </div>
                {preferences.speechTools && <div className="profile-actions voice-input-actions">
                  <span className="voice-input-label">Voice input for places</span>
                  <button type="button" className="secondary-button" onClick={() => startSpeechInput('origin')}>Speak starting point <Volume2 size={16} /></button>
                  <button type="button" className="secondary-button" onClick={() => startSpeechInput('destination')}>Speak destination <Volume2 size={16} /></button>
                </div>}
                {ACCESSIBILITY_GROUPS.map((group) => (
                  <section className="profile-group" key={group.title} aria-label={group.title}>
                    <h3>{group.title}</h3>
                    <div className="profile-options">
                      {group.items.map((item) => (
                        <label className="profile-option" key={item.id}>
                          <input type="checkbox" checked={!!preferences[item.id]} onChange={(e) => togglePreference(item.id, e.target.checked)} />
                          <span className="profile-option-copy"><strong>{item.label}</strong><small>{item.description}</small></span>
                        </label>
                      ))}
                    </div>
                  </section>
                ))}
                <div className="profile-info" role="note">
                  <ShieldCheck size={19} />
                  <div><strong>Accessibility data transparency</strong><p>Routes with explicitly marked accessibility can be prioritised. Unknown information stays unknown. The current route API does not provide reliable walking distance, slope, surface, transfer count, benches, shelter or toilet data, so those preferences are saved but cannot yet reliably rank routes. Demo results are not confirmation of accessibility.</p></div>
                </div>
                <div className="profile-actions">
                  <button type="button" className="primary-button" onClick={() => { setActiveTab('journey'); setNotice('Your accessibility preferences are saved in this browser. Search again to apply compatible route ranking.'); }}>Save preferences and plan a journey <ArrowRight size={17} /></button>
                  {preferences.voiceGuidance && <button type="button" className="secondary-button" onClick={() => { if (!('speechSynthesis' in window)) { setNotice('Voice guidance is not supported by this browser.'); return; } window.speechSynthesis.speak(new SpeechSynthesisUtterance('AccessGo voice guidance is enabled. Your accessibility preferences are saved on this device.')); }}>Test voice guidance <Volume2 size={16} /></button>}
                </div>
              </section>
            )}

            {notice && (
              <div className="notice" role="status">
                <span>{notice}</span>
                <button aria-label="Dismiss message" onClick={() => setNotice('')}>
                  <X size={16} />
                </button>
              </div>
            )}
          </section>

          <aside className="side-column">
            <section className="access-card">
              <div className="access-card-top">
                <span className="access-symbol"><Accessibility size={23} /></span>
                <span className="pill">MADE FOR EVERYONE</span>
              </div>
              <h2>Travel should feel possible.</h2>
              <p>
                Small details can make a big difference. AccessGo puts your
                access needs at the heart of every journey.
              </p>
              <button
                className="text-link"
                onClick={() => setActiveTab('accessibility')}
              >
                Personalise your experience <ArrowRight size={16} />
              </button>
              <div className="access-illustration" aria-hidden="true">
                <div className="path-line" />
                <div className="illustration-person"><span /><i /><b /></div>
                <div className="illustration-star star-a">✳</div>
                <div className="illustration-star star-b">✦</div>
                <div className="illustration-blob" />
              </div>
            </section>

            <section className="quick-card">
              <div className="quick-heading">
                <span className="quick-icon"><Headphones size={18} /></span>
                <div>
                  <h3>Need a hand?</h3>
                  <p>We're here to help you move with confidence.</p>
                </div>
              </div>
              <button
                className="support-button"
                onClick={() =>
                  setNotice(
                    'Support contact and emergency service integrations need to be configured for your launch city.'
                  )
                }
              >
                <MessageSquare size={16} /> Accessibility support
                <ArrowRight size={16} />
              </button>
              <button
                className="support-button secondary"
                onClick={() =>
                  setNotice(
                    'Emergency assistance is a demo control. Configure a verified local emergency workflow before launch.'
                  )
                }
              >
                <ShieldCheck size={16} /> Emergency assistance
                <ArrowRight size={16} />
              </button>
            </section>

            <div className="privacy-note">
              <ShieldCheck size={17} />
              <span>
                <b>Your needs. Your control.</b>
                <small>
                  Route planning and accessibility tools work without sign-in. Guest journeys stay on this device; signed-in journeys sync to your account.
                </small>
              </span>
            </div>
          </aside>
        </div>

        <footer>
          <span>© 2026 AccessGo</span>
          <span>
            Designed for more accessible journeys{' '}
            <span className="footer-heart">♥</span>
          </span>
          <span className="demo-footer">Prototype · Demo route data</span>
        </footer>
      </main>

      {authOpen && (
        <div
          className="modal-backdrop"
          role="presentation"
          onMouseDown={(e) => {
            if (e.target === e.currentTarget) setAuthOpen(false);
          }}
        >
          <section className="auth-modal" role="dialog" aria-modal="true" aria-labelledby="auth-title">
            <button className="modal-close" onClick={() => setAuthOpen(false)} aria-label="Close">
              <X size={19} />
            </button>
            <span className="brand-mark modal-mark"><Navigation size={22} /></span>
            <h2 id="auth-title">{authMode === 'signin' ? 'Welcome back' : 'Create your account'}</h2>
            <p>Save your journeys and keep your preferences close.</p>
            <form onSubmit={authenticate}>
              <label htmlFor="email">Email address</label>
              <input id="email" type="email" autoComplete="email" required value={email} onChange={(e) => setEmail(e.target.value)} />
              <label htmlFor="password">Password</label>
              <input id="password" type="password" minLength={6} autoComplete={authMode === 'signin' ? 'current-password' : 'new-password'} required value={password} onChange={(e) => setPassword(e.target.value)} />
              <button className="primary-button" type="submit">{authMode === 'signin' ? 'Sign in' : 'Create account'} <ArrowRight size={17} /></button>
            </form>
            {authMode === 'signin' && (
              <button type="button" className="auth-switch" onClick={resetPassword}>Forgot password?</button>
            )}
            <button type="button" className="auth-switch" onClick={() => setAuthMode(authMode === 'signin' ? 'signup' : 'signin')}>
              {authMode === 'signin' ? 'New to AccessGo? Create an account' : 'Already have an account? Sign in'}
            </button>
            {!supabaseConfigured && (
              <small className="config-warning">Supabase env vars are missing. Configure frontend/.env to enable authentication.</small>
            )}
          </section>
        </div>
      )}
    </div>
  );
}
