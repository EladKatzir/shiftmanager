using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services.Annotations;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// LEG-01 (C6, owner decision): a legacy day note ("A") belongs to ONE Shifts calendar, the triple
/// (molecule, job type, tab) <c>CalendarDayNoteService</c> keys it by — and it is displayed in a given calendar level
/// exactly as <c>GetDayNotesForCalendarAsync</c> shows it: the molecule must match (no desk-level filter), the job type
/// must match with <b>NULL meaning the Tech calendar, not "unkeyed"</b>, the "All" level (no tab) shows every tab's notes,
/// and a real tab shows only its own. A note that belongs to no calendar (molecule NULL — the legacy rows the backfill
/// could not key) is displayed nowhere.
/// </summary>
public sealed class LegacyDayNoteScopeTests
{
    private static CalendarDayNote Note(int? molecule, int? jobType, int? tab) =>
        new() { Id = 1, MoleculeId = molecule, JobTypeId = jobType, TabId = tab, Text = "t", Date = new DateOnly(2026, 12, 13) };

    private static CalendarRef Scope(string key)
    {
        CalendarRef.TryParse(key, out var calendar).Should().BeTrue(key);
        return calendar!;
    }

    [Theory]
    // an All-level note (no tab) of M1/job type 1: shown by that calendar's All level, never by a real tab
    [InlineData(1, 1, null, "shifts:1:1", true)]
    [InlineData(1, 1, null, "shifts:1:1:tab5", false)]
    // a tab note: shown by All (the union) and by its own tab, not by another tab
    [InlineData(1, 1, 5, "shifts:1:1", true)]
    [InlineData(1, 1, 5, "shifts:1:1:tab5", true)]
    [InlineData(1, 1, 5, "shifts:1:1:tab6", false)]
    // another job type of the same molecule, another molecule: never
    [InlineData(1, 1, null, "shifts:1:2", false)]
    [InlineData(1, 1, 5, "shifts:1:2:tab5", false)]
    [InlineData(1, 1, null, "shifts:2:1", false)]
    // NULL job type is the Tech calendar: shown by "tech", not by a job-typed calendar of the same molecule
    [InlineData(6, null, null, "shifts:6:tech", true)]
    [InlineData(6, null, 7, "shifts:6:tech", true)]
    [InlineData(6, null, 7, "shifts:6:tech:tab7", true)]
    [InlineData(6, null, null, "shifts:6:1", false)]
    [InlineData(1, 1, null, "shifts:1:tech", false)]
    // the other calendar kinds draw no day notes
    [InlineData(1, 1, null, "chores:1", false)]
    [InlineData(1, 1, null, "onduty:1", false)]
    [InlineData(1, 1, null, "overview:1", false)]
    public void ANote_IsDisplayedInExactlyTheLevelsTheCalendarShowsItIn(
        int molecule, int? jobType, int? tab, string scope, bool displayed)
    {
        LegacyDayNoteScope.IsDisplayedIn(Note(molecule, jobType, tab), Scope(scope)).Should().Be(displayed);
    }

    [Theory]
    [InlineData("shifts:1:1")]
    [InlineData("shifts:1:1:tab5")]
    [InlineData("shifts:1:tech")]
    [InlineData("shifts:6:tech")]
    [InlineData("chores:1")]
    [InlineData("overview:1")]
    public void ANoteOfNoCalendar_IsDisplayedNowhere(string scope)
    {
        LegacyDayNoteScope.IsDisplayedIn(Note(molecule: null, jobType: null, tab: null), Scope(scope)).Should().BeFalse();
        LegacyDayNoteScope.IsDisplayedIn(Note(molecule: null, jobType: 1, tab: 5), Scope(scope)).Should().BeFalse();
    }

    [Fact]
    public void ANullNote_IsDisplayedNowhere_AndANullScopeIsAnError()
    {
        LegacyDayNoteScope.IsDisplayedIn(null, Scope("shifts:1:1")).Should().BeFalse();
        var act = () => LegacyDayNoteScope.IsDisplayedIn(Note(1, 1, null), null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void TheCalendarScopeOfAShownNote_IsTheGivenLevelsMoleculeJobTypeAndTab()
    {
        // the (molecule, job type, tab) the service is asked with for a given level — the SAME rule the page uses
        var scope = LegacyDayNoteScope.ServiceScope(Scope("shifts:6:tech:tab7"));
        scope.MoleculeId.Should().Be(6);
        scope.JobTypeId.Should().BeNull("NULL is the Tech calendar");
        scope.TabId.Should().Be(7);

        var all = LegacyDayNoteScope.ServiceScope(Scope("shifts:1:3"));
        all.MoleculeId.Should().Be(1);
        all.JobTypeId.Should().Be(3);
        all.TabId.Should().BeNull("no tab = the All level");

        var notShifts = () => LegacyDayNoteScope.ServiceScope(Scope("chores:1"));
        notShifts.Should().Throw<ArgumentException>("only a Shifts level has day notes");
    }
}
