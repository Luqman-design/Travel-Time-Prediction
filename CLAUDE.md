# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Student project (aSTEP): travel time prediction for Beijing, with possible route suggestions. The team often writes in Danish, and older frontend inline comments are Danish. Newer code, comments and docs are in English.

## Commands

Install everything (frontend `npm ci`, `dotnet restore`, Python venv in `ml/.venv`):
```bash
./scripts/setup-project.sh          # Windows: scripts/setup-project.ps1
```

Backend (.NET 10, solution at `backend/TravelTime.sln`):
```bash
dotnet run --project backend/TravelTime.Api           # serves http://localhost:8000; requires ROUTING_* settings and database
dotnet build backend/TravelTime.sln
dotnet test backend/TravelTime.sln
dotnet test backend/TravelTime.sln --filter "FullyQualifiedName~ShortestPath_ShouldReturnNoSegments_WhenStartEqualsGoal"
```
To run on the real Beijing network, set these in the same terminal first (see README.md). Loading takes a while; the API only starts listening once the graph is loaded:
```bash
export ROUTING_CONNECTION_STRING='Host=localhost;Port=5432;Database=...;Username=...;Password=...'
export ROUTING_FALLBACK_SPEED_KMH='36'
```
Database integration tests are skipped unless `ROUTING_TEST_CONNECTION_STRING` is set.

ML prediction service (optional; needs a trained model in `ml/models/`, see `ml/README.md`). Without it, `/travel-time` falls back to the static estimate:
```bash
cd ml/src && ../.venv/bin/uvicorn api:app --port 8001    # backend finds it via ML_PREDICTION_URL (default http://localhost:8001)
```

OpenAPI spec (Development only): `http://localhost:8000/openapi/v1.json`. Sample requests: `backend/TravelTime.Api/TravelTime.Api.http`.

Frontend (Svelte 5 + Vite, in `frontend/`):
```bash
npm --prefix frontend run dev       # http://localhost:5173
npm --prefix frontend run build
npm --prefix frontend run check     # svelte-check + tsc (type checking; there is no linter)
```

## Architecture

Request flow: the user clicks a Leaflet map (or picks a known place) to set origin pin A and destination pin B → each pin goes through `GET /snap?lat=&lon=`, which returns the nearest point on the road network plus the road name → the pin moves there and the road name fills the field → `POST /travel-time` with `{ origin: {lat, lon}, destination: {lat, lon}, departure_time }` → Dijkstra finds the route → the backend sends its `segments` plus `departure_time` to the Python ML service (`POST :8001/predict`) → response `{ travel_time_seconds, distance_km, route: [{lat, lon}], segments, time_source: "ml"|"static", ml_model }`, and the route is drawn on the map.

- **`backend/TravelTime.Api/Program.cs`**: an ASP.NET Core minimal API using top-level statements. It contains the endpoints (`/places`, `/roads`, `/snap`, `/travel-time`), the API contract records and a static `KnownPlaces` class for the dropdown choices. Startup requires both `ROUTING_*` variables, loads `RoadGraph` via `PostgresRoadGraphLoader` and then registers `OsmRoadNetwork` as the `IRoadNetwork` singleton. Missing settings or a failed database load prevent startup.
- **`backend/TravelTime.Api/TravelTimePredictor.cs`**: `ITravelTimePredictor` / `HttpTravelTimePredictor`, the typed `HttpClient` that calls the ML service (5 s timeout). Returns null on any failure, and `/travel-time` then keeps the static Dijkstra time (`time_source: "static"`).
- **`backend/TravelTime.Api/IRoadNetwork.cs`**: what endpoints need: `Roads`, `Snap` (null when no road is near) and `FindRoute` (returns route points, distance and travel time; null when no route).
- **`backend/TravelTime.Api/OsmRoadNetwork.cs`**: the real network. Loads geometry and names from `osm_edges`, snaps to the nearest **segment** (spatial grid, 1 km limit) and routes as partial origin segment + `RoutePlanner.ShortestPath` + partial destination segment, trying both directions of two-way roads. `Roads` is empty (too large for the browser). Routing uses the static segment weights (README.md explains the formula); the departure time only affects the ML prediction of the chosen route.
  - JSON is configured as `snake_case`, so C# `TravelTimeSeconds` becomes `travel_time_seconds`. The frontend depends on these names, so keep them in sync.
  - `UseUrls` (port from `PORT`, default 8000) overrides the ports in `launchSettings.json`. The frontend defaults to `http://localhost:8000` (override with `VITE_API_URL`), and CORS allows any origin.
  - Deployment (see README.md): the root `Dockerfile` builds one image where the API also serves the built frontend from `wwwroot`. On the server, `BASE_PATH` (`UsePathBase`) and the `POSTGRES_*` variables are set by `k8s/app.yaml`; without `ROUTING_CONNECTION_STRING` the API builds its connection string from `POSTGRES_*`. The frontend uses `base: './'` and is built with `VITE_API_URL=.`, so all paths stay relative.
- **`frontend/src/lib/api.ts`**: all backend calls and the TypeScript versions of the contract types. **`lib/RouteMap.svelte`** wraps Leaflet. It only displays what it receives as props and reports clicks and drags back. `App.svelte` owns the pin state and does the snapping.
  - EF Core is referenced by the API but not used. Npgsql is used for loading the network.
- **`backend/TravelTime.PathFinding`**: the routing class library (written by a teammate in this group), referenced by the API. `RoadGraph` holds node IDs and one-way `Segment`s (weight = travel time in seconds); `RoutePlanner.ShortestPath` is Dijkstra over node ids and returns segment ids plus total weight; `PostgresRoadGraphLoader` builds the graph from the aSTEP database (`osm_nodes`, `osm_edges`, historical durations from `trajectories` dataset `traj_train_100`, fallback speed otherwise). Segment geometry and snapping are handled by `OsmRoadNetwork` in the API.
- **`backend/TravelTime.PathFinding.Tests`**: xUnit tests. Test names follow `Method_ShouldX_WhenY`, and tests use Arrange/Act/Assert sections.
- **`ml/`**: the Python side (teammate's work; pandas, numpy, scikit-learn). `src/train.py` trains and writes a model set to the git-ignored `ml/models/<run>/` (`models/LATEST` names the one to use); `src/predict.py` loads it; `src/api.py` is the FastAPI service the backend calls. See `ml/README.md`.
- `docker-compose.yml` runs the frontend, API and ML service locally. The aSTEP PostGIS database is run separately (outside this repo).

## Conventions

- Public types in `TravelTime.PathFinding` carry English XML doc comments (`/// <summary>`). Keep adding these for new public APIs there.
- Frontend components use Svelte 5 runes (`$state`, `$props`, `$effect`) and `<script lang="ts">`.
