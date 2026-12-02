using System.Net.Http.Json;
using Application.Users.SendWelcomeEmail;
using Domain.Users;
using Hangfire;
using Hangfire.Common;
using Infrastructure.Database;
using Infrastructure.Outbox;
using Jobs;
using Jobs.Commands;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Outbox;

/// <summary>Helpers shared by the outbox tests, which all work on the database shared by the suite.</summary>
public abstract class OutboxTestBase : BaseIntegrationTest
{
    private protected const string WelcomeEmailHandler = "Application.Users.Register.UserRegisteredDomainEventHandler";

    protected OutboxTestBase(IntegrationTestWebAppFactory factory)
        : base(factory)
    {
    }

    private protected static async Task<Envelope<Guid>> RegisterAsync(HttpClient client, string email)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(
            "api/v1/users/register",
            new { email, firstName = "Outbox", lastName = "Test", password = Password });

        response.EnsureSuccessStatusCode();

        return await ReadEnvelopeAsync<Guid>(response);
    }

    private protected static async Task<OutboxMessage> GetRegistrationMessageAsync(IServiceProvider services, Guid userId) =>
        (await FindRegistrationMessageAsync(services, userId)).ShouldNotBeNull();

    private protected static async Task<OutboxMessage?> FindRegistrationMessageAsync(IServiceProvider services, Guid userId)
    {
        using IServiceScope scope = services.CreateScope();

        return await RegistrationMessages(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(), userId)
            .SingleOrDefaultAsync();
    }

    private protected static IQueryable<OutboxMessage> RegistrationMessages(ApplicationDbContext db, Guid userId) =>
        db.OutboxMessages
            .FromSql($"SELECT * FROM public.outbox_messages WHERE content->>'userId' = {userId.ToString()}")
            .AsNoTracking();

    // The test handlers misbehave only for the users registered with their marker, so the messages other tests left
    // pending in the shared database are delivered normally.
    private protected static string MarkedEmail(string marker) => $"{marker}{Guid.NewGuid():N}@example.com";

    private protected static async Task<bool> IsMarkedAsync(
        IUsersRepository users,
        Guid userId,
        string marker,
        CancellationToken cancellationToken) =>
        (await users.GetByIdAsync(userId, cancellationToken))?.Email.Value.StartsWith(marker, StringComparison.Ordinal) == true;

    private protected async Task<OutboxMessage> FindAsync(Guid id)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .OutboxMessages.AsNoTracking().SingleAsync(message => message.Id == id);
    }

    private protected async Task<List<string>> ConsumersOfAsync(Guid id)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .OutboxMessageConsumers
            .Where(consumer => consumer.OutboxMessageId == id)
            .Select(consumer => consumer.Handler)
            .ToListAsync();
    }

    private protected async Task AddAsync(params OutboxMessage[] messages)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        db.OutboxMessages.AddRange(messages);
        await db.SaveChangesAsync();
    }

    private protected async Task MakeDueAsync(Guid id)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .OutboxMessages
            .Where(message => message.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(message => message.NextAttemptOnUtc, DateTime.UtcNow.AddSeconds(-1)));
    }

    /// <returns>The ids of the welcome e-mail jobs enqueued for the user.</returns>
    private protected string[] WelcomeEmailJobs(Guid userId) =>
        [.. Factory.Services.GetRequiredService<JobStorage>().GetMonitoringApi()
            .EnqueuedJobs(Queues.Default, 0, 10_000)
            .Where(job => IsWelcomeEmailFor(job.Value.Job, userId))
            .Select(job => job.Key)];

    private protected int WelcomeEmailsEnqueued(Guid userId) => WelcomeEmailJobs(userId).Length;

    private static bool IsWelcomeEmailFor(Job? job, Guid userId) =>
        job?.Type == typeof(CommandJob<SendWelcomeEmailCommand>) && ((SendWelcomeEmailCommand)job.Args[0]).UserId == userId;
}
