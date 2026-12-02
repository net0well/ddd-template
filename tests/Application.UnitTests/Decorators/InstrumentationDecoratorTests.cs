using System.Diagnostics;
using System.Diagnostics.Metrics;
using Application.Abstractions.Data;
using Application.Abstractions.Decorators;
using Application.Abstractions.Diagnostics;
using Application.Abstractions.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SharedKernel.Notifications;
using SharedKernel.Results;

namespace Application.UnitTests.Decorators;

public sealed class InstrumentationDecoratorTests : IDisposable
{
    private readonly TestMeterFactory _meterFactory = new();
    private readonly ICommandHandler<InstrumentedCommand> _innerHandler = Substitute.For<ICommandHandler<InstrumentedCommand>>();
    private readonly List<Activity> _activities = [];
    private readonly List<(double Seconds, Dictionary<string, object?> Tags)> _measurements = [];
    private readonly ActivityListener _activityListener;
    private readonly MeterListener _meterListener;

    public InstrumentationDecoratorTests()
    {
        _activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ApplicationDiagnostics.ActivitySourceName,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.DisplayName == nameof(InstrumentedCommand))
                {
                    lock (_activities)
                    {
                        _activities.Add(activity);
                    }
                }
            }
        };
        ActivitySource.AddActivityListener(_activityListener);

        _meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                // Only the meters of this test's factory: other tests may run in parallel.
                if (ReferenceEquals(instrument.Meter.Scope, _meterFactory))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            }
        };
        _meterListener.SetMeasurementEventCallback<double>((_, value, tags, _) =>
            _measurements.Add((value, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value))));
        _meterListener.Start();
    }

    [Fact]
    public async Task Instrumentation_Should_TraceAndMeasureARejectedRequest()
    {
        // Arrange
        _innerHandler.Handle(Arg.Any<InstrumentedCommand>(), Arg.Any<CancellationToken>())
            .Returns(CommandResult.Fail(Notification.Validation("Name", "Inválido.")));

        // Act
        CommandResult result = await CreateDecorator().Handle(new InstrumentedCommand(), CancellationToken.None);

        // Assert
        result.Success.ShouldBeFalse();

        Activity activity = _activities.ShouldHaveSingleItem();
        activity.GetTagItem("request.kind").ShouldBe("command");
        activity.GetTagItem("request.outcome").ShouldBe("rejected");
        activity.Status.ShouldBe(ActivityStatusCode.Unset);

        (double seconds, Dictionary<string, object?> tags) = _measurements.ShouldHaveSingleItem();
        seconds.ShouldBeGreaterThanOrEqualTo(0);
        tags["request.name"].ShouldBe(nameof(InstrumentedCommand));
        tags["request.outcome"].ShouldBe("rejected");
    }

    [Fact]
    public async Task Instrumentation_Should_RecordTheException_AndRethrowIt()
    {
        // Arrange
        _innerHandler.Handle(Arg.Any<InstrumentedCommand>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<CommandResult>(new InvalidOperationException("boom")));

        // Act & Assert
        await Should.ThrowAsync<InvalidOperationException>(
            () => CreateDecorator().Handle(new InstrumentedCommand(), CancellationToken.None));

        _activities.ShouldHaveSingleItem().Status.ShouldBe(ActivityStatusCode.Error);
        _measurements.ShouldHaveSingleItem().Tags["request.outcome"].ShouldBe("exception");
    }

    [Fact]
    public async Task Instrumentation_Should_RecordAConflict_AsRejected_WithoutAnError()
    {
        // Arrange: another request changed the same data first, an expected 409 ("reload and try again")
        var logger = new StateCapturingLogger();
        _innerHandler.Handle(Arg.Any<InstrumentedCommand>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<CommandResult>(
                new DataConflictException("Alterado por outra requisição.", new InvalidOperationException())));

        // Act & Assert: rethrown untouched, for the caller to answer 409
        await Should.ThrowAsync<DataConflictException>(
            () => CreateDecorator(logger).Handle(new InstrumentedCommand(), TestContext.Current.CancellationToken));

        Activity activity = _activities.ShouldHaveSingleItem();
        activity.Status.ShouldBe(ActivityStatusCode.Unset);
        activity.GetTagItem("request.outcome").ShouldBe("rejected");
        _measurements.ShouldHaveSingleItem().Tags["request.outcome"].ShouldBe("rejected");
        logger.Entries.ShouldBeEmpty(); // logged once, by whoever answers it (the API's exception handler: 409)
    }

    [Fact]
    public async Task Instrumentation_Should_RecordACancelledRequest_WithoutAnError()
    {
        // Arrange: the client disconnects while the handler runs
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        _innerHandler.Handle(Arg.Any<InstrumentedCommand>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromCanceled<CommandResult>(cancellation.Token));

        // Act & Assert
        await Should.ThrowAsync<OperationCanceledException>(
            () => CreateDecorator().Handle(new InstrumentedCommand(), cancellation.Token));

        Activity activity = _activities.ShouldHaveSingleItem();
        activity.Status.ShouldBe(ActivityStatusCode.Unset);
        activity.GetTagItem("request.outcome").ShouldBe("cancelled");
        _measurements.ShouldHaveSingleItem().Tags["request.outcome"].ShouldBe("cancelled");
    }

    [Fact]
    public async Task Instrumentation_Should_TreatACancellationNobodyAskedFor_AsAnException()
    {
        // Arrange: an internal timeout, say — the caller did not cancel
        _innerHandler.Handle(Arg.Any<InstrumentedCommand>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<CommandResult>(new OperationCanceledException()));

        // Act & Assert
        await Should.ThrowAsync<OperationCanceledException>(
            () => CreateDecorator().Handle(new InstrumentedCommand(), CancellationToken.None));

        _activities.ShouldHaveSingleItem().Status.ShouldBe(ActivityStatusCode.Error);
        _measurements.ShouldHaveSingleItem().Tags["request.outcome"].ShouldBe("exception");
    }

    [Fact]
    public async Task Instrumentation_Should_LogSuccess_AtDebug_SinceTheRequestLogAlreadyRecordsIt()
    {
        // Arrange
        var logger = new StateCapturingLogger();
        _innerHandler.Handle(Arg.Any<InstrumentedCommand>(), Arg.Any<CancellationToken>()).Returns(CommandResult.Ok());

        // Act
        await CreateDecorator(logger).Handle(new InstrumentedCommand(), CancellationToken.None);

        // Assert
        logger.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Debug);
    }

    [Fact]
    public async Task Instrumentation_Should_LogTheNotifications_ForSerilogToKeepThemStructured()
    {
        // Arrange
        var logger = new StateCapturingLogger();
        var notification = Notification.Validation("Name", "Inválido.");
        _innerHandler.Handle(Arg.Any<InstrumentedCommand>(), Arg.Any<CancellationToken>())
            .Returns(CommandResult.Fail(notification));

        // Act
        await CreateDecorator(logger).Handle(new InstrumentedCommand(), CancellationToken.None);

        // Assert: the '@' prefix makes Serilog destructure the notifications (Key, Message, Type) instead of
        // writing their ToString()
        (LogLevel level, List<KeyValuePair<string, object?>> state) = logger.Entries.ShouldHaveSingleItem();
        level.ShouldBe(LogLevel.Warning);
        state.ShouldContain(pair => pair.Key == "@Notifications");
        state.Single(pair => pair.Key == "@Notifications").Value
            .ShouldBeAssignableTo<IEnumerable<Notification>>().ShouldHaveSingleItem().ShouldBe(notification);
    }

    public void Dispose()
    {
        _activityListener.Dispose();
        _meterListener.Dispose();
        _meterFactory.Dispose();
    }

    private InstrumentationDecorator.CommandBaseHandler<InstrumentedCommand> CreateDecorator(
        ILogger<InstrumentationDecorator.CommandBaseHandler<InstrumentedCommand>>? logger = null) =>
        new(
            _innerHandler,
            new ApplicationMetrics(_meterFactory),
            logger ?? NullLogger<InstrumentationDecorator.CommandBaseHandler<InstrumentedCommand>>.Instance);

    public sealed record InstrumentedCommand : ICommand;

    /// <summary>Keeps the structured state of each entry, as a logging provider such as Serilog receives it.</summary>
    private sealed class StateCapturingLogger : ILogger<InstrumentationDecorator.CommandBaseHandler<InstrumentedCommand>>
    {
        public List<(LogLevel Level, List<KeyValuePair<string, object?>> State)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (state is IReadOnlyList<KeyValuePair<string, object?>> values)
            {
                Entries.Add((logLevel, [.. values]));
            }
        }
    }

    private sealed class TestMeterFactory : IMeterFactory
    {
        private readonly List<Meter> _meters = [];

        public Meter Create(MeterOptions options)
        {
            options.Scope = this;

            var meter = new Meter(options);
            _meters.Add(meter);

            return meter;
        }

        public void Dispose()
        {
            foreach (Meter meter in _meters)
            {
                meter.Dispose();
            }

            _meters.Clear();
        }
    }
}
