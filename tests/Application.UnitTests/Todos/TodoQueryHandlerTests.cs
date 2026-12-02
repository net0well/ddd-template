using Application.Todos;
using Application.Todos.Get;
using Application.Todos.GetById;
using Application.UnitTests.Abstractions;
using Domain.Todos;
using SharedKernel.Pagination;
using SharedKernel.Results;

namespace Application.UnitTests.Todos;

public sealed class TodoQueryHandlerTests : BaseHandlerTest
{
    private readonly ITodoItemsRepository _todoItems = Substitute.For<ITodoItemsRepository>();

    [Fact]
    public async Task GetById_Should_ReturnNotFound_WhenTodoDoesNotExist()
    {
        // Arrange
        var handler = new GetTodoByIdQueryHandler(_todoItems, UserContext, CreateCache());
        var query = new GetTodoByIdQuery(Guid.CreateVersion7());

        // Act
        CommandResult<TodoResponse> result = await handler.Handle(query, CancellationToken.None);

        // Assert
        result.Notifications.ShouldHaveSingleItem().ShouldBe(TodoItemErrors.NotFound(query.TodoItemId));
    }

    [Fact]
    public async Task GetById_Should_ServeTheSecondCallFromCache()
    {
        // Arrange
        var todoItem = TodoItem.Create(CurrentUserId, "Cached", Priority.Low, null, []);
        _todoItems.GetByIdAsync(todoItem.Id, CurrentUserId, Arg.Any<CancellationToken>()).Returns(todoItem);
        var handler = new GetTodoByIdQueryHandler(_todoItems, UserContext, CreateCache());

        // Act
        await handler.Handle(new GetTodoByIdQuery(todoItem.Id), CancellationToken.None);
        CommandResult<TodoResponse> result =
            await handler.Handle(new GetTodoByIdQuery(todoItem.Id), CancellationToken.None);

        // Assert
        result.Data!.Description.ShouldBe("Cached");
        await _todoItems.Received(1).GetByIdAsync(todoItem.Id, CurrentUserId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Get_Should_ScopeTheSearchToTheCurrentUser_AndMapThePage()
    {
        // Arrange
        var todoItem = TodoItem.Create(CurrentUserId, "Listed", Priority.Top, null, []);
        _todoItems.SearchAsync(Arg.Any<TodoItemSearchCriteria>(), Arg.Any<CancellationToken>())
            .Returns(new PagedList<TodoItem>([todoItem], 1, 10, 1));
        var handler = new GetTodosQueryHandler(_todoItems, UserContext);

        // Act
        CommandResult<PagedList<TodoResponse>> result = await handler.Handle(
            new GetTodosQuery("list", "priority", "desc", 1, 10),
            CancellationToken.None);

        // Assert
        result.Data!.Items.ShouldHaveSingleItem().Priority.ShouldBe(Priority.Top);
        await _todoItems.Received(1).SearchAsync(
            new TodoItemSearchCriteria(CurrentUserId, "list", TodoItemSortField.Priority, true, 1, 10),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null, null, TodoItemSortField.CreatedAt, true)]
    [InlineData("createdAt", null, TodoItemSortField.CreatedAt, true)]
    [InlineData("description", null, TodoItemSortField.Description, false)]
    [InlineData("dueDate", null, TodoItemSortField.DueDate, false)]
    [InlineData("priority", "", TodoItemSortField.Priority, false)]
    [InlineData(null, "asc", TodoItemSortField.CreatedAt, false)]
    [InlineData("description", "DESC", TodoItemSortField.Description, true)]
    public async Task Get_Should_ListNewestFirst_UnlessAnotherOrderIsAsked(
        string? sortColumn,
        string? sortOrder,
        TodoItemSortField expectedField,
        bool expectedDescending)
    {
        // Arrange
        _todoItems.SearchAsync(Arg.Any<TodoItemSearchCriteria>(), Arg.Any<CancellationToken>())
            .Returns(new PagedList<TodoItem>([], 1, 10, 0));
        var handler = new GetTodosQueryHandler(_todoItems, UserContext);

        // Act
        await handler.Handle(new GetTodosQuery(null, sortColumn, sortOrder, 1, 10), CancellationToken.None);

        // Assert
        await _todoItems.Received(1).SearchAsync(
            Arg.Is<TodoItemSearchCriteria>(c => c.SortBy == expectedField && c.SortDescending == expectedDescending),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("7")]
    [InlineData("description,dueDate")]
    public async Task Get_Should_ListNewestFirst_WhenTheSortColumnIsNotTheNameOfAField(string sortColumn)
    {
        // Arrange
        _todoItems.SearchAsync(Arg.Any<TodoItemSearchCriteria>(), Arg.Any<CancellationToken>())
            .Returns(new PagedList<TodoItem>([], 1, 10, 0));
        var handler = new GetTodosQueryHandler(_todoItems, UserContext);

        // Act
        await handler.Handle(new GetTodosQuery(null, sortColumn, null, 1, 10), TestContext.Current.CancellationToken);

        // Assert
        await _todoItems.Received(1).SearchAsync(
            Arg.Is<TodoItemSearchCriteria>(c => c.SortBy == TodoItemSortField.CreatedAt && c.SortDescending),
            Arg.Any<CancellationToken>());
    }
}
