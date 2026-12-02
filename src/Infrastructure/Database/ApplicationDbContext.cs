using System.Diagnostics;
using Domain.Todos;
using Domain.Users;
using Infrastructure.Idempotency;
using Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SharedKernel.Events;
using SharedKernel.Notifications;
using SharedKernel.Primitives;

namespace Infrastructure.Database;

internal sealed class ApplicationDbContext(
    DbContextOptions<ApplicationDbContext> options,
    DomainEventSerializer domainEventSerializer,
    TimeProvider timeProvider)
    : DbContext(options)
{
    /// <summary>Shadow property mapped to PostgreSQL's <c>xmin</c> system column on every aggregate.</summary>
    internal const string ConcurrencyTokenProperty = "Version";

    public DbSet<User> Users => Set<User>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<TodoItem> TodoItems => Set<TodoItem>();

    internal DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    internal DbSet<OutboxMessageConsumer> OutboxMessageConsumers => Set<OutboxMessageConsumer>();

    internal DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();

    /// <summary>
    /// Saves the changes and, in the same transaction, the domain events they raised as outbox messages.
    /// </summary>
    /// <remarks>
    /// The other async overload delegates to this one, and the synchronous ones to <see cref="SaveChanges(bool)"/>:
    /// overriding these two puts every save under the same rules.
    /// </remarks>
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        PrepareSave();

        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <inheritdoc cref="SaveChangesAsync(bool, CancellationToken)"/>
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        PrepareSave();

        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schemas.Default);

        // Notifications are transient validation state, never persisted.
        modelBuilder.Ignore<Notification>();

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);

        MapAuditStamps(modelBuilder);
        MapConcurrencyTokens(modelBuilder);
    }

    // Get-only on the entity (the domain never sets them), so they are mapped here once for every IAuditable.
    private static void MapAuditStamps(ModelBuilder modelBuilder)
    {
        foreach (Type auditable in modelBuilder.Model.GetEntityTypes()
                     .Select(entityType => entityType.ClrType)
                     .Where(type => type.IsAssignableTo(typeof(IAuditable))))
        {
            EntityTypeBuilder entity = modelBuilder.Entity(auditable);

            entity.Property(nameof(IAuditable.CreatedOnUtc));
            entity.Property(nameof(IAuditable.CreatedBy));
            entity.Property(nameof(IAuditable.ModifiedOnUtc));
            entity.Property(nameof(IAuditable.ModifiedBy));
        }
    }

    // Optimistic concurrency on every aggregate through PostgreSQL's xmin system column (no real column is added):
    // an update or delete based on a stale read fails with DbUpdateConcurrencyException (409 through the unit of
    // work) instead of silently overwriting what another request saved in between.
    private static void MapConcurrencyTokens(ModelBuilder modelBuilder)
    {
        foreach (Type aggregate in modelBuilder.Model.GetEntityTypes()
                     .Select(entityType => entityType.ClrType)
                     .Where(type => type.IsAssignableTo(typeof(AggregateRoot))))
        {
            modelBuilder.Entity(aggregate)
                .Property<uint>(ConcurrencyTokenProperty)
                .HasColumnName("xmin")
                .HasColumnType("xid")
                .IsRowVersion();
        }
    }

    private void PrepareSave()
    {
        EnsureNoInvalidAggregateIsSaved();
        AddDomainEventsToOutbox();
    }

    // Safety net of the Notification pattern: a handler that forgot to check IsValid fails here instead of
    // persisting an inconsistent aggregate, or of reporting success for a change that a rule rejected. Every tracked
    // aggregate counts, unchanged ones included: a rejected change leaves the entity untouched but notified.
    private void EnsureNoInvalidAggregateIsSaved()
    {
        string[] invalid = [.. ChangeTracker.Entries<Entity>()
            .Where(entry => !entry.Entity.IsValid)
            .Select(entry => $"{entry.Entity.GetType().Name} {entry.Entity.Id}: {string.Join("; ", entry.Entity.Notifications)}")];

        if (invalid.Length > 0)
        {
            throw new InvalidOperationException(
                $"Refusing to save invalid aggregates (check IsValid before saving): {string.Join(" | ", invalid)}");
        }
    }

    private void AddDomainEventsToOutbox()
    {
        var domainEvents = new List<IDomainEvent>();

        foreach (AggregateRoot aggregate in ChangeTracker.Entries<AggregateRoot>().Select(entry => entry.Entity))
        {
            domainEvents.AddRange(aggregate.DomainEvents);
            aggregate.ClearDomainEvents();
        }

        if (domainEvents.Count == 0)
        {
            return;
        }

        DateTime utcNow = timeProvider.GetUtcNow().UtcDateTime;
        string? traceParent = Activity.Current?.Id;

        OutboxMessages.AddRange(domainEvents.Select(domainEvent =>
        {
            (string type, string content) = domainEventSerializer.Serialize(domainEvent);

            return new OutboxMessage
            {
                Id = Guid.CreateVersion7(),
                Type = type,
                Content = content,
                OccurredOnUtc = utcNow,
                TraceParent = traceParent
            };
        }));
    }
}
