using System.Globalization;
using System.Reflection;
using FluentAssertions;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// SH-02 (ledger R90 / L545): <see cref="CalendarAnchorValidator.CrossOverWindowDays"/> is the reach of a tab's cross-over
/// rows — a person outside the tab's desks is a row on day D when they hold a live assignment within D ± this many days. It
/// is right exactly when it is the span of the LONGEST view the Shifts page can show: any view that draws (person, D)
/// starts at or after D - span and ends at or before D + span. The constant is therefore pinned to the page's own date
/// arithmetic (<c>ShiftsModel.CalculateDateRange</c>, every view mode, every start date of four years incl. February and
/// the 31-day months), not to a number: a longer view makes this test fail until the window follows it.
/// </summary>
public sealed class ShiftsCrossOverWindowTests : IAsyncLifetime
{
    private W _world = null!;

    public Task InitializeAsync()
    {
        _world = W.Create();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    private static readonly MethodInfo CalculateDateRange =
        typeof(ShiftsModel).GetMethod("CalculateDateRange", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("ShiftsModel.CalculateDateRange was not found");

    private static (DateOnly Start, DateOnly End) SpanOf(ShiftsModel model, string viewMode, DateOnly start)
    {
        model.ViewMode = viewMode;
        model.Start = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        CalculateDateRange.Invoke(model, null);
        return (model.StartDate, model.EndDate);
    }

    [Fact]
    public void TheWindow_IsTheSpanOfTheLongestView_OverEveryStartDateOfFourYears()
    {
        using var kit = new ShiftsPageKit(_world, W.POwner);
        var model = kit.Model(W.Molecule1, W.Alhut);
        var longest = 0;
        var first = new DateOnly(2026, 1, 1);
        foreach (var mode in new[] { "week", "2weeks", "month" })
        {
            for (var day = first; day < first.AddYears(4); day = day.AddDays(1))
            {
                var (start, end) = SpanOf(model, mode, day);
                start.Should().Be(day, "a chosen start is the first day of the view ({0})", mode);
                longest = Math.Max(longest, end.DayNumber - start.DayNumber);
            }
        }

        longest.Should().Be(CalendarAnchorValidator.CrossOverWindowDays,
            "the 31-day month spans 30 days from its first to its last day; a longer view needs a longer window");
    }

    [Fact]
    public void TheNextSevenDaysView_IsFixedToToday_AndShorterThanTheWindow()
    {
        using var kit = new ShiftsPageKit(_world, W.POwner);
        var (start, end) = SpanOf(kit.Model(W.Molecule1, W.Alhut), "next7", new DateOnly(2020, 3, 3));
        (end.DayNumber - start.DayNumber).Should().Be(6);
        (end.DayNumber - start.DayNumber).Should().BeLessThanOrEqualTo(CalendarAnchorValidator.CrossOverWindowDays);
    }
}
