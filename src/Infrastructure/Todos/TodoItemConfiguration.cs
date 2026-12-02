using Domain.Todos;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Todos;

internal sealed class TodoItemConfiguration : IEntityTypeConfiguration<TodoItem>
{
    public void Configure(EntityTypeBuilder<TodoItem> builder)
    {
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();

        builder.Property(t => t.Description).HasMaxLength(TodoItem.DescriptionMaxLength).IsRequired();

        // Read-only collection backed by a private field: it must be mapped explicitly.
        builder.Property(t => t.Labels).IsRequired();

        builder.Property(t => t.DueDate).HasConversion(dueDate => ToUtc(dueDate), dueDate => dueDate);

        builder.HasOne<User>().WithMany().HasForeignKey(t => t.UserId);

        // The list of a user in the default order (newest first) and its pages come straight from this index, with
        // no sort. It also serves every lookup by user, so there is no separate index on user_id.
        builder.HasIndex(t => new { t.UserId, t.CreatedOnUtc, t.Id });
    }

    /// <summary>The instant of a due date in UTC, the only kind Npgsql writes to a <c>timestamptz</c> column.</summary>
    /// <remarks>
    /// System.Text.Json reads <c>"2030-12-24T10:00:00-03:00"</c> as the same instant in the server's local time
    /// (Kind=Local): it is converted, since labelling it UTC would move it by the server's offset. Only a value sent
    /// without an offset (Kind=Unspecified) is taken as UTC.
    /// </remarks>
    internal static DateTime? ToUtc(DateTime? value) =>
        value switch
        {
            { Kind: DateTimeKind.Local } local => local.ToUniversalTime(),
            { Kind: DateTimeKind.Unspecified } unspecified => DateTime.SpecifyKind(unspecified, DateTimeKind.Utc),
            _ => value
        };
}
