namespace TravelTime.PathFinding.Tests;

[Trait("Category", "Unit")]
public class OsmRoadNetworkTests
{
    [Fact]
    public void Snap_ShouldReturnPointOnSegment_WhenPositionIsBetweenNodes()
    {
        // Arrange
        var network = CreateNetwork(CreateSegment("s1", "A", "B", 10, 0, 0.01));

        // Act
        var snapped = network.Snap(new Coordinate(0.001, 0.005));

        // Assert
        Assert.NotNull(snapped);
        Assert.Equal("s1", snapped.RoadId);
        Assert.Equal(0, snapped.Point.Lat, 6);
        Assert.Equal(0.005, snapped.Point.Lon, 6);
        Assert.InRange(snapped.DistanceM, 111, 112);
    }

    [Fact]
    public void FindRoute_ShouldAddPartialEndSegmentsToDijkstraTravelTime()
    {
        // Arrange
        var network = CreateNetwork(
            CreateSegment("s1", "A", "B", 10, 0, 0.01),
            CreateSegment("s2", "B", "C", 20, 0.01, 0.02),
            CreateSegment("s3", "C", "D", 30, 0.02, 0.03));

        // Act
        var route = network.FindRoute(new Coordinate(0, 0.005), new Coordinate(0, 0.025), default);

        // Assert
        Assert.NotNull(route);
        // Half of s1, all of s2 and half of s3: 5 + 20 + 15 seconds.
        Assert.Equal(40, route.TravelTimeSeconds, 6);
        Assert.Equal(2, route.DistanceKm, 6);
        Assert.Equal(4, route.Points.Count);
        Assert.Equal(0.005, route.Points[0].Lon, 6);
        Assert.Equal(0.025, route.Points[^1].Lon, 6);
        Assert.Equal(new[] { "s1", "s2", "s3" }, route.Segments.Select(segment => segment.SegmentId));
        Assert.Equal(0.5, route.Segments[0].FromFraction, 6);
        Assert.Equal(1, route.Segments[0].ToFraction);
        Assert.Equal(new RouteSegment("s2", 0, 1), route.Segments[1]);
        Assert.Equal(0, route.Segments[2].FromFraction);
        Assert.Equal(0.5, route.Segments[2].ToFraction, 6);
    }

    [Fact]
    public void FindRoute_ShouldUseOnlyPartBetweenPoints_WhenOnSameSegmentInDrivingDirection()
    {
        // Arrange
        var network = CreateNetwork(CreateSegment("s1", "A", "B", 10, 0, 0.01));

        // Act
        var route = network.FindRoute(new Coordinate(0, 0.0025), new Coordinate(0, 0.0075), default);

        // Assert
        Assert.NotNull(route);
        Assert.Equal(5, route.TravelTimeSeconds, 6);
        Assert.Equal(0.5, route.DistanceKm, 6);
        Assert.Equal(0.0025, route.Points[0].Lon, 6);
        Assert.Equal(0.0075, route.Points[^1].Lon, 6);
        var segment = Assert.Single(route.Segments);
        Assert.Equal("s1", segment.SegmentId);
        Assert.Equal(0.25, segment.FromFraction, 6);
        Assert.Equal(0.75, segment.ToFraction, 6);
    }

    [Fact]
    public void FindRoute_ShouldReturnNull_WhenGoingBackwardsOnOneWaySegmentWithoutReturnPath()
    {
        // Arrange
        var network = CreateNetwork(CreateSegment("s1", "A", "B", 10, 0, 0.01));

        // Act
        var route = network.FindRoute(new Coordinate(0, 0.0075), new Coordinate(0, 0.0025), default);

        // Assert
        Assert.Null(route);
    }

    [Fact]
    public void FindRoute_ShouldUseReverseSegment_WhenRoadAllowsBothDirections()
    {
        // Arrange
        var network = CreateNetwork(
            CreateSegment("s1", "A", "B", 10, 0, 0.01),
            CreateSegment("s2", "B", "A", 12, 0.01, 0));

        // Act
        var route = network.FindRoute(new Coordinate(0, 0.0075), new Coordinate(0, 0.0025), default);

        // Assert
        Assert.NotNull(route);
        Assert.Equal(6, route.TravelTimeSeconds, 6);
        Assert.Equal(0.0075, route.Points[0].Lon, 6);
        Assert.Equal(0.0025, route.Points[^1].Lon, 6);
        Assert.Equal("s2", Assert.Single(route.Segments).SegmentId);
    }

