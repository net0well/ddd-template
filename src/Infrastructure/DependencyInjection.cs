using System.Text;
using Application.Abstractions.DependencyInjection;
using Infrastructure.Authentication;
using Infrastructure.Authorization;
using Infrastructure.Caching;
using Infrastructure.Database;
using Infrastructure.Idempotency;
using Infrastructure.Outbox;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ZiggyCreatures.Caching.Fusion;
using ZiggyCreatures.Caching.Fusion.Backplane.StackExchangeRedis;
using ZiggyCreatures.Caching.Fusion.Serialization.SystemTextJson;

namespace Infrastructure;

public static class DependencyInjection
{
    public const string HealthCheckReadyTag = "ready";

    /// <summary>Connection string of the Redis used as distributed cache and backplane. Empty: memory only.</summary>
    public const string CacheConnectionStringName = "Cache";

    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration) =>
        services
            .AddSingleton(TimeProvider.System)
            .AddInjectableServices(typeof(DependencyInjection).Assembly)
            .AddCaching(configuration)
            .AddDatabase(configuration)
            .AddOutbox(configuration)
            .AddIdempotency()
            .AddHealthChecks(configuration)
            .AddAuthenticationInternal()
            .AddAuthorizationInternal();

    /// <summary>
    /// <see cref="Microsoft.Extensions.Caching.Hybrid.HybridCache"/> implemented by FusionCache. With a Redis connection
    /// string, Redis is the second level shared by every instance and the backplane: a change on one instance evicts
    /// the copy every other instance keeps in memory. Without one, each instance caches in memory only.
    /// </summary>
    /// <remarks>
    /// The cache is named after the service (<see cref="ServiceIdentity.GetServiceName"/>): the name prefixes its keys
    /// and names its backplane channel, so services sharing a Redis neither read each other's entries nor evict each
    /// other's copies, while the instances of one service share both.
    /// </remarks>
    private static IServiceCollection AddCaching(this IServiceCollection services, IConfiguration configuration)
    {
        string? redis = configuration.GetConnectionString(CacheConnectionStringName);

        IFusionCacheBuilder cache = services.AddFusionCache(configuration.GetServiceName())
            .WithCacheKeyPrefixByCacheName()
            .WithOptions(options =>
            {
                // While Redis is failing, skip it for a few seconds instead of paying for the failure on every call;
                // the memory level and the database keep serving.
                options.DistributedCacheCircuitBreakerDuration = TimeSpan.FromSeconds(5);
                options.BackplaneCircuitBreakerDuration = TimeSpan.FromSeconds(5);
            })
            .WithDefaultEntryOptions(new FusionCacheEntryOptions
            {
                Duration = TimeSpan.FromMinutes(5),

                // A slow Redis must not make every request slow: past this, the call goes on without it.
                DistributedCacheHardTimeout = TimeSpan.FromSeconds(1)
            });

        if (!string.IsNullOrWhiteSpace(redis))
        {
            // One connection, opened asynchronously at startup, for the second level, the backplane and the health check.
            services.AddSingleton(_ => new RedisConnection(redis));
            services.AddHostedService<RedisConnectionWarmUp>();

            cache
                .WithSerializer(new FusionCacheSystemTextJsonSerializer())
                .WithDistributedCache(serviceProvider => new RedisCache(Options.Create(new RedisCacheOptions
                {
                    // Never waits for the connection: see RedisConnection.GetIfOpenedAsync.
                    ConnectionMultiplexerFactory = serviceProvider.GetRequiredService<RedisConnection>().GetIfOpenedAsync
                })))
                .WithBackplane(serviceProvider => new RedisBackplane(
                    Options.Create(new RedisBackplaneOptions
                    {
                        ConnectionMultiplexerFactory = serviceProvider.GetRequiredService<RedisConnection>().GetAsync
                    }),
                    serviceProvider.GetRequiredService<ILogger<RedisBackplane>>()));

            // Redis can only degrade the service, so its check must never hold a readiness probe either.
            services.AddHealthChecks()
                .AddCheck<RedisHealthCheck>(
                    "redis",
                    failureStatus: HealthStatus.Degraded,
                    tags: [HealthCheckReadyTag],
                    timeout: TimeSpan.FromSeconds(1));
        }

        cache.AsHybridCache();

        return services;
    }

    private static IServiceCollection AddIdempotency(this IServiceCollection services)
    {
        services.AddOptions<IdempotencyOptions>()
            .BindConfiguration(IdempotencyOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        return services;
    }

    private static IServiceCollection AddDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        string? connectionString = configuration.GetConnectionString("Database");

        services.AddDbContext<ApplicationDbContext>(
            (serviceProvider, options) => options
                .UseNpgsql(connectionString, npgsqlOptions =>
                    npgsqlOptions.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default))
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(serviceProvider.GetRequiredService<AuditingInterceptor>()));

        return services;
    }

    private static IServiceCollection AddOutbox(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OutboxOptions>()
            .BindConfiguration(OutboxOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Whether this process delivers messages is decided before the container exists, so it is read eagerly.
        if (configuration.GetSection(OutboxOptions.SectionName).Get<OutboxOptions>()?.Enabled ?? true)
        {
            services.AddHostedService<OutboxProcessor>();
        }

        return services;
    }

    private static IServiceCollection AddHealthChecks(this IServiceCollection services, IConfiguration configuration)
    {
        // Bounded, so that a database that does not answer fails the probe within seconds instead of holding it for the
        // driver's timeouts: past its limit a check reports its failure status (Unhealthy; Degraded for the outbox).
        services
            .AddHealthChecks()
            .AddNpgSql(
                configuration.GetConnectionString("Database")!,
                name: "postgres",
                tags: [HealthCheckReadyTag],
                timeout: TimeSpan.FromSeconds(3))
            .AddCheck<OutboxHealthCheck>(
                "outbox",
                failureStatus: HealthStatus.Degraded,
                tags: [HealthCheckReadyTag],
                timeout: TimeSpan.FromSeconds(3));

        return services;
    }

    private static IServiceCollection AddAuthenticationInternal(this IServiceCollection services)
    {
        services.AddOptions<JwtOptions>()
            .BindConfiguration(JwtOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<PasswordHasherOptions>()
            .BindConfiguration(PasswordHasherOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwtOptions) =>
            {
                JwtOptions jwt = jwtOptions.Value;

                // Keep JWT claim names ("sub") instead of the legacy WS-* mapping.
                bearer.MapInboundClaims = false;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwt.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwt.Audience,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Secret)),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    NameClaimType = JwtRegisteredClaimNames.Sub,
                    ClockSkew = TimeSpan.FromSeconds(jwt.ClockSkewInSeconds)
                };
            });

        services.AddHttpContextAccessor();

        return services;
    }

    private static IServiceCollection AddAuthorizationInternal(this IServiceCollection services)
    {
        services.AddAuthorization();

        services.AddTransient<IAuthorizationHandler, PermissionAuthorizationHandler>();

        // The framework uses a single policy provider; it keeps the permission policies it builds.
        services.AddSingleton<IAuthorizationPolicyProvider, PermissionAuthorizationPolicyProvider>();

        return services;
    }
}
