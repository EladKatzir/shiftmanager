using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B5, plan 10 section 6.3 / 7.1 (source scan): the calendar hosts have no <see cref="TimeProvider"/>, so the drawer helper's period
/// cannot be tested at a clock edge. The next best thing is to keep the old UTC bug from coming back unnoticed: the Justice helper handlers of
/// <c>Shifts.cshtml.cs</c>, <c>Chores.cshtml.cs</c> and <c>OnCall.cshtml.cs</c> never read <c>DateTime.UtcNow</c>, never call the retired
/// <c>ResolveJusticePeriod</c> (a UTC date with a plus-or-minus fifteen-day window), and take their period from the drawer's
/// <c>from</c> / <c>to</c> through <c>JusticeHelperJson.Period</c> (<c>FairnessPeriods.Resolve</c>) or the page's own <c>CalculateDateRange()</c>.
/// </summary>
public sealed class JusticeHostClockSourceTests
{
    private static readonly string[] Pages =
    {
        "Pages/Calendar/Shifts.cshtml.cs",
        "Pages/Calendar/Chores.cshtml.cs",
        "Pages/Calendar/OnCall.cshtml.cs",
    };

    [Fact]
    public void TheJusticeHelperHandlersOfAllThreeHosts_NeverReadAUtcDate_AndTakeTheirPeriodFromTheSanitizedHelper()
    {
        foreach (var page in Pages)
        {
            var source = File.ReadAllText(Path.Combine(CssTestHelpers.LocateRepoRoot(), page.Replace('/', Path.DirectorySeparatorChar)));
            var start = source.IndexOf("Justice analytics — the drawer's candidate helper", StringComparison.Ordinal);
            start.Should().BeGreaterThan(0, $"{page} keeps its helper handlers in one region");
            var region = source[start..];
            var end = region.IndexOf("// ====", 100, StringComparison.Ordinal);       // the next banner (draft handlers), when there is one
            if (end > 0) region = region[..end];

            region.Should().NotContain("UtcNow", page);
            region.Should().NotContain("ResolveJusticePeriod", page);
            region.Should().Contain("JusticeHelperJson.Period(", $"{page}: the period is sanitized (92-day cap) and falls back to the calendar's own range");
            region.Should().Contain("CalculateDateRange()", page);
            source.Should().NotContain("ResolveJusticePeriod", $"{page}: the retired UTC helper is gone from the whole page model");
        }
    }
}
