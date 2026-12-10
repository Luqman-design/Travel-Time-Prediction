using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TravelTime.PathFinding.Tests;

// No WebApplicationFactory replacements: HTTP -> real API -> PostGIS-loaded graph -> Python.
[Trait("Category", "Integration")]
public sealed class ApiIntegrationTests : IDisposable
{
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly JsonDocument fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "network.json")));
    private JsonElement Data => fixture.RootElement;

    [ApiFact]
    public async Task Snap_ProjectsInteriorPointOntoExpectedSegment()
    {
        var point = Data.GetProperty("origin");
        using var response = await http.GetAsync(Url("ROUTING_TEST_API_URL",
            FormattableString.Invariant($"/snap?lat={point.GetProperty("lat").GetDouble()}&lon={point.GetProperty("lon").GetDouble()}")));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = await ReadJson(response);
        Assert.Equal("0", body.RootElement.GetProperty("road_id").GetString());
        Assert.Equal("Fixture Start", body.RootElement.GetProperty("road_name").GetString());
        AssertPoint(Data.GetProperty("snapped_origin"), body.RootElement.GetProperty("point"));
        Assert.InRange(body.RootElement.GetProperty("distance_m").GetDouble(), 111, 112);
    }

    [ApiTheory]
    [InlineData("91", "116.38")]
    [InlineData("-91", "116.38")]
    [InlineData("39.93", "181")]
    [InlineData("39.93", "-181")]
    [InlineData("not-a-number", "116.38")]
    public async Task Snap_RejectsInvalidCoordinates(string lat, string lon)
    {
        using var response = await http.GetAsync(Url("ROUTING_TEST_API_URL", $"/snap?lat={lat}&lon={lon}"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [ApiFact]
    public async Task Snap_Returns404WhenNoRoadIsNearby()
    {
        using var response = await http.GetAsync(Url("ROUTING_TEST_API_URL", "/snap?lat=39&lon=115"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [ApiFact]
    public async Task TravelTime_ReturnsOrderedPartialSegmentsCurvedGeometryAndDistance()
    {
        using var response = await TravelTime("ROUTING_TEST_API_URL", "2026-12-01T08:30:00");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = await ReadJson(response);
        AssertRoute(body.RootElement);
    }

    [ApiFact]
    public async Task TravelTime_Returns422ForValidSnappableButDisconnectedPoints()
    {
        // Confirm both endpoints really are valid /snap positions before testing routing.
        foreach (var name in new[] { "origin", "disconnected" })
        {
            var point = Data.GetProperty(name);
            using var snap = await http.GetAsync(Url("ROUTING_TEST_API_URL",
                FormattableString.Invariant($"/snap?lat={point.GetProperty("lat").GetDouble()}&lon={point.GetProperty("lon").GetDouble()}")));
            Assert.Equal(HttpStatusCode.OK, snap.StatusCode);
        }
        using var response = await http.PostAsJsonAsync(Url("ROUTING_TEST_API_URL", "/travel-time"), new
        {
            origin = Data.GetProperty("origin"), destination = Data.GetProperty("disconnected"),
            departure_time = "2026-12-01T08:30:00"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [ApiTheory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task TravelTime_UsesRealPythonModelRouteFractionsAndRequestedDeparture(int departureIndex)
    {
        var departure = Data.GetProperty("departures")[departureIndex];
        var time = departure.GetProperty("time").GetString()!;
        var expectedSeconds = departure.GetProperty("seconds").GetInt32();
        // An independent call to the actual Python /predict contract, using expected IDs
        // and fractions (not the API's response), anchors the end-to-end handoff.
        using var prediction = await http.PostAsJsonAsync(Url("ROUTING_TEST_ML_URL", "/predict"), new
        {
            segments = Data.GetProperty("segments"), departure_time = time
        });
        Assert.Equal(HttpStatusCode.OK, prediction.StatusCode);
        using var predictionBody = await ReadJson(prediction);
        Assert.Equal(expectedSeconds, predictionBody.RootElement.GetProperty("travel_time_seconds").GetDouble(), 6);
        Assert.Equal(3, predictionBody.RootElement.GetProperty("segments").GetInt32());
        Assert.Equal(0, predictionBody.RootElement.GetProperty("fallback_segments").GetInt32());
        Assert.Equal(time + "+08:00", predictionBody.RootElement.GetProperty("departure_beijing").GetString());
        Assert.Equal(Data.GetProperty("model").GetString(), predictionBody.RootElement.GetProperty("model").GetString());

        using var response = await TravelTime("ROUTING_TEST_API_URL", time);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = await ReadJson(response);
        AssertRoute(body.RootElement);
        Assert.Equal("ml", body.RootElement.GetProperty("time_source").GetString());
        Assert.Equal(Data.GetProperty("model").GetString(), body.RootElement.GetProperty("ml_model").GetString());
        Assert.Equal(expectedSeconds, body.RootElement.GetProperty("travel_time_seconds").GetInt32());
        Assert.NotEqual(Data.GetProperty("static_seconds").GetInt32(), expectedSeconds);
    }

    [ApiFact]
    public async Task TravelTime_FallsBackToSegmentWeightsOnControlledPrediction503()
    {
        using var failure = await http.PostAsJsonAsync(Url("ROUTING_TEST_FAILURE_URL", "/predict"), new { });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failure.StatusCode);
        using var response = await TravelTime("ROUTING_TEST_FALLBACK_API_URL", "2026-12-01T08:30:00");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = await ReadJson(response);
        AssertRoute(body.RootElement);
        Assert.Equal("static", body.RootElement.GetProperty("time_source").GetString());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("ml_model").ValueKind);
        // 0.5 * mean(90,110) + mean(190,210) + 0.5 * mean(290,310) = 400.
        Assert.Equal(Data.GetProperty("static_seconds").GetInt32(), body.RootElement.GetProperty("travel_time_seconds").GetInt32());
    }

    private Task<HttpResponseMessage> TravelTime(string service, string departure) =>
        http.PostAsJsonAsync(Url(service, "/travel-time"), new
        {
            origin = Data.GetProperty("origin"), destination = Data.GetProperty("destination"), departure_time = departure
        });

    private void AssertRoute(JsonElement actual)
    {
        var expectedSegments = Data.GetProperty("segments");
        var segments = actual.GetProperty("segments");
        Assert.Equal(expectedSegments.GetArrayLength(), segments.GetArrayLength());
        for (var i = 0; i < segments.GetArrayLength(); i++)
        {
            Assert.Equal(expectedSegments[i].GetProperty("segment_id").GetString(), segments[i].GetProperty("segment_id").GetString());
            foreach (var fraction in new[] { "from_fraction", "to_fraction" })
                Assert.Equal(expectedSegments[i].GetProperty(fraction).GetDouble(), segments[i].GetProperty(fraction).GetDouble(), 6);
        }
        var route = actual.GetProperty("route");
        var expectedRoute = Data.GetProperty("route");
        Assert.Equal(expectedRoute.GetArrayLength(), route.GetArrayLength());
        for (var i = 0; i < route.GetArrayLength(); i++)
            AssertPoint(expectedRoute[i], route[i]);
        Assert.Equal(Data.GetProperty("distance_km").GetDouble(), actual.GetProperty("distance_km").GetDouble(), 6);
    }

    private static void AssertPoint(JsonElement expected, JsonElement actual)
    {
        Assert.Equal(expected.GetProperty("lat").GetDouble(), actual.GetProperty("lat").GetDouble(), 6);
        Assert.Equal(expected.GetProperty("lon").GetDouble(), actual.GetProperty("lon").GetDouble(), 6);
    }

    private static string Url(string variable, string path) => Environment.GetEnvironmentVariable(variable)!.TrimEnd('/') + path;
    private static async Task<JsonDocument> ReadJson(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    public void Dispose()
    {
        http.Dispose();
        fixture.Dispose();
    }
}

internal static class ApiTestSettings
{
    internal static string? MissingReason()
    {
        var missing = new[] { "ROUTING_TEST_CONNECTION_STRING", "ROUTING_TEST_API_URL", "ROUTING_TEST_FALLBACK_API_URL",
            "ROUTING_TEST_ML_URL", "ROUTING_TEST_FAILURE_URL" }
            .Where(name => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))).ToArray();
        return missing.Length == 0 ? null
            : $"INTEGRATION NOT RUN: missing {string.Join(", ", missing)}. Run ./scripts/test.sh integration.";
    }
}

public sealed class ApiFactAttribute : FactAttribute
{
    public ApiFactAttribute() => Skip = ApiTestSettings.MissingReason();
}

public sealed class ApiTheoryAttribute : TheoryAttribute
{
    public ApiTheoryAttribute() => Skip = ApiTestSettings.MissingReason();
}
