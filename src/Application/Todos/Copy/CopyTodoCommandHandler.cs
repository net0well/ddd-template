using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Todos;
using SharedKernel.Results;

namespace Application.Todos.Copy;

internal sealed class CopyTodoCommandHandler(
    ITodoItemsRepository todoItems,
    IUnitOfWork unitOfWork,
    IUserContext userContext)
    : ICommandHandler<CopyTodoCommand, Guid>
{
    public async Task<CommandResult<Guid>> Handle(CopyTodoCommand command, CancellationToken cancellationToken)
    {
        // Tracked, but left unchanged: saving writes only the copy.
        TodoItem? source = await todoItems.GetByIdAsync(command.TodoItemId, userContext.UserId, cancellationToken);

        if (source is null)
        {
            return CommandResult.Fail<Guid>(TodoItemErrors.NotFound(command.TodoItemId));
        }

        TodoItem copy = source.Copy();

        if (!copy.IsValid)
        {
            return CommandResult.Fail<Guid>(copy);
        }

        todoItems.Add(copy);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return CommandResult.Ok(copy.Id);
    }
}
