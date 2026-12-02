using System.Collections.Concurrent;
using System.Data;
using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Authentication;
using Infrastructure.Authentication;
using Infrastructure.Database;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Users;

/// <summary>
/// The password hash (PBKDF2, CPU-bound) must not keep a pooled database connection waiting: the registration hashes
/// before it touches the database, and runs no transaction that would open one first.
/// </summary>
public sealed class RegistrationTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    [Fact]
    public async Task Register_Should_HashThePassword_WithoutHoldingADatabaseConnection()
    {
        // Arrange
        var statesWhenHashing = new ConcurrentQueue<DatabaseState>();
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddScoped<IPasswordHasher>(provider => new DatabaseStateRecordingPasswordHasher(
                    provider.GetRequiredService<PasswordHasher>(),
                    provider.GetRequiredService<ApplicationDbContext>(),
                    statesWhenHashing))));

        // Act
        HttpResponseMessage response = await app.CreateClient().PostAsJsonAsync(
            "api/v1/users/register",
            new { email = UniqueEmail(), firstName = "Test", lastName = "User", password = Password },
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        DatabaseState whenHashing = statesWhenHashing.ShouldHaveSingleItem();
        whenHashing.InTransaction.ShouldBeFalse();
        whenHashing.ConnectionOpen.ShouldBeFalse();
    }

    private sealed record DatabaseState(bool InTransaction, bool ConnectionOpen);

    /// <summary>The real hasher, recording the state of the request's <c>DbContext</c> each time it hashes.</summary>
    private sealed class DatabaseStateRecordingPasswordHasher(
        IPasswordHasher hasher,
        ApplicationDbContext dbContext,
        ConcurrentQueue<DatabaseState> statesWhenHashing)
        : IPasswordHasher
    {
        public string Hash(string password)
        {
            statesWhenHashing.Enqueue(new DatabaseState(
                dbContext.Database.CurrentTransaction is not null,
                dbContext.Database.GetDbConnection().State == ConnectionState.Open));

            return hasher.Hash(password);
        }

        public PasswordVerificationResult Verify(string password, string? passwordHash) =>
            hasher.Verify(password, passwordHash);
    }
}
