using Application.Abstractions.Messaging;
using Hangfire;
using Jobs.Abstractions;
using SharedKernel.Results;

namespace Jobs.Commands;

/// <summary>
/// Runs a command enqueued through <c>IJobScheduler</c> with its regular (decorated) handler.
/// </summary>
/// <remarks>
/// There is no HTTP request here: a handler run by a job cannot use <c>IUserContext.UserId</c>, so a command meant
/// for the background carries the ids it needs. Its type and values are serialized into Hangfire's storage: renaming
/// or reshaping a command breaks the jobs still queued with the old one.
/// </remarks>
public sealed class CommandJob<TCommand>(ICommandHandler<TCommand> handler)
    where TCommand : ICommand
{
    [AutomaticRetry(Attempts = 5, ExceptOn = new[] { typeof(PermanentJobFailureException) })]
    public async Task ExecuteAsync(TCommand command, CancellationToken cancellationToken)
    {
        CommandResult result = await handler.Handle(command, cancellationToken);

        result.ThrowIfFailed(typeof(TCommand).Name);
    }
}
