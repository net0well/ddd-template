using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Idempotency;

internal sealed class IdempotencyKeyConfiguration : IEntityTypeConfiguration<IdempotencyKey>
{
    /// <summary>Also used by the claim, which is raw SQL.</summary>
    public const string TableName = "idempotency_keys";

    public const int HashLength = 64;

    public void Configure(EntityTypeBuilder<IdempotencyKey> builder)
    {
        builder.ToTable(TableName);

        builder.HasKey(key => key.Key);
        builder.Property(key => key.Key).HasMaxLength(HashLength);
        builder.Property(key => key.RequestHash).HasMaxLength(HashLength).IsRequired();

        // Not jsonb: jsonb reorders the properties, and the replay must be byte for byte the original response.
        builder.Property(key => key.ResponseBody).HasColumnType("text");
        builder.Property(key => key.Location).HasMaxLength(2048);

        // Used by the retention cleanup.
        builder.HasIndex(key => key.CreatedOnUtc);
    }
}
