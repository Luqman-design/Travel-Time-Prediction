using System.Globalization;
using System.Text.Json;
using Npgsql;
using TravelTime.PathFinding;

var builder = WebApplication.CreateBuilder(args);

// Locally the API listens on port 8000. On the aSTEP server, k8s/app.yaml sets PORT=3000.
var port = builder.Configuration["PORT"] ?? "8000";
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

// On the aSTEP server the app is served under a path, such as /travel-time-prediction-gr10.
// Empty locally, so the API stays at http://localhost:8000/.
var basePath = (builder.Configuration["BASE_PATH"] ?? "").TrimEnd('/');

builder.Services.AddOpenApi();

// Match the JSON field names expected by the frontend.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);

builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

// The aSTEP server gives the shared database as POSTGRES_HOST, POSTGRES_PORT and so on.
// Locally, ROUTING_CONNECTION_STRING is used instead.
var routingConnectionString = builder.Configuration["ROUTING_CONNECTION_STRING"];
if (string.IsNullOrWhiteSpace(routingConnectionString) && !string.IsNullOrWhiteSpace(builder.Configuration["POSTGRES_HOST"]))
{
    routingConnectionString = new NpgsqlConnectionStringBuilder
    {
        Host = builder.Configuration["POSTGRES_HOST"],
        Port = int.TryParse(builder.Configuration["POSTGRES_PORT"], out var postgresPort) ? postgresPort : 5432,
        Database = builder.Configuration["POSTGRES_DB"],
        Username = builder.Configuration["POSTGRES_USER"],
        Password = builder.Configuration["POSTGRES_PASSWORD"],
    }.ConnectionString;
}

var routingFallbackSpeed = builder.Configuration["ROUTING_FALLBACK_SPEED_KMH"];

if (string.IsNullOrWhiteSpace(routingConnectionString))
    throw new InvalidOperationException("Set ROUTING_CONNECTION_STRING (or the POSTGRES_* variables) to connect to the road network database.");

if (!double.TryParse(routingFallbackSpeed, NumberStyles.Float, CultureInfo.InvariantCulture, out var fallbackSpeedKmh)
    || !double.IsFinite(fallbackSpeedKmh) || fallbackSpeedKmh <= 0)
    throw new InvalidOperationException("Set ROUTING_FALLBACK_SPEED_KMH to a finite number greater than zero.");

// The Python ML service that predicts travel time from the route's segments (ml/src/api.py).
// Optional: when it is not running, /travel-time falls back to the static estimate.
var mlPredictionUrl = builder.Configuration["ML_PREDICTION_URL"] ?? "http://localhost:8001";
if (!Uri.TryCreate(mlPredictionUrl.TrimEnd('/') + "/", UriKind.Absolute, out var mlBaseAddress))
    throw new InvalidOperationException("ML_PREDICTION_URL must be an absolute URL, such as http://localhost:8001.");

builder.Services.AddHttpClient<ITravelTimePredictor, HttpTravelTimePredictor>(client =>
{
    client.BaseAddress = mlBaseAddress;
    // Keep the page responsive: a slow ML service should not hold up the answer for long.
    client.Timeout = TimeSpan.FromSeconds(5);
});

RoadGraphLoadResult loadedRoadGraph;
await using (var dataSource = NpgsqlDataSource.Create(routingConnectionString))
await using (var connection = await dataSource.OpenConnectionAsync())
{
    loadedRoadGraph = await PostgresRoadGraphLoader.LoadAsync(connection, fallbackSpeedKmh);

    // Segment geometry and names, so pins snap to real roads and routes follow their curves.
    builder.Services.AddSingleton<IRoadNetwork>(await OsmRoadNetwork.LoadAsync(connection, loadedRoadGraph.Graph));
}

var app = builder.Build();

app.Logger.LogInformation(
    "Road graph loaded once: {Nodes} nodes, {Segments} segments ({Historical} historical, {Fallback} fallback).",
    loadedRoadGraph.Graph.NodeCount, loadedRoadGraph.Graph.Segments.Count,
    loadedRoadGraph.HistoricalSegments, loadedRoadGraph.FallbackSegments);

