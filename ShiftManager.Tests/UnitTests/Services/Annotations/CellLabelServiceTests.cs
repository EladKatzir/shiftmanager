using System.Globalization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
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

    /// <summary>What a row says when it may not be named (the validator refuses, or the Team page would not show the person):
    /// the localizer here returns the key, so the key is what a test reads.</summary>
    private const string Unavailable = "CellNotes_RowUnavailable";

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
            // a viewer of the calendar the anchor names, writable level: what ICalendarScopeResolver says for the viewer's own desk
            return await Service(caller).GetLabelsAsync(anchor, CalendarContext.Viewable(anchor.Calendar, W.Project1));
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

        labels.Row.Should().Be(Unavailable, "the validator refuses the person, so the service names nothing - and says the same for every refusal");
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

        labels.Row.Should().Be(Unavailable);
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
        (await LabelsAsync(Duty(typeValue))).Row.Should().Be(Unavailable);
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

    // ---- fix round 1, S-M1: a row that cannot be named says so (the same words for every reason) ----------------------------------

    [Fact]
    public async Task ARowOnAnInactiveTab_IsNotNamed_ButTheCellStillHasItsCalendarLevelAndDate()
    {
        var labels = await LabelsAsync(Person(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabOldInactive), W.Alice));

        labels.Row.Should().Be(Unavailable, "the validator refuses an inactive tab, so the person is not named");
        labels.Calendar.Should().Be("ShiftsCalendar - M1 / Alhut");
        labels.Level.Should().NotBeNullOrEmpty();
        labels.Date.Should().NotBeNullOrEmpty();
    }

    [Theory]
    [InlineData(1999, 12, 31)]                // before 2000-01-01
    [InlineData(2030, 1, 1)]                  // more than two years after "today" (W.D = 2026-12-13)
    public async Task ARowOnADateOutsideTheWindow_IsNotNamed(int year, int month, int day)
    {
        var anchor = new CellAnchor(CalendarRef.Shifts(W.Molecule1, W.Alhut), AnnotationAnchorKind.PersonDay, new DateOnly(year, month, day), W.Alice);

        var labels = await LabelsAsync(anchor);

        labels.Row.Should().Be(Unavailable);
        labels.Date.Should().Be(new DateOnly(year, month, day).ToString("D", CultureInfo.GetCultureInfo("en-US")));
    }

    [Fact]
    public async Task ADateHeader_IsStillTheDay_OnAnInactiveTab()
    {
        (await LabelsAsync(Header(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabOldInactive)))).Row.Should().Be("Day");
    }

    // ---- fix round 1, S-I2: an Overview person row, and the Team projection ------------------------------------------------------

    [Fact]
    public async Task AnOverviewViewer_IsToldTheNameOfAnyStandardPersonOfTheDesk_ActiveOrNot()
    {
        var overview = CalendarRef.Overview(W.Desk1);

        (await LabelsAsync(Person(overview, W.Alice))).Row.Should().Be("User 20");
        (await LabelsAsync(Person(overview, W.Ina))).Row.Should().Be("User 26", "the Overview page lists inactive people on request");
        (await LabelsAsync(Person(overview, W.Rina))).Row.Should().Be("User 35", "a person without a job type is still on the Overview roster");
    }

    [Theory]
    [InlineData(W.Bob)]       // another desk
    [InlineData(W.Mila)]      // a Mil account is not on the roster
    [InlineData(W.Gus)]       // a group user is not on the roster
    [InlineData(9999)]        // does not exist
    public async Task AnOverviewPersonOffTheRoster_IsNeverNamed(int userId)
    {
        var labels = await LabelsAsync(Person(CalendarRef.Overview(W.Desk1), userId));

        labels.Row.Should().Be(Unavailable);
    }

    /// <summary>The label of an Overview person row as a viewer who may open Desk1 only as a TEAM projection (their active
    /// desk is Desk2): the context is the real resolver's, so the test cannot drift from what the endpoint passes.</summary>
    private bool _personasSeeded;

    private async Task<CellLabels> AsTeamViewerAsync(int targetUserId)
    {
        if (!_personasSeeded) { await _world.SeedPersonasAsync(); _personasSeeded = true; }     // the role personas (a Director of Desk2, ...)
        var anchor = Person(CalendarRef.Overview(W.Desk1), targetUserId);
        using var caller = _world.As(W.POtherDeskDirector);
        var context = await W.Resolver(caller).ResolveAsync(anchor.Calendar.ScopeKey, W.POtherDeskDirector);
        context.CanView.Should().BeTrue();
        context.ReadOnlyReason.Should().Be(CalendarReadOnlyReason.TeamProjection, "the premise: this viewer sees Desk1 as a Team projection");
        return await Service(caller).GetLabelsAsync(anchor, context);
    }

    [Theory]
    [InlineData(W.Alice, "User 20")]    // active, Standard, Alhut
    [InlineData(W.Carol, "User 22")]    // active, Standard, the Text job type of the same molecule: the Team page offers it
    public async Task ATeamViewer_IsToldTheNameOfAPersonTheTeamPageShows(int userId, string expected)
    {
        (await AsTeamViewerAsync(userId)).Row.Should().Be(expected);
    }

    [Theory]
    [InlineData(W.Ina)]       // inactive: the Team page lists active people only
    [InlineData(W.Rina)]      // no job type: the Team page lists a desk by job type
    [InlineData(W.Mila)]      // a Mil account
    [InlineData(W.Bob)]       // another desk
    public async Task ATeamViewer_IsNeverToldTheNameOfAPersonTheTeamPageWouldNotShow_AndGetsTheSameAnswerAsForAnUnknownId(int userId)
    {
        var unknown = await AsTeamViewerAsync(9999);

        var labels = await AsTeamViewerAsync(userId);

        labels.Row.Should().Be(Unavailable);
        labels.Should().Be(unknown, "no field tells a hidden person from a person who does not exist");
    }

    [Fact]
    public async Task ATeamViewer_IsNeverToldTheNameOfAPersonWhoseJobTypeIsNotOfTheDesksMolecule()
    {
        // The Team page lists the job types of the desk's molecule; Carol now holds one of another Project's molecule.
        _world.Db.Users.IgnoreQueryFilters().Single(u => u.Id == W.Carol).JobTypeId = W.P2Job;
        await _world.Db.SaveChangesAsync();

        var labels = await AsTeamViewerAsync(W.Carol);

        labels.Row.Should().Be(Unavailable);
        labels.Should().Be(await AsTeamViewerAsync(9999));
    }

    [Fact]
    public async Task TheTeamGate_IsIndependentOfTheValidator_AndTheValidatorIsNeverAskedForAHiddenPerson()
    {
        // A validator that says "valid, on the roster" for an INACTIVE person: the Team gate still refuses to name them.
        var validator = new Mock<ICalendarAnchorValidator>(MockBehavior.Strict);
        validator.Setup(v => v.ValidateAsync(It.IsAny<CellAnchor>()))
            .ReturnsAsync(AnchorValidationResult.Valid(new SubjectFacts(W.Ina, W.Desk1, true)));
        if (!_personasSeeded) { await _world.SeedPersonasAsync(); _personasSeeded = true; }
        var anchor = Person(CalendarRef.Overview(W.Desk1), W.Ina);
        using var caller = _world.As(W.POtherDeskDirector);
        var context = await W.Resolver(caller).ResolveAsync(anchor.Calendar.ScopeKey, W.POtherDeskDirector);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var service = new CellLabelService(caller.Db, validator.Object, W.JobTypes(caller.Db), _names.Object, caller.Tenant, localizer.Object);

        var labels = await service.GetLabelsAsync(anchor, context);

        labels.Row.Should().Be(Unavailable);
        // SEC-1 fix round 1 (review I-1): the gate answers FIRST for a Team projection, so an inactive member costs no more than an
        // unknown id; this used to pin the opposite order (Times.Once), which is the timing oracle.
        validator.Verify(v => v.ValidateAsync(It.IsAny<CellAnchor>()), Times.Never);
    }

    [Fact]
    public async Task APersonRefusedByTheValidator_IsNeverNamed_EvenWhenTheUserExists()
    {
        _world.Db.Users.IgnoreQueryFilters().Single(u => u.Id == W.Bob).DisplayName = "Bob the secret";
        await _world.Db.SaveChangesAsync();
        var validator = new Mock<ICalendarAnchorValidator>(MockBehavior.Strict);
        validator.Setup(v => v.ValidateAsync(It.IsAny<CellAnchor>()))
            .ReturnsAsync(AnchorValidationResult.Refused(AnchorValidationError.Forbidden, AnchorRejection.SubjectOtherDesk, new SubjectFacts(W.Bob, W.Desk2, false)));
        using var caller = _world.As(W.Employee);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var service = new CellLabelService(caller.Db, validator.Object, W.JobTypes(caller.Db), _names.Object, caller.Tenant, localizer.Object);
        var anchor = Person(CalendarRef.Overview(W.Desk1), W.Bob);

        var labels = await service.GetLabelsAsync(anchor, CalendarContext.Viewable(anchor.Calendar, W.Project1));

        labels.Row.Should().Be(Unavailable);
        (labels.Calendar + labels.Level + labels.Date + labels.Row).Should().NotContain("secret");
        validator.Verify(v => v.ValidateAsync(anchor), Times.Once, "the validator is the one gate between a target id and a name");
    }

    [Fact]
    public async Task ADateHeader_NeverAsksTheValidator()
    {
        var validator = new Mock<ICalendarAnchorValidator>(MockBehavior.Strict);
        using var caller = _world.As(W.Employee);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var service = new CellLabelService(caller.Db, validator.Object, W.JobTypes(caller.Db), _names.Object, caller.Tenant, localizer.Object);
        var anchor = Header(CalendarRef.Overview(W.Desk1));

        (await service.GetLabelsAsync(anchor, CalendarContext.Viewable(anchor.Calendar, W.Project1))).Row.Should().Be("Day");
    }
}
