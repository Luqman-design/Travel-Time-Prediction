namespace TravelTime.PathFinding.Tests;

[Trait("Category", "Unit")]
public class CoordinateTests
{
    [Theory]
    [InlineData(-90, -180)]
    [InlineData(90, 180)]
    [InlineData(39.93, 116.40)]
    public void IsValid_ShouldReturnTrue_WhenCoordinatesAreWithinLimits(double latitude, double longitude)
    {
        // Arrange
        var coordinate = new Coordinate(latitude, longitude);

        // Act and assert
        Assert.True(coordinate.IsValid());
    }

    [Theory]
    [InlineData(-91, 0)]
    [InlineData(91, 0)]
    [InlineData(0, -181)]
    [InlineData(0, 181)]
    [InlineData(double.NaN, 0)]
    [InlineData(0, double.NaN)]
    [InlineData(double.PositiveInfinity, 0)]
    [InlineData(0, double.NegativeInfinity)]
    public void IsValid_ShouldReturnFalse_WhenCoordinatesAreOutsideLimitsOrNotFinite(double latitude, double longitude)
    {
        // Arrange
        var coordinate = new Coordinate(latitude, longitude);

        // Act and assert
        Assert.False(coordinate.IsValid());
    }
}
