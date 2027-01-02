/** The server's JSON (docs/API.md). Times are Unix ms; nm, ft, kt, ft/min, degrees true. */

export type Shape =
  | 'jet'
  | 'heavy'
  | 'regional'
  | 'turboprop'
  | 'light'
  | 'helicopter'
  | 'glider'
  | 'balloon'
  | 'drone'
  | 'vehicle'
  | 'unknown';

export interface Aircraft {
  hex: string;
  callsign: string | null;
  registration: string | null;
  typeCode: string | null;
  shape: Shape;
  /** A closer silhouette for some types. It may be newer than the app. */
  outline?: string | null;
  lat: number;
  lon: number;
  track: number | null;
  altitude: number | null;
  onGround: boolean;
  speed: number | null;
  verticalRate: number | null;
  positionAt: number;
  /** Nobody has reported it since then: the server flew it on from there. Null for a report. */
  estimatedSince?: number | null;
  emergency: string | null;
  military: boolean;
}

export interface Feed {
  state: 'live' | 'slowed' | 'exhausted' | 'down';
  source: string;
  ageMs: number | null;
  remainingToday: number | null;
  limitToday: number | null;
}

export interface Sky {
  now: number;
  refreshAfterMs: number;
  feed: Feed;
  truncated: boolean;
  aircraft: Aircraft[];
}

export interface Airport {
  icao: string;
  iata: string | null;
  name: string;
  shortName: string;
  city: string | null;
  country: string | null;
  lat: number;
  lon: number;
  elevation: number | null;
}

export interface Airline {
  icao: string;
  iata: string | null;
  name: string;
  logoUrl: string | null;
}

export interface Flight {
  number: string | null;
  callsign: string;
  airline: Airline | null;
  origin: Airport | null;
  destination: Airport | null;
  routeConfidence: 'likely' | 'unconfirmed' | 'filed' | null;
}

export interface Airframe {
  typeCode: string | null;
  manufacturer: string | null;
  model: string | null;
  name: string | null;
  kind: string | null;
  registration: string | null;
  country: string | null;
}

/** `[lon, lat, altitude, at]` */
export type TrailPoint = [number, number, number | null, number];

export interface Stop {
  scheduled: number | null;
  estimated: number | null;
  actual: number | null;
}

export interface Plan {
  source: string;
  status: string | null;
  departure: Stop;
  arrival: Stop;
  filedRoute: string | null;
  filedAltitude: number | null;
}

/** How flights between these two airports usually get there. Not what this one has done or has filed. */
export interface Usual {
  flights: number;
  /** From the origin to the first point of the trail. */
  before: [number, number][];
  /** From the aircraft to the destination. */
  ahead: [number, number][];
}

/** Where airliners usually fly, as GeoJSON for the map. `strength` is how busy, from above 0 to 1. */
export type Corridors = GeoJSON.FeatureCollection<GeoJSON.MultiLineString, { strength: number }> & {
  truncated: boolean;
};

export interface Detail {
  now: number;
  refreshAfterMs: number;
  feed: Feed;
  aircraft: Aircraft;
  flight: Flight | null;
  airframe: Airframe | null;
  trail: TrailPoint[];
  /** Missing from a server older than 0.7. */
  usual?: Usual | null;
  /** From the aircraft to the destination along the corridors that other flights take. Missing from a server older than 0.9. */
  corridor?: [number, number][] | null;
  progress: {
    fraction: number;
    flownNm: number;
    remainingNm: number;
    etaMs: number | null;
  } | null;
  plan: Plan | null;
}

export interface Photo {
  imageUrl: string;
  width: number;
  height: number;
  author: string | null;
  license: string | null;
  licenseUrl: string | null;
  sourceUrl: string | null;
}

/** What this very aircraft is painted like, drawn from the side. */
export interface Livery {
  name: string | null;
  /** Not the airline's usual colors. */
  special: boolean;
  imageUrl: string;
  width: number;
  height: number;
  credit: string;
  sourceUrl: string;
}

export interface SearchResults {
  aircraft: { aircraft: Aircraft; title: string; subtitle: string | null }[];
  airports: Airport[];
}

export interface ServerInfo {
  name: string;
  version: string;
  auth: {
    mode: 'none' | 'oidc';
    issuer: string | null;
    clientId: string | null;
    scopes: string[];
  };
  map: { darkStyleUrl: string; lightStyleUrl: string };
  features: {
    photos: boolean;
    logos: boolean;
    flightPlans: boolean;
    /** Missing on a server from before it existed, and so is what the server remembers of the sky. */
    liveries?: boolean;
    /** Missing on a server from before it existed. */
    corridors?: boolean;
    /** Missing on a server from before it existed. */
    telemetry?: boolean;
  };
  attribution: { text: string; detail: string | null; url: string | null }[];
}
