using System.Net.Http.Json;

namespace IntegrationTests.Todos;

/// <summary>
/// A due date sent with an offset is stored at its instant, whatever the time zone of the server.
/// </summary>
public sealed class DueDateTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    private sealed record TodoWithDueDate(Guid Id, DateTimeOffset? DueDate);

    [Fact]
    public async Task CreateTodo_Should_KeepTheInstant_OfADueDateSentWithAnOffset()
    {
        // Arrange
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);

        // Act: 10:00 three hours behind UTC is 13:00 UTC
        HttpResponseMessage created = await HttpClient.PostAsJsonAsync(
            "api/v1/todos",
            new { description = "Due with an offset", priority = 1, dueDate = "2030-12-24T10:00:00-03:00" },
            TestContext.Current.CancellationToken);

        // Assert
        Guid todoId = await ReadDataAsync<Guid>(created);
        TodoWithDueDate todo = await ReadDataAsync<TodoWithDueDate>(
            await HttpClient.GetAsync($"api/v1/todos/{todoId}", TestContext.Current.CancellationToken));
        todo.DueDate.ShouldBe(new DateTimeOffset(2030, 12, 24, 13, 0, 0, TimeSpan.Zero));
    }
}
