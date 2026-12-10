namespace TravelTime.PathFinding.Tests;

[Trait("Category", "Unit")]
public class RoutePlannerTests
{
    [Fact]
    public void ShortestPath_ShouldReturnNoSegments_WhenStartEqualsDestination()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddNode("A");

        // Act
        var route = RoutePlanner.ShortestPath(graph, "A", "A");

        // Assert
        Assert.NotNull(route);
        Assert.Empty(route.SegmentIds);
        Assert.Equal(0, route.TotalWeight);
    }

    [Fact]
    public void ShortestPath_ShouldReturnTheSegment_WhenOneSegmentConnectsStartAndDestination()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddNode("A");
        graph.AddNode("B");
        graph.AddSegment("s1", "A", "B", 5);

        // Act
        var route = RoutePlanner.ShortestPath(graph, "A", "B");

        // Assert
        Assert.NotNull(route);
        Assert.Equal(new[] { "s1" }, route.SegmentIds);
        Assert.Equal(5, route.TotalWeight);
    }

    [Fact]
    public void ShortestPath_ShouldChooseCheapestRoute_WhenTwoRoutesExist()
    {
        // Arrange
        var graph = new RoadGraph();

        // A-B-D takes 7 seconds; A-C-D takes 12 seconds.
        graph.AddSegment("s1", "A", "B", 5);
        graph.AddSegment("s2", "B", "D", 2);
        graph.AddSegment("s3", "A", "C", 3);
        graph.AddSegment("s4", "C", "D", 9);

        // Act
        var route = RoutePlanner.ShortestPath(graph, "A", "D");

        // Assert
        Assert.NotNull(route);
        Assert.Equal(new[] { "s1", "s2" }, route.SegmentIds);
        Assert.Equal(7, route.TotalWeight);
    }

    [Fact]
    public void ShortestPath_ShouldReturnNull_WhenNoRouteConnectsStartAndDestination()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddSegment("s1", "A", "B", 5);
        graph.AddSegment("s2", "C", "D", 2);

        // Act
        var route = RoutePlanner.ShortestPath(graph, "A", "D");

        // Assert
        Assert.Null(route);
    }

    [Fact]
    public void ShortestPath_ShouldReturnNull_WhenSegmentOnlyConnectsNodesInReverseDirection()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddSegment("s1", "A", "B", 5);

        // Act
        var route = RoutePlanner.ShortestPath(graph, "B", "A");

        // Assert
        Assert.Null(route);
    }

    [Fact]
    public void ShortestPath_ShouldThrowArgumentNullException_WhenGraphIsNull()
    {
        // Arrange
        RoadGraph? graph = null;

        // Act and assert
        Assert.Throws<ArgumentNullException>(() => RoutePlanner.ShortestPath(graph!, "A", "B"));
    }

    [Fact]
    public void ShortestPath_ShouldThrowArgumentException_WhenStartDoesNotExist()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddSegment("s1", "A", "B", 5);

        // Act and assert
        Assert.Throws<ArgumentException>(() => RoutePlanner.ShortestPath(graph, "unknown", "B"));
    }

    [Fact]
    public void ShortestPath_ShouldThrowArgumentException_WhenDestinationDoesNotExist()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddSegment("s1", "A", "B", 5);

        // Act and assert
        Assert.Throws<ArgumentException>(() => RoutePlanner.ShortestPath(graph, "A", "unknown"));
    }

    [Fact]
    public void ShortestPath_ShouldThrowArgumentException_WhenStartAndDestinationAreTheSameUnknownNode()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddSegment("s1", "A", "B", 5);

        // Act and assert
        Assert.Throws<ArgumentException>(() => RoutePlanner.ShortestPath(graph, "unknown", "unknown"));
    }

    [Fact]
    public void ShortestPath_ShouldReturnNull_WhenDestinationIsIsolated()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddSegment("s1", "A", "B", 5);
        graph.AddNode("C");

        // Act
        var route = RoutePlanner.ShortestPath(graph, "A", "C");

        // Assert
        Assert.Null(route);
    }

    [Fact]
    public void ShortestPath_ShouldChooseMultipleSegments_WhenFasterThanDirectSegment()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddSegment("s1", "A", "B", 5);
        graph.AddSegment("s2", "B", "D", 2);
        graph.AddSegment("s3", "A", "D", 10);

        // Act
        var route = RoutePlanner.ShortestPath(graph, "A", "D");

        // Assert
        Assert.NotNull(route);
        Assert.Equal(new[] { "s1", "s2" }, route.SegmentIds);
        Assert.Equal(7, route.TotalWeight);
    }

    [Fact]
    public void ShortestPath_ShouldReturnSegmentsInDrivingOrder_WhenAddedInReverseOrder()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddSegment("s3", "C", "D", 4);
        graph.AddSegment("s2", "B", "C", 3);
        graph.AddSegment("s1", "A", "B", 2);

        // Act
        var route = RoutePlanner.ShortestPath(graph, "A", "D");

        // Assert
        Assert.NotNull(route);
        Assert.Equal(new[] { "s1", "s2", "s3" }, route.SegmentIds);
        Assert.Equal(9, route.TotalWeight);
    }

    [Fact]
    public void ShortestPath_ShouldFindRoute_WhenGraphContainsCycle()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddSegment("s1", "A", "B", 2);
        graph.AddSegment("s2", "B", "A", 1);
        graph.AddSegment("s3", "B", "D", 3);

        // Act
        var route = RoutePlanner.ShortestPath(graph, "A", "D");

        // Assert
        Assert.NotNull(route);
        Assert.Equal(new[] { "s1", "s3" }, route.SegmentIds);
        Assert.Equal(5, route.TotalWeight);
    }

    [Fact]
    public void ShortestPath_ShouldChooseFasterSegment_WhenParallelSegmentsExist()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddSegment("s1", "A", "B", 9);
        graph.AddSegment("s2", "A", "B", 2);

        // Act
        var route = RoutePlanner.ShortestPath(graph, "A", "B");

        // Assert
        Assert.NotNull(route);
        Assert.Equal(new[] { "s2" }, route.SegmentIds);
        Assert.Equal(2, route.TotalWeight);
    }
}
