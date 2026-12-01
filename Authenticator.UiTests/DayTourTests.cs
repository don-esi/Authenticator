using Authenticator.UiTests.Infrastructure;
using Authenticator.UiTests.Scenarios;

namespace Authenticator.UiTests;

/// <summary>
/// Out-of-process FlaUI day tour. Local/manual — not gated in CI by default.
/// Run: dotnet test --project Authenticator.UiTests -c Debug -- --filter-trait "Category=Ui"
/// Attach: set AUTHN_UI_ATTACH_PID to a running Debug Authenticator.Wpf process.
/// </summary>
public sealed class DayTourTests
{
    private readonly ITestOutputHelper _output;

    public DayTourTests(ITestOutputHelper output) => _output = output;

    [Fact]
    [Trait("Category", "Ui")]
    [Trait("Category", "UiPerf")]
    public void DayTour_ExercisesChrome_WithinBudgets()
    {
        using var session = AppSession.Start(TimeSpan.FromSeconds(120));
        var tour = new DayTour(session, _output);
        var total = tour.RunAll();

        // Generous local Debug budgets — consolidate card build dominates.
        UiTiming.AssertWithin(total, TimeSpan.FromMinutes(6), "day tour total");

        AssertStep(tour, "CodesChrome", TimeSpan.FromSeconds(45));
        AssertStep(tour, "BackupTab", TimeSpan.FromSeconds(15));
        AssertStep(tour, "Settings", TimeSpan.FromSeconds(20));
        AssertStep(tour, "VaultChrome", TimeSpan.FromSeconds(45));
        AssertStep(tour, "ProvidersMenu", TimeSpan.FromMinutes(6));
        AssertStep(tour, "Diff", TimeSpan.FromSeconds(5));
        AssertStep(tour, "Consolidate", TimeSpan.FromMinutes(3));
    }

    private static void AssertStep(DayTour tour, string name, TimeSpan budget)
    {
        if (!tour.Timings.TryGetValue(name, out var elapsed))
            Assert.Fail($"Missing timing for step '{name}'.");
        UiTiming.AssertWithin(elapsed, budget, name);
    }
}
