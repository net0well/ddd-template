using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Outbox;

internal sealed class OutboxMessageConsumerConfiguration : IEntityTypeConfiguration<OutboxMessageConsumer>
{
    public void Configure(EntityTypeBuilder<OutboxMessageConsumer> builder)
    {
        builder.ToTable("outbox_message_consumers");

        builder.HasKey(consumer => new { consumer.OutboxMessageId, consumer.Handler });
        builder.Property(consumer => consumer.Handler).HasMaxLength(OutboxMessageConfiguration.TypeMaxLength);

        builder.HasOne<OutboxMessage>()
            .WithMany()
            .HasForeignKey(consumer => consumer.OutboxMessageId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
