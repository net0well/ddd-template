using System.Text.Json;
using Infrastructure.Todos;

namespace IntegrationTests.Persistence;

/// <summary>Runs alone: its tests switch the time zone of the whole process.</summary>
[CollectionDefinition(nameof(LocalTimeZoneCollection), DisableParallelization = true)]
public sealed class LocalTimeZoneCollection;

/// <summary>
/// The conversion of a due date to the UTC value PostgreSQL stores, on a server three hours behind UTC. CI and
/// containers run in UTC, where a local value labelled UTC instead of converted looks right.
/// </summary>
[Collection(nameof(LocalTimeZoneCollection))]
public sealed class DueDateConversionTests : IDisposable
{
    private const string TimeZoneVariable = "TZ";

    private readonly string? _originalTimeZone = Environment.GetEnvironmentVariable(TimeZoneVariable);

    public DueDateConversionTests()
    {
        // Linux and macOS read the local time zone from TZ; Windows ignores it and keeps the machine's own.
        Environment.SetEnvironmentVariable(TimeZoneVariable, "America/Sao_Paulo");
        TimeZoneInfo.ClearCachedData();
    }

    [Fact]
    public void ToUtc_Should_KeepTheInstant_OfALocalValue()
    {
        // Arrange: System.Text.Json reads a due date sent with an offset as the same instant in the server's local time
        DateTime dueDate = JsonSerializer.Deserialize<DateTime>("\"2030-12-24T10:00:00-03:00\"");

        // Act
        DateTime? stored = TodoItemConfiguration.ToUtc(dueDate);

        // Assert
        dueDate.Kind.ShouldBe(DateTimeKind.Local);
        stored.ShouldBe(dueDate.ToUniversalTime());
        stored.ShouldBe(new DateTime(2030, 12, 24, 13, 0, 0, DateTimeKind.Utc));
        stored.ShouldNotBeNull().Kind.ShouldBe(DateTimeKind.Utc);
    }

    [Fact]
    public void ToUtc_Should_TakeAValueWithoutAZone_AsUtc()
    {
        // Arrange: sent as "2030-12-24T10:00:00", with no offset
        var dueDate = new DateTime(2030, 12, 24, 10, 0, 0, DateTimeKind.Unspecified);

        // Act
        DateTime? stored = TodoItemConfiguration.ToUtc(dueDate);

        // Assert
        stored.ShouldBe(new DateTime(2030, 12, 24, 10, 0, 0, DateTimeKind.Utc));
        stored.ShouldNotBeNull().Kind.ShouldBe(DateTimeKind.Utc);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(TimeZoneVariable, _originalTimeZone);
        TimeZoneInfo.ClearCachedData();
    }
}
