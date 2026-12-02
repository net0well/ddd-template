using Application.Abstractions.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using SharedKernel.DependencyInjection;
using SharedKernel.Results;

namespace Infrastructure.Database;

internal sealed class UnitOfWork(ApplicationDbContext context) : IUnitOfWork, IInjectScoped
{
    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new DataConflictException("Os dados foram alterados por outra requisição. Recarregue e tente novamente.", exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new DataConflictException("Os dados conflitam com um registro existente.", exception);
        }
    }

    // Domain events are outbox rows saved in the same transaction: a rollback discards them too.
    public async Task<TResult> ExecuteInTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default)
        where TResult : CommandResult
    {
        ArgumentNullException.ThrowIfNull(operation);

        if (context.Database.CurrentTransaction is not null)
        {
            return await operation(cancellationToken);
        }

        // EF Core requires the execution strategy around a user transaction, but this unit of work does not support
        // connection retries (EnableRetryOnFailure) as written. A retrying strategy replays the delegate on the same
        // DbContext, which keeps the state of the failed attempt: what was saved before the failure is tracked as
        // unchanged and its domain events have already left the aggregates, so the replay would commit only part of
        // the use case. Supporting retries needs a fresh DbContext (and a fresh run of the use case) per attempt.
        IExecutionStrategy strategy = context.Database.CreateExecutionStrategy();

        try
        {
            return await strategy.ExecuteAsync(
                async token =>
                {
                    await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(token);

                    TResult result = await operation(token);

                    if (result.Success)
                    {
                        await transaction.CommitAsync(token);
                    }
                    else
                    {
                        await transaction.RollbackAsync(token);

                        // Entities saved inside the rolled-back transaction would look persisted otherwise.
                        context.ChangeTracker.Clear();
                    }

                    return result;
                },
                cancellationToken);
        }
        catch
        {
            context.ChangeTracker.Clear();
            throw;
        }
    }
}
