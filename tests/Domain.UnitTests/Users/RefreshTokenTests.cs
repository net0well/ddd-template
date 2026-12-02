using Domain.Users;

namespace Domain.UnitTests.Users;

public sealed class RefreshTokenTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly DateTime UtcNow = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    [Fact]
    public void Issue_Should_CreateAnActiveToken()
    {
        // Act
        var token = RefreshToken.Issue(UserId, "hash", UtcNow, Lifetime);

        // Assert
        token.IsActive(UtcNow).ShouldBeTrue();
        token.ExpiresOnUtc.ShouldBe(UtcNow + Lifetime);
    }

    [Fact]
    public void IsActive_Should_BeFalse_OnceExpired()
    {
        // Arrange
        var token = RefreshToken.Issue(UserId, "hash", UtcNow, Lifetime);

        // Act & Assert
        token.IsActive(UtcNow + Lifetime).ShouldBeFalse();
    }

    [Fact]
    public void Rotate_Should_RevokeTheTokenAndLinkItToTheReplacement()
    {
        // Arrange
        var token = RefreshToken.Issue(UserId, "old-hash", UtcNow, Lifetime);

        // Act
        RefreshToken replacement = token.Rotate("new-hash", UtcNow.AddHours(1), Lifetime);

        // Assert
        token.IsRevoked.ShouldBeTrue();
        token.ReplacedByTokenId.ShouldBe(replacement.Id);
        replacement.UserId.ShouldBe(UserId);
        replacement.TokenHash.ShouldBe("new-hash");
        replacement.IsActive(UtcNow.AddHours(1)).ShouldBeTrue();
    }

    [Fact]
    public void Rotate_Should_Throw_WhenTheTokenIsNotActive()
    {
        // Arrange
        var token = RefreshToken.Issue(UserId, "hash", UtcNow, Lifetime);
        token.Revoke(UtcNow);

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => token.Rotate("new-hash", UtcNow, Lifetime));
    }

    [Fact]
    public void WasRotatedWithin_Should_BeTrue_OnlyInsideTheWindowAfterARotation()
    {
        // Arrange
        var token = RefreshToken.Issue(UserId, "hash", UtcNow, Lifetime);
        token.Rotate("new-hash", UtcNow, Lifetime);
        var window = TimeSpan.FromSeconds(30);

        // Act & Assert
        token.WasRotatedWithin(window, UtcNow.AddSeconds(30)).ShouldBeTrue();
        token.WasRotatedWithin(window, UtcNow.AddSeconds(31)).ShouldBeFalse();
    }

    [Fact]
    public void WasRotatedWithin_Should_BeFalse_ForARevokedToken()
    {
        // Arrange
        var token = RefreshToken.Issue(UserId, "hash", UtcNow, Lifetime);
        token.Revoke(UtcNow);

        // Act & Assert
        token.WasRotatedWithin(TimeSpan.FromMinutes(1), UtcNow).ShouldBeFalse();
    }

    // Only a rotated token presented again is taken for a stolen one; a logout revokes without rotating.
    [Fact]
    public void WasRotated_Should_BeTrue_OnlyForARotatedToken()
    {
        // Arrange
        var rotated = RefreshToken.Issue(UserId, "rotated", UtcNow, Lifetime);
        rotated.Rotate("new-hash", UtcNow, Lifetime);
        var revoked = RefreshToken.Issue(UserId, "revoked", UtcNow, Lifetime);
        revoked.Revoke(UtcNow);

        // Act & Assert
        rotated.WasRotated.ShouldBeTrue();
        revoked.WasRotated.ShouldBeFalse();
        RefreshToken.Issue(UserId, "active", UtcNow, Lifetime).WasRotated.ShouldBeFalse();
    }

    [Fact]
    public void Revoke_Should_KeepTheFirstRevocationDate()
    {
        // Arrange
        var token = RefreshToken.Issue(UserId, "hash", UtcNow, Lifetime);

        // Act
        token.Revoke(UtcNow);
        token.Revoke(UtcNow.AddHours(1));

        // Assert
        token.RevokedOnUtc.ShouldBe(UtcNow);
    }
}
