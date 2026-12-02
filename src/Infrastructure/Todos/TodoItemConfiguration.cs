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

        builder.Property(t => t.DueDate)
            .HasConversion(d => d != null ? DateTime.SpecifyKind(d.Value, DateTimeKind.Utc) : d, v => v);

        builder.HasOne<User>().WithMany().HasForeignKey(t => t.UserId);

        // The list of a user in the default order (newest first) and its pages come straight from this index, with
        // no sort. It also serves every lookup by user, so there is no separate index on user_id.
        builder.HasIndex(t => new { t.UserId, t.CreatedOnUtc, t.Id });
    }
}
