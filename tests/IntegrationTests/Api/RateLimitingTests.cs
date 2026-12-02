using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;

namespace IntegrationTests.Api;

/// <summary>
/// Each test runs an instance of its own with low limits: the counters live in the memory of an instance, and the
/// shared one relaxes them for the rest of the suite.
/// </summary>
public sealed class RateLimitingTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    [Fact]
    public async Task AuthenticationLimit_Should_CountPerClientIp_EvenWhenTheRequestCarriesAnAccessToken()
    {
        // Arrange: three attempts per window, and a valid access token, which must not open a bucket of its own
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        await using WebApplicationFactory<Program> instance = Factory.WithWebHostBuilder(builder =>
            builder.UseSetting("RateLimiting:Authentication:PermitLimit", "3"));
        HttpClient client = instance.CreateClient();
        var wrongCredentials = new { email = UniqueEmail(), password = "WrongPassword1" };

        // Act
        HttpStatusCode[] anonymous =
        [
            await PostStatusAsync(client, "api/v1/users/login", wrongCredentials),
            await PostStatusAsync(client, "api/v1/users/login", wrongCredentials),
            await PostStatusAsync(client, "api/v1/users/login", wrongCredentials),
            await PostStatusAsync(client, "api/v1/users/login", wrongCredentials)
        ];

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        HttpStatusCode withAccessToken = await PostStatusAsync(client, "api/v1/users/login", wrongCredentials);

        // Assert
        anonymous.ShouldBe(
        [
            HttpStatusCode.Unauthorized,
            HttpStatusCode.Unauthorized,
            HttpStatusCode.Unauthorized,
            HttpStatusCode.TooManyRequests
        ]);
        withAccessToken.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Readiness_Should_BeRateLimited_WhileLivenessIsNot()
    {
        // Arrange: /health queries PostgreSQL, the outbox and Redis on every call; /health/live checks nothing
        await using WebApplicationFactory<Program> instance = Factory.WithWebHostBuilder(builder =>
            builder.UseSetting("RateLimiting:Global:PermitLimit", "2"));
        HttpClient client = instance.CreateClient();

        // Act
        HttpStatusCode[] readiness =
        [
            await GetStatusAsync(client, "health"),
            await GetStatusAsync(client, "health"),
            await GetStatusAsync(client, "health")
        ];

        HttpStatusCode[] liveness =
        [
            await GetStatusAsync(client, "health/live"),
            await GetStatusAsync(client, "health/live"),
            await GetStatusAsync(client, "health/live")
        ];

        // Assert
        readiness.ShouldBe([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests]);
        liveness.ShouldAllBe(status => status == HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("RateLimiting:Global:PermitLimit")]
    [InlineData("RateLimiting:Global:WindowInSeconds")]
    [InlineData("RateLimiting:Authentication:PermitLimit")]
    [InlineData("RateLimiting:Authentication:WindowInSeconds")]
    public async Task Startup_Should_Fail_WhenALimitIsBelowOne(string setting)
    {
        // Arrange: a limiter cannot be built with 0; that used to surface as a 500 on every request
        await using WebApplicationFactory<Program> instance = Factory.WithWebHostBuilder(builder =>
            builder.UseSetting(setting, "0"));

        // Act
        Exception exception = Should.Throw<Exception>(() => instance.CreateClient());

        // Assert: the message names the setting
        string[] path = setting.Split(':');
        OptionsValidationException validation = exception.GetBaseException().ShouldBeOfType<OptionsValidationException>();
        validation.Message.ShouldContain($"RateLimitingOptions.{path[1]}");
        validation.Message.ShouldContain(path[2]);
    }

    private static async Task<HttpStatusCode> PostStatusAsync(HttpClient client, string path, object body)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(path, body, TestContext.Current.CancellationToken);

        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> GetStatusAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        return response.StatusCode;
    }
}
