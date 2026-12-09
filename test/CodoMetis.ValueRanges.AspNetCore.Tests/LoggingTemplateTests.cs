using CodoMetis.ValueRanges.Conventions.Tests;
using CodoMetis.ValueRanges.Core;
using Microsoft.Extensions.Logging;

namespace CodoMetis.ValueRanges.AspNetCore.Tests;

/// <summary>
/// What a logging template writes for each discovered type (#711): a range and a value set write their
/// literal, and a range set, which is a list of its ranges, writes its ranges joined by <c>", "</c>, because
/// <c>LogValuesFormatter</c> joins any sequence before it formats it. <c>set.ToString()</c> logs the literal.
/// </summary>
[TestClass]
public sealed class LoggingTemplateTests
{
    [TestMethod]
    public void EveryType_LogsAsTheDocsSay()
    {
        var failures = new List<string>();
        var checks   = 0;

        foreach (var (rangeType, elementType) in RangeProbes.AllRangeTypes())
            checks += Reflect.InvokeGeneric<int>(typeof(LoggingTemplateTests), nameof(Ranges), [rangeType, elementType], failures);
        foreach (var (setType, elementType) in SetProbes.AllSetTypes())
            checks += Reflect.InvokeGeneric<int>(typeof(LoggingTemplateTests), nameof(Sets), [setType, elementType], failures);

        Assert.IsGreaterThan(100, checks, "type discovery found too few types");
        Assert.IsEmpty(failures, string.Join('\n', failures));
    }

    [TestMethod]
    public void TheDocumentedExample()
    {
        var slots = RangeSet<Int32Range, int>.From([Int32Range.CreateFinite(1, 5), Int32Range.CreateFinite(7, 10)]);

        Assert.AreEqual("Booked [1,5], [7,10]", Logged("Booked {Slots}", slots));
        Assert.AreEqual("Booked ", Logged("Booked {Slots}", RangeSet<Int32Range, int>.Empty));
        Assert.AreEqual("Booked {[1,5],[7,10]}", Logged("Booked {Slots}", slots.ToString()));
    }

    private static int Ranges<TRange, T>(List<string> failures)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var checks = 0;
        var shapes = RangeProbes.Shapes<TRange, T>();

        foreach (var range in shapes)
            checks += Expect(failures, typeof(TRange).Name, range, range.ToString()!);

        foreach (var set in new[] { RangeSet<TRange, T>.Empty, RangeSet<TRange, T>.From([shapes[2]]), RangeSet<TRange, T>.From([TRange.Infinite]) })
        {
            checks += Expect(failures, $"RangeSet<{typeof(TRange).Name}>", set, string.Join(", ", set.Select(r => r.ToString())));
            checks += Expect(failures, $"RangeSet<{typeof(TRange).Name}>.ToString()", set.ToString()!, set.ToString()!);
        }

        return checks;
    }

    private static int Sets<TSet, T>(List<string> failures)
        where TSet : IValueSetFactory<TSet, T>, IValueSet<T>
        where T : IEquatable<T>
    {
        var checks = 0;
        foreach (var set in new[] { TSet.Empty, TSet.From(SetProbes.For<T>()) })
            checks += Expect(failures, typeof(TSet).Name, set, set.ToString()!);
        return checks;
    }

    private static int Expect(List<string> failures, string row, object argument, string expected)
    {
        var logged = Logged("Value {Value}", argument);
        if (logged != "Value " + expected)
            failures.Add($"{row} {argument}: logged '{logged}', expected 'Value {expected}'");
        return 1;
    }

    private static string Logged(string template, object argument)
    {
        var capture = new Capture();
        using (var factory = LoggerFactory.Create(builder => builder.AddProvider(capture)))
            factory.CreateLogger("test").LogInformation(template, argument);
        return capture.Messages.Single();
    }

    private sealed class Capture : ILoggerProvider, ILogger
    {
        public List<string> Messages { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }
}
