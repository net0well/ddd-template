using Application.Abstractions.Data;
using Domain.Todos;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel.Pagination;

namespace IntegrationTests.Persistence;

/// <summary>
/// The contract of a repository: what it loads is saved when changed; what it lists is only read.
/// </summary>
public sealed class TodoItemsRepositoryTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    [Fact]
    public async Task GetById_Should_LoadTheItem_SoThatTheUnitOfWorkSavesWhatChanges()
    {
        // Arrange
        (Guid userId, Guid todoId) = await CreatePersistedTodoAsync();

        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            TodoItem todoItem = (await Repository(scope).GetByIdAsync(todoId, userId, TestContext.Current.CancellationToken))
                .ShouldNotBeNull();

            // Act
            todoItem.UpdateDescription("Changed after loading");
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Assert
        (await ReloadAsync(todoId, userId)).Description.ShouldBe("Changed after loading");
    }

    [Fact]
    public async Task Search_Should_ReturnItemsForReadingOnly_WhoseChangesAreNotSaved()
    {
        // Arrange
        (Guid userId, Guid todoId) = await CreatePersistedTodoAsync();

        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            PagedList<TodoItem> page = await Repository(scope).SearchAsync(
                new TodoItemSearchCriteria(userId, null, TodoItemSortField.CreatedAt, SortDescending: true, Page: 1, PageSize: 10),
                TestContext.Current.CancellationToken);

            // Act
            page.Items.ShouldHaveSingleItem().UpdateDescription("Changed in a listing");
            int written = await scope.ServiceProvider.GetRequiredService<IUnitOfWork>()
                .SaveChangesAsync(TestContext.Current.CancellationToken);

            // Assert
            written.ShouldBe(0);
        }

        (await ReloadAsync(todoId, userId)).Description.ShouldBe("Persisted");
    }

    private static ITodoItemsRepository Repository(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<ITodoItemsRepository>();

    private async Task<(Guid UserId, Guid TodoId)> CreatePersistedTodoAsync()
    {
        Guid userId = await RegisterUserAsync(UniqueEmail());

        using IServiceScope scope = Factory.Services.CreateScope();
        var todoItem = TodoItem.Create(userId, "Persisted", Priority.Low, null, []);
        Repository(scope).Add(todoItem);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);

        return (userId, todoItem.Id);
    }

    private async Task<TodoItem> ReloadAsync(Guid todoId, Guid userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        return (await Repository(scope).GetByIdAsync(todoId, userId, TestContext.Current.CancellationToken)).ShouldNotBeNull();
    }
}
