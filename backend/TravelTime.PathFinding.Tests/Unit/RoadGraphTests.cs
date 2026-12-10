namespace TravelTime.PathFinding.Tests;

[Trait("Category", "Unit")]
public class RoadGraphTests
{
    [Fact]
    public void GetOutgoingSegments_ShouldReturnOnlySegmentsLeavingTheNode()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddSegment("s1", "A", "B", 5);
        graph.AddSegment("s2", "B", "A", 2);
        graph.AddSegment("s3", "A", "C", 3);

        // Act
        var segments = graph.GetOutgoingSegments("A");

        // Assert
        Assert.Equal(new[] { "s1", "s3" }, segments.Select(segment => segment.Id));
    }

    [Fact]
    public void GetOutgoingSegments_ShouldReturnEmpty_WhenNodeHasNoOutgoingSegments()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddSegment("s1", "A", "B", 5);

        // Act
        var segments = graph.GetOutgoingSegments("B");

        // Assert
        Assert.Empty(segments);
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void AddSegment_ShouldThrowArgumentOutOfRangeException_WhenWeightIsNotPositiveAndFinite(double weight)
    {
        // Arrange
        var graph = new RoadGraph();

        // Act and assert
        Assert.Throws<ArgumentOutOfRangeException>(() => graph.AddSegment("s1", "A", "B", weight));
        Assert.Empty(graph.Segments);
        Assert.False(graph.ContainsNode("A"));
        Assert.False(graph.ContainsNode("B"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void AddNode_ShouldThrowArgumentException_WhenIdIsMissing(string? id)
    {
        // Arrange
        var graph = new RoadGraph();

        // Act and assert
        Assert.ThrowsAny<ArgumentException>(() => graph.AddNode(id!));
    }

    [Theory]
    [InlineData(null, "A", "B")]
    [InlineData("", "A", "B")]
    [InlineData(" ", "A", "B")]
    [InlineData("s1", null, "B")]
    [InlineData("s1", "", "B")]
    [InlineData("s1", " ", "B")]
    [InlineData("s1", "A", null)]
    [InlineData("s1", "A", "")]
    [InlineData("s1", "A", " ")]
    public void AddSegment_ShouldThrowArgumentException_WhenAnIdIsMissing(string? id, string? from, string? to)
    {
        // Arrange
        var graph = new RoadGraph();

        // Act and assert
        Assert.ThrowsAny<ArgumentException>(() => graph.AddSegment(id!, from!, to!, 5));
        Assert.Empty(graph.Segments);
        Assert.False(graph.ContainsNode("A"));
        Assert.False(graph.ContainsNode("B"));
    }

    [Fact]
    public void AddSegment_ShouldThrowArgumentException_WhenSegmentIdAlreadyExists()
    {
        // Arrange
        var graph = new RoadGraph();
        graph.AddSegment("s1", "A", "B", 5);

        // Act and assert
        Assert.Throws<ArgumentException>(() => graph.AddSegment("s1", "C", "D", 2));
        Assert.Equal(new Segment("s1", "A", "B", 5), Assert.Single(graph.Segments));
        Assert.False(graph.ContainsNode("C"));
        Assert.False(graph.ContainsNode("D"));
    }

    [Fact]
    public void AddSegment_ShouldStoreSegmentAndRegisterBothNodes_WhenDataIsValid()
    {
        // Arrange
        var graph = new RoadGraph();

        // Act
        graph.AddSegment("s1", "A", "B", 2.5);

        // Assert
        Assert.Equal(new Segment("s1", "A", "B", 2.5), Assert.Single(graph.Segments));
        Assert.True(graph.ContainsNode("A"));
        Assert.True(graph.ContainsNode("B"));
        Assert.Equal(2, graph.NodeCount);
    }
}
