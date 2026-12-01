using Application.Abstractions.Messaging;
using Application.Todos;
using Application.Todos.GetById;
using SharedKernel.Results;
using Web.Api.Extensions;

namespace Web.Api.Endpoints.Todos;

internal sealed class GetById : IEndpoint
{
    /// <summary>Also the <c>Location</c> target of the endpoints that create an item.</summary>
    public const string RouteName = "GetTodoById";

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("todos/{id:guid}", async (
            Guid id,
            IQueryHandler<GetTodoByIdQuery, TodoResponse> handler,
            CancellationToken cancellationToken) =>
        {
            CommandResult<TodoResponse> result = await handler.Handle(new GetTodoByIdQuery(id), cancellationToken);

            return result.ToHttpResult();
        })
        .WithTags(Tags.Todos)
        .WithName(RouteName)
        .WithSummary("Get a to-do item")
        .ProducesCommandResult<TodoResponse>()
        .ProducesErrors(StatusCodes.Status404NotFound)
        .RequireAuthorization();
    }
}
