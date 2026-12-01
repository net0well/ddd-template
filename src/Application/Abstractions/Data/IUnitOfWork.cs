using SharedKernel.Results;

namespace Application.Abstractions.Data;

/// <summary>
/// Transaction boundary of a use case. Repositories never save; the handler commits everything at once.
/// </summary>
public interface IUnitOfWork
{
    /// <summary>Persists all tracked changes atomically.</summary>
    /// <remarks>
    /// <para>
    /// Throws <see cref="InvalidOperationException"/> when any tracked aggregate has notifications — including one
    /// that a rejected operation left unchanged: the handler checks <c>IsValid</c> and returns the notifications
    /// instead of saving, so a rule that said no can never be reported as a success.
    /// </para>
    /// <para>
    /// Throws <see cref="DataConflictException"/> when an aggregate changed since it was read (optimistic
    /// concurrency) or the change conflicts with an existing record: 409, unless the handler can resolve it itself.
    /// </para>
    /// </remarks>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <paramref name="operation"/> in a transaction committed only if it returns a successful result.
    /// Domain events are dispatched after the commit. Nested calls join the open transaction.
    /// </summary>
    Task<TResult> ExecuteInTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default)
        where TResult : CommandResult;
}
