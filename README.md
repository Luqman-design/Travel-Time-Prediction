# Travel-Time-Prediction
Travel time prediction on a route from point A to point B.

## Getting started

Install [Node.js](https://nodejs.org/), [.NET 10 SDK](https://dotnet.microsoft.com/download), and Python 3, then open this repository in VS Code and run:

**Terminal > Run Task... > Setup: install project dependencies**

The task installs the locked frontend packages with `npm ci`, restores the .NET packages, and creates `ml/.venv` with the Python dependencies.

## Run the application with Docker

With Docker Desktop running and the aSTEP database available, copy `.env.example` to
`.env` and set `PGPASSWORD` to the database password. The default database connection
targets `host.docker.internal:5432`; override `DB_HOST`, `DB_PORT`, `DB_NAME`, and
`DB_USER` in `.env` if needed.

From the repository root, build and start the frontend, API, and ML prediction service:

```bash
docker compose up --build
```

Open the frontend at <http://localhost:5173>. The API is available at
<http://localhost:8000>, and the ML service at <http://localhost:8001>. The API loads
the road graph at startup, so it will not become available until it can connect to the
aSTEP database. The aSTEP database itself is not part of this Compose project.

The ML service needs a trained model in `ml/models/` to return predictions; otherwise
the API uses its static travel-time estimate. To change the frontend's API address,
set `VITE_API_URL` in `.env` and rebuild the frontend with
`docker compose build frontend`.

## Route planning and the aSTEP database

`PostgresRoadGraphLoader` reads the aSTEP PostgreSQL/PostGIS database into a `RoadGraph`.
The aSTEP migrations and data import must already have run. This project does not create
or modify the shared dataset tables.

- `osm_nodes.osmid` becomes the node ID. Node coordinates are not needed by Dijkstra;
  segment geometry is loaded separately by `OsmRoadNetwork` for snapping and drawing.
- `osm_edges.fid` becomes the segment ID; `u` and `v` define its direction.
  Existing reverse and parallel edges retain their own IDs. No reverse edges are invented.
- `trajectories.road_points` is interpreted as arrays of
  `[segment ID, entry Unix timestamp, speed in m/s, duration in seconds]`.
  The duration is the fourth value, not the timestamp or speed.
- Only `traj_train_100` contributes observations. Smaller training datasets overlap it,
  and validation/test datasets must not influence the routing weights.
- A segment's historical weight is the arithmetic mean of its positive, finite durations.
  Missing, nonnumeric, zero and negative durations are ignored.
- Without usable history, the weight is `length / (fallbackSpeedKmh / 3.6)`.
  The caller must supply a fallback speed. It is an explicit modelling assumption,
  not an observed speed or an automatically selected speed limit.
- Missing endpoints and unusable fallback lengths fail the load.
  `RoadGraphLoadResult` reports how many segments use history and fallback.

The API loads the graph once at startup when the routing environment variables below are set.
It registers `IRoadNetwork` as a singleton that holds the graph, so requests reuse it
without another database load. Startup waits until loading
finishes, so concurrent requests cannot trigger duplicate loads. The database connection
and data source are disposed after loading; the graph remains in application memory.

Both settings are required. Missing or invalid settings, or a failed database load,
prevent startup. The API always uses the database road network.
The graph is loaded again after a backend restart, once per running backend process.
There is no automatic refresh: restart the backend when the underlying data or chosen
fallback speed changes, and avoid modifying a graph while requests use it.
Loading uses a read-only, repeatable-read transaction so nodes and segments come from one snapshot.

Supply a **Npgsql connection string**, not a Python/SQLAlchemy database URL. Keep credentials
in environment variables or your application's secret configuration, outside source control:

```bash
export ROUTING_CONNECTION_STRING='Host=localhost;Port=5432;Database=your_database;Username=your_user;Password=your_password'
export ROUTING_FALLBACK_SPEED_KMH='36' # Example assumption; agree on a suitable value for the project.
```

Start the API from the same terminal after setting these variables:

```bash
dotnet run --project backend/TravelTime.Api/TravelTime.Api.csproj
```

Endpoints receive the loaded network through dependency injection and must not call the
loader for every request. See [How the API snaps and routes](#how-the-api-snaps-and-routes).

For a separate console application, the equivalent manual loading code is:

```csharp
using System.Globalization;
using Npgsql;
using TravelTime.PathFinding;

var connectionString = Environment.GetEnvironmentVariable("ROUTING_CONNECTION_STRING")
    ?? throw new InvalidOperationException("Set ROUTING_CONNECTION_STRING.");
var fallbackSpeedKmh = double.Parse(
    Environment.GetEnvironmentVariable("ROUTING_FALLBACK_SPEED_KMH")
        ?? throw new InvalidOperationException("Set ROUTING_FALLBACK_SPEED_KMH."),
    CultureInfo.InvariantCulture);

await using var dataSource = NpgsqlDataSource.Create(connectionString);
RoadGraphLoadResult loaded;
await using (var connection = await dataSource.OpenConnectionAsync())
{
    loaded = await PostgresRoadGraphLoader.LoadAsync(connection, fallbackSpeedKmh);
}

var graph = loaded.Graph;
// Use graph with RoutePlanner.ShortestPath when the start and destination node IDs are known.
```

The loader is in the [routing library](backend/TravelTime.PathFinding/PostgresRoadGraphLoader.cs).
Geocoding and the ML handoff are separate integrations. The resulting weights
are static historical averages/fallback estimates, not departure-time-dependent predictions.

### How the API snaps and routes

With the routing variables set, the API also loads each segment's geometry and name from
`osm_edges` ([`OsmRoadNetwork`](backend/TravelTime.Api/OsmRoadNetwork.cs)) and uses the
real network for `/snap` and `/travel-time` through `IRoadNetwork`.
The API requires these settings and a working database connection to start.

Pins snap to a **segment**, not to a node. Travel time exists per segment
(intersection to intersection), and intersections can be hundreds of meters apart, so
snapping to the nearest node would move the pin and drop part of the trip.

1. `/snap` projects the clicked point onto the nearest segment geometry. A spatial grid
   limits the search to nearby segments. Points more than 1 km from every road return 404.
2. That gives the segment and `t`, how far along it the point lies (0 = start, 1 = end).
3. `/travel-time` adds the driven part of each end segment to Dijkstra between them,
   assuming constant speed along a single segment:

   ```text
   time = (1 - t_origin) * origin_segment.weight
        + ShortestPath(origin_segment.to, destination_segment.from)
        + t_destination * destination_segment.weight
   ```

4. A two-way road is two segments with the same geometry. Both directions are tried at
   each end (at most four combinations), and the fastest route wins.
5. When both points lie on the same segment and the destination is ahead of the origin,
   the route is just that part of the segment.

The returned route follows the segment geometry, and `distance_km` uses `osm_edges.length`.
`/roads` returns an empty list with the real network: ~311,000 segments are too many for the
browser, and the map tiles already show the roads.

Known limitations: the route itself is chosen with static weights (only its travel time uses the
departure time, through the ML service), unobserved segments
use the fallback speed, and on divided roads (two separate one-way carriageways) only the
nearest carriageway is tried, which can produce a detour.

### Segment sequence for ML

`POST /travel-time` also returns `segments` in driving order, for example:

```json
{
  "segments": [
    { "segment_id": "10", "from_fraction": 0.5, "to_fraction": 1.0 },
    { "segment_id": "11", "from_fraction": 0.0, "to_fraction": 1.0 },
    { "segment_id": "12", "from_fraction": 0.0, "to_fraction": 0.25 }
  ]
}
```

Each ID is the original `osm_edges.fid`, represented as a string. Fractions measure
position along the segment in its driving direction, from 0 to 1. The example drives
the last half of segment 10, all of segment 11, and the first quarter of segment 12.
Read `segment_id` in array order for the ML segment-ID sequence. Repeated visits to a
segment are preserved; zero-length traversals are omitted. No movement returns an empty list.

### ML travel-time prediction

Dijkstra chooses the route with the static weights above. `/travel-time` then sends that
route's `segments` and the request's `departure_time` to the Python ML service
(`ml/src/api.py`, `POST /predict`) and returns the model's prediction as `travel_time_seconds`.
The call is made by `HttpTravelTimePredictor` (`backend/TravelTime.Api/TravelTimePredictor.cs`).

The response says where the time came from:

| `time_source` | `ml_model` | meaning |
|---|---|---|
| `"ml"` | e.g. `"mlp"` | predicted by the trained model for this departure time |
| `"static"` | `null` | the ML service was unreachable, slow (5 s timeout) or returned an error; the route planner's static estimate is used, and the departure time has no effect |

The ML service is optional: the API starts and answers without it. Its address is
`ML_PREDICTION_URL` (default `http://localhost:8001`). To get ML predictions, train a model
first (see [ml/README.md](ml/README.md)), then run, in a separate terminal:

```bash
cd ml/src
source ../.venv/bin/activate
uvicorn api:app --port 8001
```

Both sides use `osm_edges.fid` as the segment ID, so the list is passed on unchanged.

## Tests

Run each group from the repository root. Docker Desktop (or Docker Engine with Compose v2)
must be running. No aSTEP database, `.env`, production models, credentials, local .NET/Python,
Node installation or separately installed browser is required for the Docker commands:

```bash
./scripts/test.sh unit
./scripts/test.sh integration
./scripts/test.sh e2e
```

The first run downloads/builds images and dependencies. Later runs reuse the build cache.
The PostGIS image uses `linux/amd64` (Docker Desktop emulates it on Apple Silicon).
Each invocation uses a unique Compose project, private network, no published host ports,
an ephemeral PostGIS database and a private model volume. Services pass readiness checks
before tests start. The runner removes its containers, network and model volume on exit,
including after a failing test. It never uses the production Compose stack or reads `.env`.
Startup/build failures return a nonzero exit code and `FAILED or NOT RUN`; missing Docker
returns `NOT RUN`, never a successful integration result.

### Unit tests

All existing unit test cases and assertions remain in the single xUnit v2/VSTest project,
under `backend/TravelTime.PathFinding.Tests/Unit`, tagged `Category=Unit`. This includes the
HTTP predictor tests with a simulated handler, and loader argument validation. With a local
.NET 10 SDK the equivalent command is:

```bash
dotnet test backend/TravelTime.PathFinding.Tests/TravelTime.PathFinding.Tests.csproj --filter Category=Unit
```

### Integration tests

`Integration/` is tagged `Category=Integration`. The five existing `[PostgresFact]` cases
retain their original assertions and connection-local temporary tables. New HTTP tests
exercise the unmodified ASP.NET Core API with a PostGIS-loaded graph and the real FastAPI
`POST /predict`, including invalid/missing snaps, disconnected points, partial segments,
ordered IDs, curved geometry, distance, departure-dependent predictions and HTTP 503 fallback.
The fallback API points to a separate controlled failure service; the successful prediction
path never replaces the Python predictor or model loader with a mock.

The common [synthetic fixture](tests/fixtures/network.json) defines a three-segment route,
a slower alternative and a disconnected road. Origin and destination are off-road near
the **middle** of their segments. Expected travel is 4 km with fractions `0.5→1, 0→1, 0→0.5`.
Static weights from training trajectories give `0.5*100 + 200 + 0.5*300 = 400 s`.
The deterministic `fixture-tree` predicts **480 s at 08:30** and **960 s at 17:30**.
It is a real small scikit-learn tree, generated without production data or random training,
using the existing `LATEST`, `network.npz`, `historical.npz`, `features.json` and `model.joblib`
formats in an isolated `TTP_MODEL_STORE`. Only fixture setup writes the test database.

For debugging an already-started isolated stack, the direct filter is:

```bash
dotnet test backend/TravelTime.PathFinding.Tests/TravelTime.PathFinding.Tests.csproj \
  --filter Category=Integration --logger 'console;verbosity=normal'
```

This direct command needs `ROUTING_TEST_CONNECTION_STRING` for the loader cases, and also
`ROUTING_TEST_API_URL`, `ROUTING_TEST_FALLBACK_API_URL`, `ROUTING_TEST_ML_URL` and
`ROUTING_TEST_FAILURE_URL` for the API cases. They must point to the synthetic test stack,
not the shared database. If settings are absent, xUnit explicitly reports skipped cases
with `INTEGRATION NOT RUN` and the missing variable names. **A skipped direct run is not
an integration pass.** Prefer `./scripts/test.sh integration`, which provisions everything
and fails if the test infrastructure is unavailable.

### End-to-end test

One Chromium Playwright test in [frontend/e2e](frontend/e2e/travel-time.spec.ts) opens the
real production-built frontend, places both pins with map clicks, verifies they move onto
the road, selects departure time and clicks **Udregn rejsetid**. It checks the real request,
ML result/source, visible distance/time and the drawn route geometry. It uses exactly the
same synthetic graph and model as the integration suite. Only external OpenStreetMap tile
requests are fulfilled with a local transparent image; the app's own API requests are not
intercepted. The test network has no internet access.

The Playwright package and browser image are pinned to the same version. Failure screenshots
and traces are written to `frontend/test-results/` (ignored by Git). To inspect a trace with
local Node dependencies installed, run `cd frontend && npx playwright show-trace <trace.zip>`.
For an already-running isolated stack, `npm ci && npm run test:e2e` in `frontend/` accepts
`E2E_BASE_URL` and `E2E_API_URL`; without both, it fails explicitly with `E2E NOT RUN`.

Connection pooling and resource disposal follow the [Npgsql usage guidance](https://www.npgsql.org/doc/basic-usage.html).
