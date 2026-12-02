using Infrastructure.Caching;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace IntegrationTests.Caching;

public sealed class RedisConnectionTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    [Theory]
    [InlineData("", 1000, 1000)]
    [InlineData(",asyncTimeout=3000", 3000, 5000)]
    [InlineData(", SyncTimeout = 4000", 4000, 4000)]
    public async Task Connect_Should_WaitOneSecondForAnAnswer_UnlessTheConnectionStringSetsATimeout(
        string timeouts,
        int asyncTimeout,
        int syncTimeout)
    {
        // Arrange
        string redis = Factory.Services.GetRequiredService<IConfiguration>()["ConnectionStrings:Cache"]!;
        await using var connection = new RedisConnection(redis + timeouts);

        // Act
        IConnectionMultiplexer multiplexer = await connection.GetAsync();

        // Assert: asyncTimeout defaults to syncTimeout, which defaults to StackExchange.Redis's 5 s
        var options = ConfigurationOptions.Parse(multiplexer.Configuration);
        options.AsyncTimeout.ShouldBe(asyncTimeout);
        options.SyncTimeout.ShouldBe(syncTimeout);
    }
}
