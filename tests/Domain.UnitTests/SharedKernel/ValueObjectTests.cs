using SharedKernel.Primitives;

namespace Domain.UnitTests.SharedKernel;

public sealed class ValueObjectTests
{
    [Fact]
    public void EqualityOperators_Should_CompareByValue()
    {
        // Arrange
        var point = new Point(1, 2);
        var samePoint = new Point(1, 2);
        var otherPoint = new Point(2, 1);

        // Act & Assert
        (point == samePoint).ShouldBeTrue();
        (point != samePoint).ShouldBeFalse();
        (point == otherPoint).ShouldBeFalse();
        (point != otherPoint).ShouldBeTrue();
    }

    [Fact]
    public void EqualityOperators_Should_AcceptNull()
    {
        // Arrange
        Point?[] values = [new Point(1, 2), null, null];

        // Act & Assert
        (values[0] == values[1]).ShouldBeFalse();
        (values[1] == values[0]).ShouldBeFalse();
        (values[1] != values[0]).ShouldBeTrue();
        (values[1] == values[2]).ShouldBeTrue();
    }

    private sealed class Point(int x, int y) : ValueObject
    {
        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield return x;
            yield return y;
        }
    }
}
