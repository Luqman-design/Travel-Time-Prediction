using Npgsql;

namespace TravelTime.PathFinding.Tests;

[Trait("Category", "Unit")]
public class PostgresRoadGraphLoaderTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task LoadAsync_ShouldRejectInvalidFallbackSpeed(double speedKmh)
    {
        // Arrange
        await using var connection = new NpgsqlConnection();

        // Act and assert
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            PostgresRoadGraphLoader.LoadAsync(connection, speedKmh));
    }

    [Fact]
    public async Task LoadAsync_ShouldRejectNullConnection()
    {
        // Act and assert
        await Assert.ThrowsAsync<ArgumentNullException>(() => PostgresRoadGraphLoader.LoadAsync(null!, 36));
    }
}
