using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Application.Abstractions.BackgroundJobs;
using Application.Users.SendWelcomeEmail;
using Hangfire;
using Hangfire.Storage;
using Hangfire.Storage.Monitoring;
using Jobs;
using Jobs.Commands;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace IntegrationTests.Jobs;

public sealed partial class JobsTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    [Fact]
    public async Task Register_Should_EnqueueTheWelcomeEmail_AsADeserializableJob()
    {
        // Arrange
        string email = UniqueEmail();

        // Act
        Guid userId = await RegisterUserAsync(email);
        await ProcessOutboxAsync();

        // Assert
        IMonitoringApi monitoring = Factory.Services.GetRequiredService<JobStorage>().GetMonitoringApi();
        JobList<EnqueuedJobDto> enqueued = monitoring.EnqueuedJobs(Queues.Default, 0, 1000);

        enqueued.ShouldContain(job =>
            job.Value.Job != null &&
            job.Value.Job.Type == typeof(CommandJob<SendWelcomeEmailCommand>) &&
            ((SendWelcomeEmailCommand)job.Value.Job.Args[0]).UserId == userId);
    }

    [Fact]
    public async Task Dashboard_Should_AskForCredentials_WhenTheyAreMissingOrWrong()
    {
        // Act
        HttpResponseMessage anonymous = await HttpClient.GetAsync("hangfire", TestContext.Current.CancellationToken);
        HttpResponseMessage wrong = await GetDashboardAsync(IntegrationTestWebAppFactory.DashboardUsername, "wrong-password");

        // Assert
        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        anonymous.Headers.WwwAuthenticate.ShouldContain(header => header.Scheme == "Basic");
        wrong.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Dashboard_Should_Open_WithTheConfiguredCredentials()
    {
        // Act
        HttpResponseMessage response = await GetDashboardAsync(
            IntegrationTestWebAppFactory.DashboardUsername,
            IntegrationTestWebAppFactory.DashboardPassword);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Dashboard_Should_RefuseAnAction_WithoutTheAntiforgeryTokenOfItsPage()
    {
        // Arrange: what a cross-site form sends — the browser adds the cached Basic credentials by itself, but the
        // other site cannot read the token of the dashboard's page
        string jobId = EnqueueJob();

        // Act
        HttpResponseMessage response = await DeleteFromDashboardAsync(jobId, antiforgery: null);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        GetJobState(jobId).ShouldBe("Enqueued");
    }

    [Fact]
    public async Task Dashboard_Should_RunAnAction_WithTheAntiforgeryTokenOfItsPage()
    {
        // Arrange: what the dashboard's own script does — read the token from the page, send it back in a header
        string jobId = EnqueueJob();
        HttpResponseMessage page = await GetDashboardAsync(
            IntegrationTestWebAppFactory.DashboardUsername,
            IntegrationTestWebAppFactory.DashboardPassword);
        var csrf = CsrfMetaTag()
            .Matches(await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ToDictionary(match => match.Groups["name"].Value, match => match.Groups["content"].Value);

        // Act
        HttpResponseMessage response = await DeleteFromDashboardAsync(jobId, (csrf["csrf-header"], csrf["csrf-token"]));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        GetJobState(jobId).ShouldBe("Deleted");
    }

    [Theory]
    [InlineData(null, HttpStatusCode.NotFound)]
    [InlineData("true", HttpStatusCode.Unauthorized)]
    public async Task Dashboard_Should_BeOffOutsideDevelopment_UnlessEnabled(string? enabled, HttpStatusCode expected)
    {
        // Arrange
        await using WebApplicationFactory<Program> production = Factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Production);

            if (enabled is not null)
            {
                builder.UseSetting("Jobs:Dashboard:Enabled", enabled);
            }
        });

        // Act
        HttpResponseMessage response = await production.CreateClient().GetAsync("hangfire", TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(expected);
    }

    [GeneratedRegex("""<meta name="(?<name>csrf-[a-z]+)" content="(?<content>[^"]*)">""")]
    private static partial Regex CsrfMetaTag();

    private static AuthenticationHeaderValue BasicCredentials(string username, string password) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")));

    // Enqueued only: the shared factory runs no Hangfire server.
    private string EnqueueJob() =>
        Factory.Services.GetRequiredService<IJobScheduler>()
            .Enqueue(new SendWelcomeEmailCommand(Guid.CreateVersion7(), UniqueEmail()));

    private string? GetJobState(string jobId)
    {
        using IStorageConnection connection = Factory.Services.GetRequiredService<JobStorage>().GetConnection();

        return connection.GetStateData(jobId)?.Name;
    }

    private async Task<HttpResponseMessage> GetDashboardAsync(string username, string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "hangfire");
        request.Headers.Authorization = BasicCredentials(username, password);

        return await HttpClient.SendAsync(request, TestContext.Current.CancellationToken);
    }

    // The "Delete" button of the enqueued jobs page. HttpClient keeps the antiforgery cookie set by the page.
    private async Task<HttpResponseMessage> DeleteFromDashboardAsync(string jobId, (string Header, string Token)? antiforgery)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "hangfire/jobs/enqueued/delete")
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("jobs[]", jobId)])
        };
        request.Headers.Authorization = BasicCredentials(
            IntegrationTestWebAppFactory.DashboardUsername,
            IntegrationTestWebAppFactory.DashboardPassword);

        if (antiforgery is { } token)
        {
            request.Headers.Add(token.Header, token.Token);
        }

        return await HttpClient.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
