using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;

namespace IntegrationTests.Todos;

public sealed class TodosTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    private static readonly string[] IntegrationLabels = ["integration"];

    private sealed record TodoDto(Guid Id, Guid UserId, string Description, bool IsCompleted, string Priority);

    private sealed record PagedTodos(
        List<TodoDto> Items,
        int Page,
        int PageSize,
        int TotalCount,
        bool HasNextPage,
        bool HasPreviousPage);

    [Fact]
    public async Task GetTodo_Should_ReturnUnauthorized_WhenTokenIsMissing()
    {
        // Act
        HttpResponseMessage response = await HttpClient.GetAsync($"api/v1/todos/{Guid.NewGuid()}", TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CreateTodo_Should_PersistTodo_ThatCanBeRetrievedById()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage createResponse = await HttpClient.PostAsJsonAsync(
            "api/v1/todos",
            new { description = "Integration test todo", labels = IntegrationLabels, priority = "High" }, TestContext.Current.CancellationToken);

        // Assert
        createResponse.StatusCode.ShouldBe(HttpStatusCode.Created);
        Guid todoId = await ReadDataAsync<Guid>(createResponse);
        todoId.Version.ShouldBe(7);

        TodoDto todo = await ReadDataAsync<TodoDto>(await HttpClient.GetAsync($"api/v1/todos/{todoId}", TestContext.Current.CancellationToken));
        todo.Id.ShouldBe(todoId);
        todo.UserId.ShouldBe(userId);
        todo.Description.ShouldBe("Integration test todo");
        todo.Priority.ShouldBe("High");
        todo.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task CreateTodo_Should_ReturnValidationNotificationsKeyedByProperty()
    {
        // Arrange
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("api/v1/todos", new { description = "", priority = 1 }, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        Envelope<Guid?> envelope = await ReadEnvelopeAsync<Guid?>(response);
        envelope.Success.ShouldBeFalse();
        envelope.Notifications.ShouldContain(n => n.Key == "Description" && n.Type == "Validation");
    }

    [Fact]
    public async Task CreateTodo_Should_ReturnBadRequestEnvelope_WhenJsonIsMalformed()
    {
        // Arrange
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);

        using var malformedJson = new StringContent("{ not json", Encoding.UTF8, "application/json");

        // Act
        HttpResponseMessage response = await HttpClient.PostAsync("api/v1/todos", malformedJson, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadEnvelopeAsync<Guid?>(response)).Notifications.ShouldHaveSingleItem().Key.ShouldBe("Request.Invalid");
    }

    [Fact]
    public async Task CompleteTodo_Should_MarkTodoAsCompleted_AndRejectASecondCompletion()
    {
        // Arrange
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);
        Guid todoId = await CreateTodoAsync("Todo to complete");

        // Act
        HttpResponseMessage first = await HttpClient.PutAsync($"api/v1/todos/{todoId}/complete", null, TestContext.Current.CancellationToken);
        HttpResponseMessage second = await HttpClient.PutAsync($"api/v1/todos/{todoId}/complete", null, TestContext.Current.CancellationToken);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadEnvelopeAsync<object>(second)).Notifications.ShouldHaveSingleItem().Key.ShouldBe("TodoItems.AlreadyCompleted");

        TodoDto todo = await ReadDataAsync<TodoDto>(await HttpClient.GetAsync($"api/v1/todos/{todoId}", TestContext.Current.CancellationToken));
        todo.IsCompleted.ShouldBeTrue();
    }

    [Fact]
    public async Task GetTodo_Should_ReturnNotFound_ForAnotherUsersTodo()
    {
        // Arrange
        (_, AccessTokens owner) = await RegisterAndLoginAsync();
        Authenticate(owner.AccessToken);
        Guid todoId = await CreateTodoAsync("Private todo");

        (_, AccessTokens stranger) = await RegisterAndLoginAsync();
        Authenticate(stranger.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync($"api/v1/todos/{todoId}", TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task CreateTodo_Should_PointTheLocationHeaderAtTheNewItem()
    {
        // Arrange
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage created = await HttpClient.PostAsJsonAsync(
            "api/v1/todos",
            new { description = "Located", priority = 1 },
            TestContext.Current.CancellationToken);

        // Assert
        Guid todoId = await ReadDataAsync<Guid>(created);
        Uri location = created.Headers.Location.ShouldNotBeNull();
        location.OriginalString.ShouldBe($"/api/v1/todos/{todoId}");

        TodoDto todo = await ReadDataAsync<TodoDto>(await HttpClient.GetAsync(location, TestContext.Current.CancellationToken));
        todo.Id.ShouldBe(todoId);
    }

    [Fact]
    public async Task CreateTodo_Should_ReplayTheOriginalResponse_WhenTheIdempotencyKeyIsRepeated()
    {
        // Arrange: a client that retries after a timeout, not knowing whether the first request went through
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);
        string idempotencyKey = Guid.NewGuid().ToString();
        var request = new { description = "Idempotent", priority = 1 };

        // Act
        HttpResponseMessage first = await PostTodoAsync(request, idempotencyKey);
        HttpResponseMessage repeat = await PostTodoAsync(request, idempotencyKey);

        // Assert: the same response, and a single item
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        repeat.StatusCode.ShouldBe(HttpStatusCode.Created);
        repeat.Headers.GetValues("Idempotent-Replayed").ShouldHaveSingleItem().ShouldBe("true");
        repeat.Headers.Location.ShouldBe(first.Headers.Location);
        (await ReadDataAsync<Guid>(repeat)).ShouldBe(await ReadDataAsync<Guid>(first));

        PagedTodos page = await ReadDataAsync<PagedTodos>(
            await HttpClient.GetAsync("api/v1/todos?search=Idempotent", TestContext.Current.CancellationToken));
        page.TotalCount.ShouldBe(1);
    }

    [Fact]
    public async Task CreateTodo_Should_RejectAnIdempotencyKeyReusedForAnotherRequest()
    {
        // Arrange
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);
        string idempotencyKey = Guid.NewGuid().ToString();

        // Act
        HttpResponseMessage first = await PostTodoAsync(new { description = "First", priority = 1 }, idempotencyKey);
        HttpResponseMessage other = await PostTodoAsync(new { description = "Second", priority = 1 }, idempotencyKey);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        other.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadEnvelopeAsync<Guid?>(other)).Notifications.ShouldHaveSingleItem().Key.ShouldBe("Idempotency-Key");
    }

    [Fact]
    public async Task CreateTodo_Should_ReplayTheResponse_OnAnotherInstanceToo()
    {
        // Arrange: the keys live in the database, so every instance behind the load balancer sees them
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);
        await using WebApplicationFactory<Program> otherInstance = Factory.WithWebHostBuilder(_ => { });
        HttpClient otherClient = otherInstance.CreateClient();
        otherClient.DefaultRequestHeaders.Authorization = HttpClient.DefaultRequestHeaders.Authorization;
        string idempotencyKey = Guid.NewGuid().ToString();
        var request = new { description = "Load balanced", priority = 1 };

        // Act
        HttpResponseMessage first = await PostTodoAsync(request, idempotencyKey);
        HttpResponseMessage repeat = await PostTodoAsync(request, idempotencyKey, otherClient);

        // Assert
        repeat.Headers.GetValues("Idempotent-Replayed").ShouldHaveSingleItem().ShouldBe("true");
        (await ReadDataAsync<Guid>(repeat)).ShouldBe(await ReadDataAsync<Guid>(first));
    }

    [Fact]
    public async Task CreateTodo_Should_ReleaseTheIdempotencyKey_WhenTheRequestFails()
    {
        // Arrange
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);
        string idempotencyKey = Guid.NewGuid().ToString();

        // Act
        HttpResponseMessage invalid = await PostTodoAsync(new { description = "", priority = 1 }, idempotencyKey);
        HttpResponseMessage retry = await PostTodoAsync(new { description = "Fixed", priority = 1 }, idempotencyKey);

        // Assert
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        retry.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task GetTodos_Should_ReturnPagedResultsOfTheCurrentUser()
    {
        // Arrange
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);
        await CreateTodoAsync("Paged todo 1");
        await CreateTodoAsync("Paged todo 2");

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync("api/v1/todos?page=1&pageSize=1&search=paged&sortColumn=description", TestContext.Current.CancellationToken);

        // Assert
        response.EnsureSuccessStatusCode();
        PagedTodos page = await ReadDataAsync<PagedTodos>(response);
        page.Items.ShouldHaveSingleItem().Description.ShouldBe("Paged todo 1");
        page.TotalCount.ShouldBe(2);
        page.HasNextPage.ShouldBeTrue();
    }

    [Fact]
    public async Task GetTodos_Should_ListNewestFirst_ByDefault()
    {
        // Arrange
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);
        await CreateTodoAsync("Ordered first");
        await CreateTodoAsync("Ordered second");
        await CreateTodoAsync("Ordered third");

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync("api/v1/todos?search=ordered", TestContext.Current.CancellationToken);

        // Assert
        PagedTodos page = await ReadDataAsync<PagedTodos>(response);
        page.Items.Select(todo => todo.Description).ShouldBe(["Ordered third", "Ordered second", "Ordered first"]);
    }

    // The total is counted only when the page cannot tell it: a full page, or one past the end.
    [Theory]
    [InlineData("counted", 1, 2, 2, 3, true)]
    [InlineData("counted", 2, 2, 1, 3, false)]
    [InlineData("counted", 1, 5, 3, 3, false)]
    [InlineData("counted", 3, 2, 0, 3, false)]
    [InlineData("counted", int.MaxValue, 100, 0, 3, false)]
    [InlineData("nothing-matches", 1, 10, 0, 0, false)]
    public async Task GetTodos_Should_ReportTheTotal_OnAnyPage(
        string search,
        int pageNumber,
        int pageSize,
        int expectedItems,
        int expectedTotal,
        bool expectedHasNextPage)
    {
        // Arrange
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);
        await CreateTodoAsync("Counted 1");
        await CreateTodoAsync("Counted 2");
        await CreateTodoAsync("Counted 3");

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync(
            $"api/v1/todos?search={search}&page={pageNumber}&pageSize={pageSize}",
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        PagedTodos page = await ReadDataAsync<PagedTodos>(response);
        page.Items.Count.ShouldBe(expectedItems);
        page.TotalCount.ShouldBe(expectedTotal);
        page.HasNextPage.ShouldBe(expectedHasNextPage);
    }

    [Fact]
    public async Task GetTodos_Should_ReturnBadRequest_WhenPageSizeIsOutOfRange()
    {
        // Arrange
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync("api/v1/todos?page=0&pageSize=1000", TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // A number or a list of names would otherwise sort by another field without a word ("description,dueDate" is
    // Priority).
    [Theory]
    [InlineData("7", HttpStatusCode.BadRequest)]
    [InlineData("description,dueDate", HttpStatusCode.BadRequest)]
    [InlineData("dueDate", HttpStatusCode.OK)]
    public async Task GetTodos_Should_AcceptOnlyTheNamesOfTheSortFields(string sortColumn, HttpStatusCode expected)
    {
        // Arrange
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync(
            $"api/v1/todos?sortColumn={Uri.EscapeDataString(sortColumn)}",
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(expected);
    }

    private async Task<Guid> CreateTodoAsync(string description)
    {
        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("api/v1/todos", new { description, priority = 1 });

        response.EnsureSuccessStatusCode();

        return await ReadDataAsync<Guid>(response);
    }

    private async Task<HttpResponseMessage> PostTodoAsync(object request, string idempotencyKey, HttpClient? client = null)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/v1/todos")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Add("Idempotency-Key", idempotencyKey);

        return await (client ?? HttpClient).SendAsync(message, TestContext.Current.CancellationToken);
    }
}
