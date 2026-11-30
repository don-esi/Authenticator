using System.Diagnostics;

namespace Authenticator.Tests.Infrastructure;

/// <summary>
/// Stopwatch helpers for regression-style performance assertions.
/// Budgets are intentionally generous for CI/debug machines; tighten locally when profiling.
/// </summary>
public static class PerformanceBudget
{
    public static TimeSpan Measure(Action action, int iterations = 1)
    {
        if (iterations <= 0)
            throw new ArgumentOutOfRangeException(nameof(iterations));

        // Warmup (JIT / caches) — not counted.
        action();

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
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
}
