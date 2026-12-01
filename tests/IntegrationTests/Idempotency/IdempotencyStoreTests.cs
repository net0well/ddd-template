using Application.Abstractions.Idempotency;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Idempotency;

public sealed class IdempotencyStoreTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    private static readonly IdempotentResponse Created = new(201, """{"success":true,"data":"42"}""", "/api/v1/todos/42");

    [Fact]
    public async Task TryClaim_Should_ClaimANewKey_AndTellARepeatThatItIsStillRunning()
    {
        // Arrange
        string key = NewHash();
        string requestHash = NewHash();

        // Act
        IdempotencyClaim first = await TryClaimAsync(key, requestHash);
        IdempotencyClaim repeat = await TryClaimAsync(key, requestHash);
        IdempotencyClaim otherRequest = await TryClaimAsync(key, NewHash());

        // Assert
        first.Status.ShouldBe(IdempotencyClaimStatus.Claimed);
        first.Token.ShouldNotBe(Guid.Empty);
        repeat.Status.ShouldBe(IdempotencyClaimStatus.InProgress);
        otherRequest.Status.ShouldBe(IdempotencyClaimStatus.KeyReused);
    }

    [Fact]
    public async Task TryClaim_Should_LetExactlyOneOfConcurrentRequestsRun()
    {
        // Arrange: the same request sent ten times at once, as each instance behind a load balancer would receive it
        string key = NewHash();
        string requestHash = NewHash();

        // Act
        IdempotencyClaim[] claims = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => TryClaimAsync(key, requestHash)));

        // Assert
        claims.Count(claim => claim.Status == IdempotencyClaimStatus.Claimed).ShouldBe(1);
        claims.Count(claim => claim.Status == IdempotencyClaimStatus.InProgress).ShouldBe(9);
    }

    [Fact]
    public async Task Complete_Should_StoreTheResponse_ForTheRepeatsToReplay()
    {
        // Arrange
        string key = NewHash();
        string requestHash = NewHash();
        IdempotencyClaim claim = await TryClaimAsync(key, requestHash);

        // Act
        await WithStoreAsync(store => store.CompleteAsync(key, claim.Token, Created));
        IdempotencyClaim repeat = await TryClaimAsync(key, requestHash);

        // Assert
        repeat.Status.ShouldBe(IdempotencyClaimStatus.Completed);
        repeat.Response.ShouldBe(Created);
    }

    [Fact]
    public async Task Release_Should_LetTheKeyBeUsedAgain_AfterAFailedRequest()
    {
        // Arrange
        string key = NewHash();
        IdempotencyClaim claim = await TryClaimAsync(key, NewHash());

        // Act: the request failed (a validation error, say); the client fixes it and sends it again with the same key
        await WithStoreAsync(store => store.ReleaseAsync(key, claim.Token));
        IdempotencyClaim retry = await TryClaimAsync(key, NewHash());

        // Assert
        retry.Status.ShouldBe(IdempotencyClaimStatus.Claimed);
    }

    [Fact]
    public async Task Release_Should_NotForgetACompletedRequest()
    {
        // Arrange
        string key = NewHash();
        string requestHash = NewHash();
        IdempotencyClaim claim = await TryClaimAsync(key, requestHash);
        await WithStoreAsync(store => store.CompleteAsync(key, claim.Token, Created));

        // Act
        await WithStoreAsync(store => store.ReleaseAsync(key, claim.Token));

        // Assert
        (await TryClaimAsync(key, requestHash)).Status.ShouldBe(IdempotencyClaimStatus.Completed);
    }

    [Fact]
    public async Task TryClaim_Should_TakeOverAKey_WhoseRequestNeverCompleted()
    {
        // Arrange: the instance running the request died before completing it
        string key = NewHash();
        string requestHash = NewHash();
        await TryClaimAsync(key, requestHash);
        await AgeAsync(key, TimeSpan.FromMinutes(5));

        // Act
        IdempotencyClaim retry = await TryClaimAsync(key, requestHash);
        IdempotencyClaim another = await TryClaimAsync(key, requestHash);

        // Assert: one retry takes the key over, and holds it like any running request
        retry.Status.ShouldBe(IdempotencyClaimStatus.Claimed);
        another.Status.ShouldBe(IdempotencyClaimStatus.InProgress);
    }

    [Fact]
    public async Task TryClaim_Should_NotHandAStaleKeyToADifferentRequest()
    {
        // Arrange
        string key = NewHash();
        await TryClaimAsync(key, NewHash());
        await AgeAsync(key, TimeSpan.FromMinutes(5));

        // Act
        IdempotencyClaim other = await TryClaimAsync(key, NewHash());

        // Assert
        other.Status.ShouldBe(IdempotencyClaimStatus.KeyReused);
    }

    [Fact]
    public async Task ARequestThatLostItsKey_Should_NeitherReleaseNorCompleteIt()
    {
        // Arrange: the first request ran past the timeout and a repeat took its key over
        string key = NewHash();
        string requestHash = NewHash();
        IdempotencyClaim slow = await TryClaimAsync(key, requestHash);
        await AgeAsync(key, TimeSpan.FromMinutes(5));
        IdempotencyClaim repeat = await TryClaimAsync(key, requestHash);
        repeat.Status.ShouldBe(IdempotencyClaimStatus.Claimed);

        // Act: the slow request finally ends
        await WithStoreAsync(store => store.ReleaseAsync(key, slow.Token));
        await WithStoreAsync(store => store.CompleteAsync(key, slow.Token, Created));

        // Assert: the key still belongs to the repeat, which alone can complete it
        (await TryClaimAsync(key, requestHash)).Status.ShouldBe(IdempotencyClaimStatus.InProgress);

        var repeatResponse = new IdempotentResponse(201, """{"success":true,"data":"43"}""", "/api/v1/todos/43");
        await WithStoreAsync(store => store.CompleteAsync(key, repeat.Token, repeatResponse));
        (await TryClaimAsync(key, requestHash)).Response.ShouldBe(repeatResponse);
    }

    [Fact]
    public async Task TryClaim_Should_NeverTakeOverACompletedKey()
    {
        // Arrange
        string key = NewHash();
        string requestHash = NewHash();
        IdempotencyClaim claim = await TryClaimAsync(key, requestHash);
        await WithStoreAsync(store => store.CompleteAsync(key, claim.Token, Created));
        await AgeAsync(key, TimeSpan.FromMinutes(5));

        // Act
        IdempotencyClaim repeat = await TryClaimAsync(key, requestHash);

        // Assert
        repeat.Status.ShouldBe(IdempotencyClaimStatus.Completed);
    }

    [Fact]
    public async Task DeleteExpired_Should_DeleteOnlyTheKeysOlderThanTheRetention()
    {
        // Arrange
        string expiredKey = NewHash();
        string recentKey = NewHash();
        string requestHash = NewHash();
        await TryClaimAsync(expiredKey, requestHash);
        await TryClaimAsync(recentKey, requestHash);
        await AgeAsync(expiredKey, TimeSpan.FromHours(25));

        // Act
        int deleted = 0;
        await WithStoreAsync(async store => deleted = await store.DeleteExpiredAsync());

        // Assert
        deleted.ShouldBeGreaterThanOrEqualTo(1);
        (await TryClaimAsync(expiredKey, requestHash)).Status.ShouldBe(IdempotencyClaimStatus.Claimed);
        (await TryClaimAsync(recentKey, requestHash)).Status.ShouldBe(IdempotencyClaimStatus.InProgress);
    }

    /// <summary>Hex SHA-256 sized, like the keys and hashes the filter stores.</summary>
    private static string NewHash() => $"{Guid.NewGuid():N}{Guid.NewGuid():N}";

    private async Task<IdempotencyClaim> TryClaimAsync(string key, string requestHash)
    {
        // A scope each, like separate requests.
        using IServiceScope scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<IIdempotencyStore>().TryClaimAsync(key, requestHash);
    }

    private async Task WithStoreAsync(Func<IIdempotencyStore, Task> action)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        await action(scope.ServiceProvider.GetRequiredService<IIdempotencyStore>());
    }

    private async Task AgeAsync(string key, TimeSpan age)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().IdempotencyKeys
            .Where(entry => entry.Key == key)
            .ExecuteUpdateAsync(setters => setters.SetProperty(entry => entry.CreatedOnUtc, entry => entry.CreatedOnUtc - age));
    }
}
