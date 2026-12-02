using System.Collections.Concurrent;
using System.Data.Common;
using Application.Abstractions.Data;
using Domain.Users;
using Infrastructure.Database;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Persistence;

public sealed class RefreshTokensRepositoryTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    // The most rows one statement of the purge may delete, as in the outbox and idempotency purges.
    private const int ChunkSize = 5_000;

    [Fact]
    public async Task DeleteExpired_Should_DeleteTheExpiredTokensInChunks_AndKeepTheUnexpiredOnes()
    {
        // Arrange: more expired tokens than one chunk, an active token, and a revoked one that has not expired yet
        // (kept: it is what detects the reuse of a stolen token)
        DateTime utcNow = DateTime.UtcNow;
        Guid userId = await RegisterUserAsync(UniqueEmail());
        var active = RefreshToken.Issue(userId, NewTokenHash(), utcNow, TimeSpan.FromDays(7));
        var revoked = RefreshToken.Issue(userId, NewTokenHash(), utcNow, TimeSpan.FromDays(7));
        revoked.Revoke(utcNow);
        await AddAsync([
            active,
            revoked,
            .. Enumerable.Range(0, ChunkSize + 1)
                .Select(_ => RefreshToken.Issue(userId, NewTokenHash(), utcNow.AddDays(-8), TimeSpan.FromDays(7)))
        ]);

        var deletes = new DeleteRecorder();
        await using WebApplicationFactory<Program> instance = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.ConfigureDbContext<ApplicationDbContext>(options => options.AddInterceptors(deletes))));
        using IServiceScope scope = instance.Services.CreateScope();

        // Act
        int deleted = await scope.ServiceProvider.GetRequiredService<IRefreshTokensRepository>()
            .DeleteExpiredAsync(utcNow, TestContext.Current.CancellationToken);

        // Assert: no statement deletes more than a chunk, so none holds its locks for long
        deleted.ShouldBeGreaterThanOrEqualTo(ChunkSize + 1);
        deletes.RowsPerStatement.Sum().ShouldBe(deleted);
        deletes.RowsPerStatement.ShouldAllBe(rows => rows <= ChunkSize);
        (await RemainingTokenIdsAsync(userId)).ShouldBe([active.Id, revoked.Id], ignoreOrder: true);
    }

    private static string NewTokenHash() => $"{Guid.NewGuid():N}";

    private async Task AddAsync(IEnumerable<RefreshToken> tokens)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IRefreshTokensRepository refreshTokens = scope.ServiceProvider.GetRequiredService<IRefreshTokensRepository>();

        foreach (RefreshToken token in tokens)
        {
            refreshTokens.Add(token);
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<List<Guid>> RemainingTokenIdsAsync(Guid userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().RefreshTokens
            .Where(token => token.UserId == userId)
            .Select(token => token.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Records how many rows each DELETE on the refresh tokens removed.</summary>
    private sealed class DeleteRecorder : DbCommandInterceptor
    {
        public ConcurrentQueue<int> RowsPerStatement { get; } = new();

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("DELETE FROM", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("refresh_tokens", StringComparison.Ordinal))
            {
                RowsPerStatement.Enqueue(result);
            }

            return ValueTask.FromResult(result);
        }
    }
}
