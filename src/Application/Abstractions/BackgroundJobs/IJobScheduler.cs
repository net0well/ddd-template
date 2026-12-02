using Application.Abstractions.Messaging;

namespace Application.Abstractions.BackgroundJobs;

/// <summary>
/// Runs a command in the background, with retries, through its regular handler. Implemented with Hangfire
/// in the Jobs project.
/// </summary>
/// <remarks>
/// <para>
/// Use it for slow or unreliable side effects (e-mail, external APIs). The command is serialized: keep it
/// to ids and values.
/// </para>
/// <para>
/// A failed result fails the job. It is retried, with Hangfire's backoff, only when every notification is a
/// <c>Failure</c> or a <c>Conflict</c>, which a new attempt may clear; invalid input, a broken rule or a missing
/// resource fails it at once (<c>PermanentJobFailureException</c>), since every attempt would fail the same way. An
/// exception thrown by the handler is retried.
/// </para>
/// <para>
/// In Application, only domain event handlers use it (an architecture test enforces it). Hangfire stores the job
/// through its own connection, outside the transaction of the use case: enqueued by a command handler, a job could
/// run for a change that is then rolled back, or be lost if the process stops right after the commit. Raise a domain
/// event instead: the outbox saves it with the change and delivers it to an <c>IDomainEventHandler</c>, which enqueues
/// the job.
/// </para>
/// </remarks>
public interface IJobScheduler
{
    /// <returns>The job id.</returns>
    string Enqueue<TCommand>(TCommand command)
        where TCommand : ICommand;

    /// <returns>The job id.</returns>
    string Schedule<TCommand>(TCommand command, TimeSpan delay)
        where TCommand : ICommand;
}
