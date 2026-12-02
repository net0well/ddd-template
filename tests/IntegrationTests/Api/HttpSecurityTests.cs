using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IntegrationTests.Api;

public sealed class HttpSecurityTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    private const int MaxRequestBodySize = 1_048_576;

    [Fact]
    public async Task SecurityHeaders_Should_BeSent_OnErrorResponsesToo()
    {
        // Arrange: malformed JSON is answered by the exception handler, which clears the response first
        using var malformedJson = new StringContent("{ not json", Encoding.UTF8, "application/json");

        // Act
        HttpResponseMessage response = await HttpClient.PostAsync("api/v1/users/login", malformedJson, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        Header(response, "X-Content-Type-Options").ShouldBe("nosniff");
        Header(response, "X-Frame-Options").ShouldBe("DENY");
        Header(response, "Referrer-Policy").ShouldBe("no-referrer");
        Header(response, "X-Permitted-Cross-Domain-Policies").ShouldBe("none");
        Header(response, "Cross-Origin-Opener-Policy").ShouldBe("same-origin");
    }

    [Fact]
    public async Task Cors_Should_LetAnAllowedOriginReadTheHeadersOfTheApi()
    {
        // Arrange
        const string origin = "https://app.example.com";
        await using WebApplicationFactory<Program> instance = Factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Cors:AllowedOrigins:0", origin));
        using var request = new HttpRequestMessage(HttpMethod.Get, "health/live");
        request.Headers.Add("Origin", origin);

        // Act
        HttpResponseMessage response = await instance.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        Header(response, "Access-Control-Allow-Origin").ShouldBe(origin);
        Header(response, "Access-Control-Expose-Headers").Split(',', StringSplitOptions.TrimEntries)
            .ShouldBe(["Location", "Retry-After", "Idempotent-Replayed", "Correlation-Id"], ignoreOrder: true);
    }

    // TestServer ignores Kestrel's limits: this checks the value Kestrel gets, the next test that Kestrel enforces it.
    [Fact]
    public void Kestrel_Should_BeConfiguredToLimitRequestBodiesTo1MB()
    {
        // Act
        KestrelServerOptions kestrel = Factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        // Assert
        kestrel.Limits.MaxRequestBodySize.ShouldBe(MaxRequestBodySize);
    }

    [Fact]
    public async Task Kestrel_Should_RejectARequestBodyOver1MB_BeforeTheEndpointReadsIt()
    {
        // Arrange: a real Kestrel server instead of TestServer
        await using WebApplicationFactory<Program> kestrel = Factory.WithWebHostBuilder(_ => { });
        kestrel.UseKestrel(0);
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/users/login")
        {
            Content = new ByteArrayContent(new byte[MaxRequestBodySize + 1])
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        // The client waits for the server's go-ahead before uploading: Kestrel refuses on the declared length, and
        // the refusal arrives as a response instead of as a connection closed in the middle of the upload.
        request.Headers.ExpectContinue = true;

        // Act
        HttpResponseMessage response = await kestrel.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out IEnumerable<string>? values) ? string.Join(',', values) : "<missing>";
}