    [Fact]
    public void FindRoute_ShouldOmitUnusedEndSegments_WhenPointsAreAtNodes()
    {
        // Arrange
        var network = CreateNetwork(
            CreateSegment("s1", "A", "B", 10, 0, 0.01),
            CreateSegment("s2", "B", "C", 20, 0.01, 0.02),
            CreateSegment("s3", "C", "D", 30, 0.02, 0.03));

        // Act
        var route = network.FindRoute(new Coordinate(0, 0.01), new Coordinate(0, 0.02), default);

        // Assert
        Assert.NotNull(route);
        Assert.Equal(new RouteSegment("s2", 0, 1), Assert.Single(route.Segments));
    }

    [Fact]
    public void FindRoute_ShouldReturnNoSegments_WhenStartEqualsDestination()
    {
        // Arrange
        var network = CreateNetwork(CreateSegment("s1", "A", "B", 10, 0, 0.01));
        var position = new Coordinate(0, 0.005);

        // Act
        var route = network.FindRoute(position, position, default);

        // Assert
        Assert.NotNull(route);
        Assert.Empty(route.Segments);
        Assert.Equal(0, route.TravelTimeSeconds);
    }

    [Fact]
    public void FindRoute_ShouldKeepRepeatedSegmentIds_WhenRouteLoopsBackToSameSegment()
    {
        // Arrange
        var network = CreateNetwork(
            CreateSegment("s1", "A", "B", 10, 0, 0.01),
            // Return from B to A via a detour north of s1.
            new OsmRoadNetwork.OsmSegment(new Segment("s2", "B", "A", 20), "Return road", 1000,
                [0, 0.02, 0.02, 0], [0.01, 0.01, 0, 0]));

        // Act
        var route = network.FindRoute(new Coordinate(0, 0.0075), new Coordinate(0, 0.0025), default);

        // Assert
        Assert.NotNull(route);
        Assert.Equal(new[] { "s1", "s2", "s1" }, route.Segments.Select(segment => segment.SegmentId));
        Assert.Equal(0.75, route.Segments[0].FromFraction, 6);
        Assert.Equal(1, route.Segments[0].ToFraction);
        Assert.Equal(new RouteSegment("s2", 0, 1), route.Segments[1]);
        Assert.Equal(0, route.Segments[2].FromFraction);
        Assert.Equal(0.25, route.Segments[2].ToFraction, 6);
    }

    [Fact]
    public void Snap_ShouldReturnNull_WhenNoRoadIsWithinOneKilometre()
    {
        // Arrange
        var network = CreateNetwork(CreateSegment("s1", "A", "B", 10, 0, 0.01));

        // Act
        var snapped = network.Snap(new Coordinate(0.01, 0.005));

        // Assert
        Assert.Null(snapped);
    }

    [Fact]
    public void FindRoute_ShouldReturnNull_WhenAnEndpointIsTooFarFromRoads()
    {
        // Arrange
        var network = CreateNetwork(CreateSegment("s1", "A", "B", 10, 0, 0.01));
        var onRoad = new Coordinate(0, 0.005);
        var farAway = new Coordinate(0.01, 0.005);

        // Act and assert
        Assert.Null(network.FindRoute(farAway, onRoad, default));
        Assert.Null(network.FindRoute(onRoad, farAway, default));
    }

    private static OsmRoadNetwork CreateNetwork(params OsmRoadNetwork.OsmSegment[] segments)
    {
        var graph = new RoadGraph();
        foreach (var segment in segments)
        {
            var edge = segment.GraphSegment;
            graph.AddSegment(edge.Id, edge.From, edge.To, edge.Weight);
        }

        return new OsmRoadNetwork(graph, segments);
    }

    // Test roads lie along the equator. Each segment has a stored length of 1 km.
    private static OsmRoadNetwork.OsmSegment CreateSegment(
        string id, string from, string to, double seconds, double fromLongitude, double toLongitude) =>
        new(new Segment(id, from, to, seconds), id, 1000, [0, 0], [fromLongitude, toLongitude]);
}