if (basePath != "")
{
    // The server passes /<name>/... on unchanged. Send /<name> to /<name>/ so the page's
    // relative links resolve under the path, then strip the path before routing.
    app.Use(async (context, next) =>
    {
        if (context.Request.Path.Equals(basePath, StringComparison.OrdinalIgnoreCase))
        {
            context.Response.Redirect(basePath + "/" + context.Request.QueryString);
            return;
        }
        await next();
    });
    app.UsePathBase(basePath);
}
// UseRouting must come after UsePathBase, so endpoints match the path without the prefix.
app.UseRouting();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors();

// In the Docker image the built frontend lies in wwwroot (see the Dockerfile in the repo root).
// Locally there is no wwwroot, and the frontend runs on its own with npm run dev.
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", () => new { Status = "ok" });

app.MapGet("/places", () => KnownPlaces.All);

app.MapGet("/roads", (IRoadNetwork network) => network.Roads);

app.MapGet("/snap", IResult (double lat, double lon, IRoadNetwork network) =>
{
    var position = new Coordinate(lat, lon);
    if (!position.IsValid())
        return TypedResults.BadRequest(new { Error = "Latitude must be between -90 and 90, and longitude between -180 and 180." });

    return network.Snap(position) is { } snapped
        ? TypedResults.Ok(snapped)
        : TypedResults.NotFound(new { Error = "No road within 1 km of this point." });
})
.Produces<SnapResult>()
.Produces(StatusCodes.Status400BadRequest)
.Produces(StatusCodes.Status404NotFound);

app.MapPost("/travel-time", async Task<IResult> (TravelRequest request, IRoadNetwork network,
    ITravelTimePredictor predictor, CancellationToken cancellationToken) =>
{
    if (request.Origin is null || request.Destination is null)
        return TypedResults.BadRequest(new { Error = "origin og destination skal angives som { lat, lon }" });

    if (!request.Origin.IsValid() || !request.Destination.IsValid())
        return TypedResults.BadRequest(new { Error = "Latitude must be between -90 and 90, and longitude between -180 and 180." });

    var estimate = network.FindRoute(request.Origin, request.Destination, request.DepartureTime);
    if (estimate is null)
        return TypedResults.UnprocessableEntity(new { Error = "No route found between these two points." });

    // Dijkstra chose the route using the static weights; the ML model then predicts how long
    // that route takes at the requested departure time. Without a prediction, keep the static time.
    var prediction = estimate.Segments.Count > 0
        ? await predictor.PredictAsync(estimate.Segments, request.DepartureTime, cancellationToken)
        : null;

    return TypedResults.Ok(new TravelResponse(
        TravelTimeSeconds: (int)Math.Round(prediction?.TravelTimeSeconds ?? estimate.TravelTimeSeconds),
        DistanceKm: Math.Round(estimate.DistanceKm, 2),
        Route: estimate.Points,
        Segments: estimate.Segments,
        TimeSource: prediction is null ? "static" : "ml",
        MlModel: prediction?.Model));
})
.Produces<TravelResponse>()
.Produces(StatusCodes.Status400BadRequest)
.Produces(StatusCodes.Status422UnprocessableEntity);

app.Run();

sealed record TravelRequest(Coordinate Origin, Coordinate Destination, DateTime DepartureTime);
// TimeSource is "ml" when the ML service predicted TravelTimeSeconds (MlModel names the model),
// or "static" when it is the route planner's own estimate (MlModel is null).
sealed record TravelResponse(int TravelTimeSeconds, double DistanceKm, List<Coordinate> Route,
    IReadOnlyList<RouteSegment> Segments, string TimeSource, string? MlModel);
sealed record Coordinate(double Lat, double Lon)
{
    public bool IsValid() => Lat is >= -90 and <= 90 && Lon is >= -180 and <= 180;
}
sealed record Place(string Name, Coordinate Location);

static class KnownPlaces
{
    public static readonly List<Place> All =
    [
        new("Tiananmen Square", new(39.9055, 116.3976)),
        new("Peking University", new(39.9869, 116.3059)),
        new("Tsinghua University", new(39.9997, 116.3264)),
        new("Olympic Park", new(39.9929, 116.3965)),
        new("Sanlitun", new(39.9334, 116.4547)),
        new("Beijing West Railway Station", new(39.8949, 116.3220)),
        new("Beijing Capital Airport", new(40.0799, 116.6031)),
    ];
}
