using Application.Abstractions.Mail;
using Application.Users.SendWelcomeEmail;
using Domain.Users;
using SharedKernel.Results;

namespace Application.UnitTests.Users;

public sealed class SendWelcomeEmailCommandHandlerTests
{
    private readonly IUsersRepository _users = Substitute.For<IUsersRepository>();
    private readonly IEmailSender _emailSender = Substitute.For<IEmailSender>();
    private readonly SendWelcomeEmailCommandHandler _handler;

    public SendWelcomeEmailCommandHandlerTests()
    {
        _handler = new SendWelcomeEmailCommandHandler(_users, _emailSender);
    }

    [Fact]
    public async Task Handle_Should_SendTheEmail_ToTheAddressOfTheStoredUser()
    {
        // Arrange: the job carries only the id; the address is read when it runs
        var user = User.Create(Email.Create("john@example.com"), "John", "Doe", "hash");
        _users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        // Act
        CommandResult result = await _handler.Handle(new SendWelcomeEmailCommand(user.Id), TestContext.Current.CancellationToken);

        // Assert
        result.Success.ShouldBeTrue();
        await _emailSender.Received(1).SendAsync("john@example.com", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_Should_FailAsNotFound_WithoutSending_WhenTheUserNoLongerExists()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        _users.GetByIdAsync(userId, Arg.Any<CancellationToken>()).Returns((User?)null);

        // Act
        CommandResult result = await _handler.Handle(new SendWelcomeEmailCommand(userId), TestContext.Current.CancellationToken);

        // Assert: NotFound fails the job at once, without retries (no attempt can bring the user back)
        result.Notifications.ShouldHaveSingleItem().ShouldBe(UserErrors.NotFound(userId));
        await _emailSender.DidNotReceiveWithAnyArgs().SendAsync(default!, default!, default!, TestContext.Current.CancellationToken);
    }
}
