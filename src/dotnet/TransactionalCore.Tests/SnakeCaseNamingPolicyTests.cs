using TransactionalCore.Infrastructure;
using Xunit;

namespace TransactionalCore.Tests;

public class SnakeCaseNamingPolicyTests
{
    [Theory]
    [InlineData("EventId", "event_id")]
    [InlineData("OccurredAtUtc", "occurred_at_utc")]
    [InlineData("SchemaVersion", "schema_version")]
    public void ConvertName_MatchesTheColumnNamingConventionExpectedByThePySparkIngestionJob(string input, string expected)
    {
        var sut = new SnakeCaseNamingPolicy();

        var result = sut.ConvertName(input);

        Assert.Equal(expected, result);
    }
}
