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

## Deployment on the aSTEP server

The app runs at <https://cs-astep02.srv.aau.dk/travel-time-prediction-gr10/> and is linked
from the aSTEP hub at <https://cs-astep02.srv.aau.dk/webapp>. It follows the template in
[astep-aau/Web-App](https://github.com/astep-aau/Web-App/tree/main/templates/group-repo).

- `Dockerfile` (repo root) builds one image: the .NET API, which also serves the built
  frontend from `wwwroot`. It listens on port 3000.
- `.github/workflows/deploy.yml` builds and deploys the image on every push to `main` in the
  `astep-aau` copy of the repo. It does nothing in other copies.
- `k8s/app.yaml` runs it under the path `/travel-time-prediction-gr10`. The API reads the
  path from `BASE_PATH` and the shared database from the `POSTGRES_*` variables. Loading the
  road graph takes a few minutes, so the startup probe allows up to 15 minutes.

The ML service is not deployed yet, so the server uses the static travel-time estimate.

Test the image locally before pushing (here against the local aSTEP database container):

```bash
docker build -t travel-time-prediction-gr10 .
docker run --rm --network database_default -p 3001:3000 \
  -e BASE_PATH=/travel-time-prediction-gr10 -e ROUTING_FALLBACK_SPEED_KMH=36 \
  -e POSTGRES_HOST=database-db-1 -e POSTGRES_DB=data -e POSTGRES_USER=postgres -e POSTGRES_PASSWORD=postgres \
  travel-time-prediction-gr10
# then open http://localhost:3001/travel-time-prediction-gr10/
```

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

### Database integration tests

Normal test runs skip the PostgreSQL integration tests unless a connection is supplied:

```bash
dotnet test backend/TravelTime.PathFinding.Tests/TravelTime.PathFinding.Tests.csproj
```

To include the integration tests against an existing aSTEP PostGIS database:

```bash
export ROUTING_TEST_CONNECTION_STRING="$ROUTING_CONNECTION_STRING"
dotnet test backend/TravelTime.PathFinding.Tests/TravelTime.PathFinding.Tests.csproj
```

These tests require permission to create temporary tables. Fixtures use connection-local
temporary tables that disappear when the connection closes; the shared dataset is untouched.
They cover historical averages, dataset separation, invalid observations, fallback, directed
and parallel IDs, bad graph data, and the path from database rows through snapping to a route.

Connection pooling and resource disposal follow the [Npgsql usage guidance](https://www.npgsql.org/doc/basic-usage.html).
