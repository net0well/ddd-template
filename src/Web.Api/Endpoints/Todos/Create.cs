using Application.Abstractions.Messaging;
using Application.Todos.Create;
using Domain.Todos;
using SharedKernel.Results;
using Web.Api.Extensions;

namespace Web.Api.Endpoints.Todos;

internal sealed class Create : IEndpoint
{
    public sealed record Request(string Description, DateTime? DueDate, List<string>? Labels, Priority Priority);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("todos", async (
            Request request,
            ICommandHandler<CreateTodoCommand, Guid> handler,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var command = new CreateTodoCommand(request.Description, request.DueDate, request.Labels ?? [], request.Priority);

            CommandResult<Guid> result = await handler.Handle(command, cancellationToken);

            return result.ToCreatedHttpResult(httpContext, GetById.RouteName, id => new { id });
        })
        .WithTags(Tags.Todos)
        .WithIdempotency()
        .WithName("CreateTodo")
        .WithSummary("Create a to-do item")
        .WithDescription("Creates an item for the current user. `labels`: up to 10, 50 characters each; `dueDate` cannot be in the past.")
        .ProducesCommandResult<Guid>(StatusCodes.Status201Created)
        .ProducesErrors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound)
        .RequireAuthorization();
    }
}
