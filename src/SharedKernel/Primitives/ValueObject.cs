using System.Diagnostics.CodeAnalysis;
using SharedKernel.Notifications;

namespace SharedKernel.Primitives;

/// <summary>
/// Base for value objects: no identity, equality by value (<see cref="Equals(object)"/>, <c>==</c> and <c>!=</c>).
/// </summary>
public abstract class ValueObject : Notifiable
{
    // Without these, == would silently compare references, unlike Equals.
    [SuppressMessage(
        "Major Code Smell",
        "S3875:\"operator==\" should not be overloaded on reference types",
        Justification = "Value objects have value semantics: == compares by value, as it does for records.")]
    public static bool operator ==(ValueObject? left, ValueObject? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(ValueObject? left, ValueObject? right) => !(left == right);

    public override bool Equals(object? obj) =>
        obj is ValueObject other &&
        other.GetType() == GetType() &&
        GetEqualityComponents().SequenceEqual(other.GetEqualityComponents());

    public override int GetHashCode()
    {
        var hash = new HashCode();

        foreach (object? component in GetEqualityComponents())
        {
            hash.Add(component);
        }

        return hash.ToHashCode();
    }

    protected abstract IEnumerable<object?> GetEqualityComponents();
}
