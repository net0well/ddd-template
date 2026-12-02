using System.Net;
using System.Security.Claims;
using System.Text;
using Infrastructure.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace IntegrationTests.Authentication;

public sealed class AccessTokenTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    // Every request carries the token, and it can be decoded by anyone who sees it: no personal data beyond the id.
    [Fact]
    public async Task AccessToken_Should_NotCarryTheEmail()
    {
        // Arrange
        string email = UniqueEmail();
        Guid userId = await RegisterUserAsync(email);

        // Act
        AccessTokens tokens = await LoginAsync(email);

        // Assert
        JsonWebToken token = new JsonWebTokenHandler().ReadJsonWebToken(tokens.AccessToken);
        token.Subject.ShouldBe(userId.ToString());
        token.Claims.ShouldNotContain(claim => claim.Type == JwtRegisteredClaimNames.Email);
        token.Claims.ShouldNotContain(claim => claim.Value.Contains(email, StringComparison.OrdinalIgnoreCase));
    }

    // Instances never share a perfect clock: a token issued by one whose clock is a little ahead must work on the
    // others at once, while a token from the future beyond the tolerance is still refused.
    [Theory]
    [InlineData(2, HttpStatusCode.OK)]
    [InlineData(120, HttpStatusCode.Unauthorized)]
    public async Task AccessToken_Should_TolerateASmallClockDifferenceBetweenInstances(int secondsAhead, HttpStatusCode expected)
    {
        // Arrange
        Guid userId = await RegisterUserAsync(UniqueEmail());
        Authenticate(IssueToken(userId, issuedAtUtc: DateTime.UtcNow.AddSeconds(secondsAhead)));

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync("api/v1/todos", TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(expected);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("301")]
    public async Task Startup_Should_Fail_WhenTheClockSkewIsOutOfRange(string clockSkewInSeconds)
    {
        // Arrange
        await using WebApplicationFactory<Program> instance = Factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Jwt:ClockSkewInSeconds", clockSkewInSeconds));

        // Act
        Exception exception = Should.Throw<Exception>(() => instance.CreateClient());

        // Assert
        exception.GetBaseException().ShouldBeOfType<OptionsValidationException>().Message
            .ShouldContain(nameof(JwtOptions.ClockSkewInSeconds));
    }

    // Signed with the test settings, as another instance of the API would.
    private string IssueToken(Guid userId, DateTime issuedAtUtc)
    {
        JwtOptions jwt = Factory.Services.GetRequiredService<IOptions<JwtOptions>>().Value;

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.CreateVersion7().ToString())
            ]),
            IssuedAt = issuedAtUtc,
            NotBefore = issuedAtUtc,
            Expires = issuedAtUtc.AddMinutes(jwt.ExpirationInMinutes),
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Secret)),
                SecurityAlgorithms.HmacSha256)
        });
    }
}
