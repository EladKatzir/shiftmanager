using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.Localization;
using Moq;
using ShiftManager.Models;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// UI-04: <see cref="CellLabelService"/> — what the Cell Notes panel and <c>/Calendar/Notes</c> say about a cell (the owning
/// calendar, the level, the date, the row), derived on the server. The service runs only AFTER the caller proved they may
/// read the cell, so what these tests pin is the second line of defence: a row (a person, a shift, a duty) is NAMED only when
/// the anchor validator accepts it, so a target id in a query string never turns into a name lookup — and the names that are
/// legitimately named include a person who sits on ANOTHER desk of the calendar's roster (the request's tenant filter must not
/// hide them).
/// <para>Real SQLite over <see cref="CalendarAnnotationWorld"/>; the localizer returns the key itself so a test reads the key it
/// expects; the shift-type name resolver is a mock that returns the type's key and records the company and culture it was
/// asked with.</para>
/// </summary>
public sealed class CellLabelServiceTests : IDisposable
{
    private readonly W _world = W.Create();
    private readonly Mock<ICompanyLocalizationService> _names = new();

    public CellLabelServiceTests()
    {
        _names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
    }

    public void Dispose() => _world.Dispose();

    private CellLabelService Service(W.Caller caller)
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return new CellLabelService(caller.Db, W.Validator(caller.Db), W.JobTypes(caller.Db), _names.Object, caller.Tenant, localizer.Object);
    }

    private async Task<CellLabels> LabelsAsync(CellAnchor anchor, int actor = W.Employee, string culture = "en-US")
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        var info = CultureInfo.GetCultureInfo(culture);
        CultureInfo.CurrentCulture = info;
        CultureInfo.CurrentUICulture = info;
        try
        {
            using var caller = _world.As(actor);
            return await Service(caller).GetLabelsAsync(anchor);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    private static CellAnchor Header(CalendarRef calendar) => new(calendar, AnnotationAnchorKind.DateHeader, W.D, 0);

    private static CellAnchor Person(CalendarRef calendar, int userId) => new(calendar, AnnotationAnchorKind.PersonDay, W.D, userId);

    private static CellAnchor Slot(CalendarRef calendar, int shiftTypeId) => new(calendar, AnnotationAnchorKind.ShiftSlot, W.D, shiftTypeId);

    private static CellAnchor Duty(int typeValue) => new(CalendarRef.OnDuty(W.Area1), AnnotationAnchorKind.DutySlot, W.D, typeValue);

    // ---- the calendar, the level and the date ------------------------------------------------------------------------------

    [Fact]
    public async Task ShiftsCalendar_IsNamedByItsMoleculeAndJobType_OnTheWholeCalendarLevel()
    {
        var labels = await LabelsAsync(Header(CalendarRef.Shifts(W.Molecule1, W.Alhut)));

        labels.Calendar.Should().Be("ShiftsCalendar - M1 / Alhut");
        labels.Level.Should().Be("Calendar_Tab_All");
        labels.Row.Should().Be("Day", "a date header's row is the day itself");
    }

    [Fact]
    public async Task ATabLevel_IsNamedByTheViewersLanguage()
    {
        var anchor = Header(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo));

        (await LabelsAsync(anchor, culture: "en-US")).Level.Should().Be("Geo");
        (await LabelsAsync(anchor, culture: "he-IL")).Level.Should().Be("Geo he");
    }

    [Fact]
    public async Task TheDate_IsTheLongDateOfTheViewersCulture()
    {
        var anchor = Header(CalendarRef.Shifts(W.Molecule1, W.Alhut));

        (await LabelsAsync(anchor, culture: "en-US")).Date.Should().Be(W.D.ToString("D", CultureInfo.GetCultureInfo("en-US")));
        var hebrew = (await LabelsAsync(anchor, culture: "he-IL")).Date;
        hebrew.Should().Be(W.D.ToString("D", CultureInfo.GetCultureInfo("he-IL")));
        hebrew.Should().NotBe(W.D.ToString("D", CultureInfo.GetCultureInfo("en-US")), "the two languages say the date differently");
    }

    [Theory]
    [InlineData("chores", "ChoresCalendar - M1")]
    [InlineData("onduty", "OnCallCalendar - Area 1")]
    [InlineData("overview", "OverviewCalendar - Desk1")]
    public async Task EachCalendarKind_IsNamedByItsOwnOwner(string kind, string expected)
    {
        var calendar = kind switch
        {
            "chores" => CalendarRef.Chores(W.Molecule1),
            "onduty" => CalendarRef.OnDuty(W.Area1),
            _ => CalendarRef.Overview(W.Desk1)
        };

        (await LabelsAsync(Header(calendar))).Calendar.Should().Be(expected);
    }

    // ---- the row: named only when the validator accepts it ----------------------------------------------------------------

    [Fact]
    public async Task APersonOnTheRoster_IsNamed_EvenOnAnotherDeskOfTheMolecule()
    {
        // Bob is on Desk2; the caller's tenant (Desk1) would hide him from a filtered query.
        (await LabelsAsync(Person(CalendarRef.Shifts(W.Molecule1, W.Alhut), W.Bob))).Row.Should().Be("User 21");
        (await LabelsAsync(Person(CalendarRef.Shifts(W.Molecule1, W.Alhut), W.Alice))).Row.Should().Be("User 20");
    }

    [Theory]
    [InlineData(W.Carol)]    // the Text calendar's person, not Alhut's
    [InlineData(W.Dan)]      // another molecule
    [InlineData(W.Pat)]      // another Project
    [InlineData(W.Ina)]      // inactive
    [InlineData(9999)]       // does not exist
    public async Task APersonOffTheRoster_IsNeverNamed(int userId)
    {
        var labels = await LabelsAsync(Person(CalendarRef.Shifts(W.Molecule1, W.Alhut), userId));

        labels.Row.Should().BeEmpty("the validator refuses the person, so the service names nothing");
        labels.Calendar.Should().Be("ShiftsCalendar - M1 / Alhut");
    }

    [Fact]
    public async Task AShiftOfTheCalendar_IsNamedThroughTheCompanyAwareResolver_AsTheViewersDesk()
    {
        var labels = await LabelsAsync(Slot(CalendarRef.Shifts(W.Molecule1, W.Alhut), W.AlhutMorning), culture: "he-IL");

        labels.Row.Should().Be("FND_ALHUT_MORNING");
        _names.Verify(n => n.ResolveShiftTypeNameAsync(It.Is<ShiftType>(s => s.Id == W.AlhutMorning), W.Desk1, "he-IL"), Times.Once,
            "the viewed desk's overrides and the viewer's culture decide the name");
    }

    [Theory]
    [InlineData(W.TextOnly)]   // another job type's shift
    [InlineData(W.M2Alhut)]    // another molecule's shift
    [InlineData(W.P2Shift)]    // another Project's shift
    [InlineData(9999)]
    public async Task AShiftOfAnotherCalendar_IsNeverNamed(int shiftTypeId)
    {
        var labels = await LabelsAsync(Slot(CalendarRef.Shifts(W.Molecule1, W.Alhut), shiftTypeId));

        labels.Row.Should().BeEmpty();
        _names.Verify(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()), Times.Never,
            "no name lookup happens for a shift the calendar does not show");
    }

    [Theory]
    [InlineData(0, "Hakam")]
    [InlineData(1, "Lead")]
    public async Task TheBuiltInDutyTypes_AreNamedByTheirLocalizedKeys(int typeValue, string expected)
    {
        (await LabelsAsync(Duty(typeValue))).Row.Should().Be(expected);
    }

    [Fact]
    public async Task AConfiguredDutyType_IsNamedByTheViewersLanguage()
    {
        (await LabelsAsync(Duty(5), culture: "en-US")).Row.Should().Be("Katzin");
        (await LabelsAsync(Duty(5), culture: "he-IL")).Row.Should().Be("קצין");
    }

    [Theory]
    [InlineData(6)]    // inactive config
    [InlineData(2)]    // no such type
    public async Task AnUnknownDutyType_IsNeverNamed(int typeValue)
    {
        (await LabelsAsync(Duty(typeValue))).Row.Should().BeEmpty();
    }

    // ---- hostile names are returned as plain strings (the page and the script encode them) ------------------------------------

    [Fact]
    public async Task ANameWithMarkup_IsReturnedVerbatim_NeverInterpreted()
    {
        const string hostile = "<img src=x onerror=alert(1)>";
        _world.Db.Users.Single(u => u.Id == W.Alice).DisplayName = hostile;
        _world.Db.Molecules.Single(m => m.Id == W.Molecule1).DisplayName = hostile;
        await _world.Db.SaveChangesAsync();

        var labels = await LabelsAsync(Person(CalendarRef.Shifts(W.Molecule1, W.Alhut), W.Alice));

        labels.Row.Should().Be(hostile);
        labels.Calendar.Should().Be("ShiftsCalendar - " + hostile + " / Alhut");
    }

    [Fact]
    public async Task ADeletedOrMissingCalendarOwner_GivesTheKindOnly_NotAnException()
    {
        var labels = await LabelsAsync(Header(CalendarRef.Shifts(777, null)));

        labels.Calendar.Should().Be("ShiftsCalendar");
    }
}
