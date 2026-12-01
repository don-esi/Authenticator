using System.Diagnostics;

namespace Authenticator.UiTests.Infrastructure;

/// <summary>
/// Stopwatch helpers for UI scenario budgets.
/// Budgets are intentionally generous for local Debug machines; tighten when profiling.
/// </summary>
public static class UiTiming
{
    public static TimeSpan Measure(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed;
    }

    public static void AssertWithin(TimeSpan elapsed, TimeSpan budget, string operation)
    {
        Assert.True(
            elapsed <= budget,
            $"{operation} took {elapsed.TotalMilliseconds:F1} ms (budget {budget.TotalMilliseconds:F0} ms).");
    }

    public static void Report(ITestOutputHelper output, string name, TimeSpan elapsed)
        => output.WriteLine($"{name}: {elapsed.TotalMilliseconds:F1} ms");
}
