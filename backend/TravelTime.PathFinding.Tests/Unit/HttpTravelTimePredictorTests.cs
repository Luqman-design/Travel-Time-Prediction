using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace TravelTime.PathFinding.Tests;

[Trait("Category", "Unit")]
public class HttpTravelTimePredictorTests
{
    static readonly RouteSegment[] Segments =
    [
        new("10", 0.5, 1.0),
        new("11", 0.0, 1.0),
    ];

    [Fact]
    public async Task PredictAsync_ShouldReturnPrediction_WhenServiceAnswers()
    {
        // Arrange
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK,
            """{"travel_time_seconds": 412.7, "segments": 2, "fallback_segments": 0, "model": "mlp"}"""));
        var predictor = CreatePredictor(handler);

        // Act
        var prediction = await predictor.PredictAsync(Segments, new DateTime(2026, 12, 1, 8, 30, 0));

        // Assert
        Assert.NotNull(prediction);
        Assert.Equal(412.7, prediction.TravelTimeSeconds, 6);
        Assert.Equal("mlp", prediction.Model);
    }

    [Fact]
    public async Task PredictAsync_ShouldSendSnakeCaseSegmentsAndDepartureTime()
    {
        // Arrange
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, """{"travel_time_seconds": 1, "model": "mlp"}"""));
        var predictor = CreatePredictor(handler);

        // Act
        await predictor.PredictAsync(Segments, new DateTime(2026, 12, 1, 8, 30, 0));

        // Assert
        Assert.Equal("http://ml.test/predict", handler.LastRequestUri?.ToString());
        using var body = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal("2026-12-01T08:30:00", body.RootElement.GetProperty("departure_time").GetString());
        var first = body.RootElement.GetProperty("segments")[0];
        Assert.Equal("10", first.GetProperty("segment_id").GetString());
        Assert.Equal(0.5, first.GetProperty("from_fraction").GetDouble());
        Assert.Equal(1.0, first.GetProperty("to_fraction").GetDouble());
    }

    [Fact]
    public async Task PredictAsync_ShouldReturnNull_WhenServiceIsUnreachable()
    {
        // Arrange
        var handler = new FakeHandler(_ => throw new HttpRequestException("Connection refused"));
        var predictor = CreatePredictor(handler);

        // Act
        var prediction = await predictor.PredictAsync(Segments, default);

        // Assert
        Assert.Null(prediction);
    }

    [Fact]
    public async Task PredictAsync_ShouldReturnNull_WhenServiceReturnsError()
    {
        // Arrange
        var handler = new FakeHandler(_ => Json(HttpStatusCode.UnprocessableEntity,
            """{"detail": "unknown segment_id in route"}"""));
        var predictor = CreatePredictor(handler);

        // Act
        var prediction = await predictor.PredictAsync(Segments, default);

        // Assert
        Assert.Null(prediction);
    }

    [Fact]
    public async Task PredictAsync_ShouldReturnNull_WhenServiceTimesOut()
    {
        // Arrange
        var handler = new FakeHandler(_ => throw new TaskCanceledException("timeout"));
        var predictor = CreatePredictor(handler);

        // Act
        var prediction = await predictor.PredictAsync(Segments, default);

        // Assert
        Assert.Null(prediction);
    }

    static HttpTravelTimePredictor CreatePredictor(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://ml.test/") },
            NullLogger<HttpTravelTimePredictor>.Instance);

    static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>Stands in for the network: records the request and returns a canned response.</summary>
    sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public Uri? LastRequestUri { get; private set; }
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            LastRequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return respond(request);
        }
    }
}
