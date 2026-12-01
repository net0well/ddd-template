using System.Net;
using System.Net.Http.Json;
using Infrastructure.Database;
using IntegrationTests.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Users;

public sealed class PasswordRehashTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    [Fact]
    public async Task Login_Should_UpgradeAHashStoredInTheLegacyFormat()
    {
        // Arrange
        string email = UniqueEmail();
        Guid userId = await RegisterUserAsync(email);
        await SetPasswordHashAsync(userId, PasswordHasherTests.LegacyHash(Password));

        // Act
        await LoginAsync(email);

        // Assert: upgraded to the current format and cost, and still accepted
        (await GetPasswordHashAsync(userId)).ShouldStartWith("v1$100000$");
        (await LoginAsync(email)).AccessToken.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ConcurrentLogins_Should_AllSucceed_WhileTheHashIsUpgraded()
    {
        // Arrange: the same user logs in from several devices at once, right after the hashing cost changed
        string email = UniqueEmail();
        Guid userId = await RegisterUserAsync(email);
        await SetPasswordHashAsync(userId, PasswordHasherTests.LegacyHash(Password));

        // Act
        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            HttpClient.PostAsJsonAsync(
                "api/v1/users/login",
                new { email, password = Password },
                TestContext.Current.CancellationToken)));

        // Assert: the upgrade is best effort; it must never turn a valid login into a conflict
        responses.Select(response => response.StatusCode).ShouldAllBe(status => status == HttpStatusCode.OK);
        (await GetPasswordHashAsync(userId)).ShouldStartWith("v1$100000$");
    }

    private async Task SetPasswordHashAsync(Guid userId, string passwordHash)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users
            .Where(user => user.Id == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.PasswordHash, passwordHash));
    }

    private async Task<string> GetPasswordHashAsync(Guid userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users
            .Where(user => user.Id == userId)
            .Select(user => user.PasswordHash)
            .SingleAsync();
    }
}
