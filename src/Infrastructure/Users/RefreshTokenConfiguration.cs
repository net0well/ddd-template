using Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Users;

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> builder)
    {
        builder.HasKey(refreshToken => refreshToken.Id);
        builder.Property(refreshToken => refreshToken.Id).ValueGeneratedNever();

        builder.Property(refreshToken => refreshToken.TokenHash)
            .HasMaxLength(RefreshToken.TokenHashMaxLength)
            .IsRequired();

        // Two concurrent rotations of the same token cannot both succeed: like every aggregate, the token is
        // protected by the xmin concurrency token mapped in ApplicationDbContext.
        builder.HasIndex(refreshToken => refreshToken.TokenHash).IsUnique();

        builder.HasOne<User>().WithMany().HasForeignKey(refreshToken => refreshToken.UserId);

        // For the daily purge of expired tokens, which would otherwise read the whole table.
        builder.HasIndex(refreshToken => refreshToken.ExpiresOnUtc);
    }
}
