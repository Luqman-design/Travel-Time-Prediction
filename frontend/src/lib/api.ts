// Alle kald til backenden samlet ét sted. Feltnavnene er snake_case, fordi backenden
// serialiserer JSON sådan (se Program.cs).

// Kan overskrives med VITE_API_URL i en .env-fil, fx når backenden kører på en server.
// The Docker image builds with VITE_API_URL='.', so calls go to ./snap and so on, relative to the page:
// on the aSTEP server that is /travel-time-prediction-gr10/snap.
export const API_URL: string = import.meta.env.VITE_API_URL ?? 'http://localhost:8000';

export type Coordinate = { lat: number; lon: number };
export type Place = { name: string; location: Coordinate };
export type Road = { id: string; name: string; points: Coordinate[] };
export type SnapResult = { road_id: string; road_name: string; point: Coordinate; distance_m: number };
export type RouteSegment = { segment_id: string; from_fraction: number; to_fraction: number };
// time_source: 'ml' when the ML service predicted the time (ml_model names the model),
// 'static' when the ML service was unavailable and the route planner's estimate is used.
export type TravelTimeResult = {
  travel_time_seconds: number;
  distance_km: number;
  route: Coordinate[];
  segments: RouteSegment[];
  time_source: 'ml' | 'static';
  ml_model: string | null;
};

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(`${API_URL}${path}`, init);
  if (!res.ok) throw new Error(`Fejl ${res.status}: ${await res.text()}`);
  return res.json();
}

export const getPlaces = () => request<Place[]>('/places');

export const getRoads = () => request<Road[]>('/roads');

export const snapToRoad = (at: Coordinate) => request<SnapResult>(`/snap?lat=${at.lat}&lon=${at.lon}`);

export const getTravelTime = (origin: Coordinate, destination: Coordinate, departureTime: string) =>
  request<TravelTimeResult>('/travel-time', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ origin, destination, departure_time: departureTime }),
  });
