namespace Domain.Users;

/// <summary>
/// Repository of the <see cref="User"/> aggregate. Never saves: the unit of work commits what changed.
/// </summary>
public interface IUsersRepository
{
    /// <summary>Loads the user. What its methods change is saved by the unit of work.</summary>
    Task<User?> GetByIdAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Loads the user. What its methods change is saved by the unit of work.</summary>
    Task<User?> GetByEmailAsync(Email email, CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<bool> ExistsByEmailAsync(Email email, CancellationToken cancellationToken = default);

    void Add(User user);
}
