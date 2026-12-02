using System.Collections.Concurrent;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog.Core;
using Serilog.Events;
using ZiggyCreatures.Caching.Fusion.MicrosoftHybridCache;

namespace IntegrationTests.Observability;

public sealed class ServiceNameTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    private const string OtherService = "orders";

    [Fact]
    public async Task Telemetry_Should_UseTheOtelServiceName_WhenItIsSet()
    {
        // Arrange
        var logs = new CapturingSink();
        await using WebApplicationFactory<Program> instance = Factory.WithWebHostBuilder(builder => builder
            .UseSetting("OTEL_SERVICE_NAME", OtherService)
            .ConfigureTestServices(services => services.AddSingleton<ILogEventSink>(logs)));

        // Act
        Resource resource = instance.Services.GetRequiredService<TracerProvider>().GetResource();
        instance.Services.GetRequiredService<ILogger<ServiceNameTests>>().LogInformation("Service name probe");
        HybridCache cache = instance.Services.GetRequiredService<HybridCache>();

        // Assert: traces, metrics and logs under one name, and a cache named after the service
        ServiceName(resource).ShouldBe(OtherService);
        logs.Events.Single(log => log.MessageTemplate.Text == "Service name probe")
            .Properties["Application"].ShouldBe(new ScalarValue(OtherService));
        cache.ShouldBeOfType<FusionHybridCache>().InnerFusionCache.CacheName.ShouldBe(OtherService);
    }

    [Fact]
    public void Telemetry_Should_UseTheApplicationName_WhenNoOtelServiceNameIsSet()
    {
        // Arrange
        string applicationName = Factory.Services.GetRequiredService<IHostEnvironment>().ApplicationName;

        // Act
        Resource resource = Factory.Services.GetRequiredService<TracerProvider>().GetResource();
        HybridCache cache = Factory.Services.GetRequiredService<HybridCache>();

        // Assert
        ServiceName(resource).ShouldBe(applicationName);
        cache.ShouldBeOfType<FusionHybridCache>().InnerFusionCache.CacheName.ShouldBe(applicationName);
    }

    [Fact]
    public async Task Cache_Should_NotReadTheEntriesOfAnotherService_WhenTheyShareARedis()
    {
        // Arrange: another service, using the same Redis; both cache the same key
        await using WebApplicationFactory<Program> otherService = Factory.WithWebHostBuilder(builder =>
            builder.UseSetting("OTEL_SERVICE_NAME", OtherService));
        string key = $"shared-key-{Guid.NewGuid()}";
        await Factory.Services.GetRequiredService<HybridCache>()
            .SetAsync(key, "this service's value", cancellationToken: TestContext.Current.CancellationToken);

        // Act
        string value = await otherService.Services.GetRequiredService<HybridCache>().GetOrCreateAsync(
            key,
            _ => ValueTask.FromResult("the other service's value"),
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        value.ShouldBe("the other service's value");
    }

    private static object? ServiceName(Resource resource) =>
        resource.Attributes.SingleOrDefault(attribute => attribute.Key == "service.name").Value;

    private sealed class CapturingSink : ILogEventSink
    {
        public ConcurrentQueue<LogEvent> Events { get; } = new();

        public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
    }
}
