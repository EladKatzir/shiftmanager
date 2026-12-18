using FluentAssertions;
using ShiftManager.Data;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// FND-01: <see cref="ICalendarAnchorValidator"/> decides whether a cell exists on a calendar (and on a tab level),
/// using the SAME predicates as the grid (<c>ShiftCalendarQueries</c>, the tab map), so a note can only be written
/// where the grid can show it.
///
/// <para>Real SQLite. The validator runs over a context whose tenant query filters belong to Desk7 — a desk no
/// subject of these tests sits on — so a read that forgot <c>IgnoreQueryFilters()</c> fails here instead of passing
/// on an unfiltered context. "Today" is <see cref="W.D"/> (a fixed <see cref="TimeProvider"/>).</para>
/// </summary>
public sealed class CalendarAnchorValidatorTests : IDisposable
{
    private static readonly DateOnly D = W.D;

    private readonly CalendarAnnotationWorld _world = W.Create();
    private readonly AppDbContext _db;
    private readonly CalendarAnchorValidator _validator;

    public CalendarAnchorValidatorTests()
    {
        _db = _world.ContextFor(W.Desk7);
        _validator = W.Validator(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        _world.Dispose();
    }

    private static CalendarRef Key(string scopeKey)
    {
        CalendarRef.TryParse(scopeKey, out var calendar).Should().BeTrue(scopeKey);
        return calendar!;
    }

    private Task<AnchorValidationResult> ValidateAsync(string scopeKey, AnnotationAnchorKind kind, int targetId,
        DateOnly? date = null) =>
        _validator.ValidateAsync(new CellAnchor(Key(scopeKey), kind, date ?? D, targetId));

    private async Task ShouldAcceptAsync(string scopeKey, AnnotationAnchorKind kind, int targetId, DateOnly? date = null)
    {
        var result = await ValidateAsync(scopeKey, kind, targetId, date);
        result.Ok.Should().BeTrue("{0} {1} {2} on {3} must be valid (rejected: {4})", scopeKey, kind, targetId,
            date ?? D, result.Reason);
        result.Error.Should().BeNull();
        result.Reason.Should().Be(AnchorRejection.None);
    }

    private async Task<AnchorValidationResult> ShouldRejectAsync(string scopeKey, AnnotationAnchorKind kind,
        int targetId, AnchorValidationError error, AnchorRejection reason, DateOnly? date = null)
    {
        var result = await ValidateAsync(scopeKey, kind, targetId, date);
        result.Ok.Should().BeFalse("{0} {1} {2} on {3} must be refused", scopeKey, kind, targetId, date ?? D);
        result.Error.Should().Be(error);
        result.Reason.Should().Be(reason);
        return result;
    }

    // ---- happy path (brief) ---------------------------------------------------------------------------------------

    [Fact]
    public async Task ASharedShift_IsValid_AndTheSameCellOnAnotherCalendarIsAnotherAnchor()
    {
        // "shifts:1:1 + ShiftSlot 56 (null job type)": SharedTactical is this fixture's null-job-type molecule shift.
        await ShouldAcceptAsync("shifts:1:1", AnnotationAnchorKind.ShiftSlot, W.SharedTactical);
        await ShouldAcceptAsync("shifts:1:2", AnnotationAnchorKind.ShiftSlot, W.SharedTactical);

        var onAlhut = new CellAnchor(Key("shifts:1:1"), AnnotationAnchorKind.ShiftSlot, D, W.SharedTactical);
        var onText = new CellAnchor(Key("shifts:1:2"), AnnotationAnchorKind.ShiftSlot, D, W.SharedTactical);
        onAlhut.AnchorKey.Should().NotBe(onText.AnchorKey);

        // "shifts:1:1:tab1 accepts HOME rows"
        await ShouldAcceptAsync("shifts:1:1:tab1", AnnotationAnchorKind.ShiftSlot, W.HomeShared);
    }

    // ---- ShiftSlot on the calendar level --------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts:1:1", W.AlhutMorning)]
    [InlineData("shifts:1:1", W.AlhutEvening)]
    [InlineData("shifts:1:1", W.HomeShared)]
    [InlineData("shifts:1:1", W.OfflineAlhut)]
    [InlineData("shifts:1:1", W.HomePmAlhut)]
    [InlineData("shifts:1:1", W.AreaAlhut)]        // area overlay of the molecule's area
    [InlineData("shifts:1:1", W.AreaShared)]
    [InlineData("shifts:1:2", W.TextOnly)]
    [InlineData("shifts:1:2", W.TextEvening)]
    [InlineData("shifts:1:2", W.AreaShared)]
    [InlineData("shifts:2:1", W.AreaAlhut)]        // the same area shift on another molecule of Area 1
    [InlineData("shifts:2:1", W.M2Alhut)]
    [InlineData("shifts:6:tech", W.TechA)]
    [InlineData("shifts:6:tech", W.TechHome)]
    [InlineData("shifts:6:tech", W.AreaShared)]    // a null-job-type area shift reaches the Tech calendar too
    [InlineData("shifts:4:3", W.P2Shift)]
    public async Task AShiftTypeTheCalendarRenders_IsValid(string scopeKey, int shiftTypeId)
    {
        await ShouldAcceptAsync(scopeKey, AnnotationAnchorKind.ShiftSlot, shiftTypeId);
    }

    [Theory]
    [InlineData("shifts:1:1", W.TextOnly)]         // a Text-only shift on the Alhut calendar
    [InlineData("shifts:1:1", W.TextEvening)]
    [InlineData("shifts:1:2", W.AlhutMorning)]
    [InlineData("shifts:1:2", W.AreaAlhut)]        // an Alhut area shift on the Text calendar
    [InlineData("shifts:1:1", W.M2Alhut)]          // another molecule's shift
    [InlineData("shifts:1:1", W.TechA)]
    [InlineData("shifts:1:1", W.P2Shift)]
    [InlineData("shifts:6:tech", W.AlhutMorning)]
    [InlineData("shifts:6:tech", W.AreaAlhut)]     // a job-typed shift never reaches a Tech calendar
    [InlineData("shifts:1:1", 9999)]               // no such shift type
    [InlineData("shifts:1:1", 0)]
    [InlineData("shifts:1:1", -1)]
    public async Task AShiftTypeTheCalendarDoesNotRender_IsInvalid(string scopeKey, int shiftTypeId)
    {
        await ShouldRejectAsync(scopeKey, AnnotationAnchorKind.ShiftSlot, shiftTypeId,
            AnchorValidationError.Invalid, AnchorRejection.ShiftTypeNotOnCalendar);
    }

    // ---- the calendar itself --------------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts:6:1")]        // Tech calendar with a job type
    [InlineData("shifts:6:1:tab5")]
    [InlineData("shifts:7:tech")]     // Workforce molecule without job types: never shifts:{m}:tech
    [InlineData("shifts:1:tech")]     // Workforce molecule with job types: one must be named
    public async Task AJobTypeThatContradictsTheMoleculeType_IsInvalid(string scopeKey)
    {
        await ShouldRejectAsync(scopeKey, AnnotationAnchorKind.DateHeader, 0,
            AnchorValidationError.Invalid, AnchorRejection.JobTypeMismatch);
    }

    [Theory]
    [InlineData("shifts:1:3")]        // a job type of another area: the calendar (1, 3) does not exist
    [InlineData("shifts:8:1")]        // inactive molecule
    [InlineData("shifts:99:1")]
    [InlineData("chores:8")]
    [InlineData("chores:99")]
    [InlineData("onduty:4")]          // inactive area
    [InlineData("onduty:99")]
    [InlineData("overview:99")]
    public async Task ACalendarThatDoesNotExist_IsNotFound(string scopeKey)
    {
        await ShouldRejectAsync(scopeKey, AnnotationAnchorKind.DateHeader, 0,
            AnchorValidationError.NotFound, AnchorRejection.CalendarNotFound);
    }

    // ---- anchor kinds and DateHeader ------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts:1:1")]
    [InlineData("shifts:1:1:tab1")]
    [InlineData("shifts:6:tech")]
    [InlineData("chores:1")]
    [InlineData("onduty:1")]
    [InlineData("overview:1")]
    [InlineData("overview:4")]        // the validator checks the cell, not who may see it (that is the resolver)
    public async Task ADateHeader_IsValidOnEveryKind(string scopeKey)
    {
        await ShouldAcceptAsync(scopeKey, AnnotationAnchorKind.DateHeader, 0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(W.Alice)]
    public async Task ADateHeaderWithATarget_IsInvalid(int targetId)
    {
        await ShouldRejectAsync("shifts:1:1", AnnotationAnchorKind.DateHeader, targetId,
            AnchorValidationError.Invalid, AnchorRejection.HeaderTargetNotZero);
    }

    [Theory]
    [InlineData("shifts:1:1", AnnotationAnchorKind.DutySlot, 0)]
    [InlineData("chores:1", AnnotationAnchorKind.ShiftSlot, W.AlhutMorning)]
    [InlineData("chores:1", AnnotationAnchorKind.DutySlot, 0)]
    [InlineData("onduty:1", AnnotationAnchorKind.PersonDay, W.Alice)]
    [InlineData("onduty:1", AnnotationAnchorKind.ShiftSlot, W.AlhutMorning)]
    [InlineData("overview:1", AnnotationAnchorKind.ShiftSlot, W.AlhutMorning)]
    [InlineData("overview:1", AnnotationAnchorKind.DutySlot, 0)]
    [InlineData("shifts:1:1", (AnnotationAnchorKind)0, 0)]
    [InlineData("shifts:1:1", (AnnotationAnchorKind)99, 0)]
    public async Task AnAnchorKindTheCalendarKindHasNot_IsInvalid(string scopeKey, AnnotationAnchorKind kind, int targetId)
    {
        await ShouldRejectAsync(scopeKey, kind, targetId,
            AnchorValidationError.Invalid, AnchorRejection.AnchorKindNotAllowed);
    }

    // ---- date window ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(2000, 1, 1)]
    [InlineData(2026, 12, 13)]   // today
    [InlineData(2028, 12, 13)]   // today + 2 years
    public async Task ADateInsideTheWindow_IsValid(int year, int month, int day)
    {
        await ShouldAcceptAsync("shifts:1:1", AnnotationAnchorKind.DateHeader, 0, new DateOnly(year, month, day));
    }

    [Theory]
    [InlineData(1999, 12, 31)]
    [InlineData(2028, 12, 14)]
    [InlineData(1, 1, 1)]
    [InlineData(9999, 12, 31)]
    public async Task ADateOutsideTheWindow_IsInvalid(int year, int month, int day)
    {
        await ShouldRejectAsync("shifts:1:1", AnnotationAnchorKind.DateHeader, 0,
            AnchorValidationError.Invalid, AnchorRejection.DateOutOfRange, new DateOnly(year, month, day));
    }

    [Fact]
    public async Task TheWindowFollowsTheInjectedClock()
    {
        var later = W.Validator(_db, new W.FixedTime(new DateOnly(2030, 6, 1)));
        var header = (DateOnly date) => new CellAnchor(Key("chores:1"), AnnotationAnchorKind.DateHeader, date, 0);

        (await later.ValidateAsync(header(new DateOnly(2032, 6, 1)))).Ok.Should().BeTrue();
        (await later.ValidateAsync(header(new DateOnly(2032, 6, 2)))).Reason.Should().Be(AnchorRejection.DateOutOfRange);
        (await _validator.ValidateAsync(header(new DateOnly(2032, 6, 1)))).Reason.Should().Be(AnchorRejection.DateOutOfRange);
    }

    // ---- PersonDay: Shifts roster ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts:1:1", W.Alice, W.Desk1)]
    [InlineData("shifts:1:1", W.Bob, W.Desk2)]
    [InlineData("shifts:1:1", W.Mila, W.Desk1)]    // Mil accounts are on the Shifts roster (only GroupUser is not)
    [InlineData("shifts:1:2", W.Carol, W.Desk1)]
    [InlineData("shifts:6:tech", W.Tom, W.Desk6)]
    public async Task ASubjectOnTheRoster_IsValid_WithTheirFacts(string scopeKey, int userId, int homeDesk)
    {
        var result = await ValidateAsync(scopeKey, AnnotationAnchorKind.PersonDay, userId);

        result.Ok.Should().BeTrue();
        result.SubjectFacts.Should().Be(new SubjectFacts(userId, homeDesk, true));
    }

    [Theory]
    [InlineData("shifts:1:1", W.Carol, W.Desk1)]     // another job type
    [InlineData("shifts:1:1", W.Dan, W.Desk3)]       // another molecule
    [InlineData("shifts:1:1", W.Gus, W.Desk1)]       // GroupUser
    [InlineData("shifts:1:1", W.Ina, W.Desk1)]       // inactive
    [InlineData("shifts:1:1", W.Employee, W.Desk1)]  // no job type
    [InlineData("shifts:1:1", W.Pat, W.Desk4)]       // Project 2
    [InlineData("shifts:6:tech", W.Alice, W.Desk1)]
    public async Task ASubjectOutsideTheRoster_IsInvalid(string scopeKey, int userId, int homeDesk)
    {
        var result = await ShouldRejectAsync(scopeKey, AnnotationAnchorKind.PersonDay, userId,
            AnchorValidationError.Invalid, AnchorRejection.SubjectNotInRoster);

        result.SubjectFacts.Should().Be(new SubjectFacts(userId, homeDesk, false));
    }

    [Theory]
    [InlineData("shifts:1:1")]
    [InlineData("chores:1")]
    [InlineData("overview:1")]
    public async Task ASubjectThatDoesNotExist_IsInvalid_WithoutFacts(string scopeKey)
    {
        var result = await ShouldRejectAsync(scopeKey, AnnotationAnchorKind.PersonDay, 9999,
            AnchorValidationError.Invalid, AnchorRejection.SubjectNotInRoster);

        result.SubjectFacts.Should().Be(SubjectFacts.None);
    }

    [Fact]
    public async Task AnchorsWithoutASubject_CarryNoFacts()
    {
        (await ValidateAsync("shifts:1:1", AnnotationAnchorKind.ShiftSlot, W.AlhutMorning)).SubjectFacts
            .Should().Be(SubjectFacts.None);
        (await ValidateAsync("onduty:1", AnnotationAnchorKind.DutySlot, 0)).SubjectFacts.Should().Be(SubjectFacts.None);
        (await ValidateAsync("overview:1", AnnotationAnchorKind.DateHeader, 0)).SubjectFacts.Should().Be(SubjectFacts.None);
    }

    // ---- PersonDay: Chores roster ---------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Alice)]
    [InlineData(W.Bob)]
    [InlineData(W.Carol)]   // chores ignore job types
    [InlineData(W.Rina)]    // DoesChores = false, but a member of a chore category
    public async Task AChoresSubjectOnTheRoster_IsValid(int userId)
    {
        await ShouldAcceptAsync("chores:1", AnnotationAnchorKind.PersonDay, userId);
    }

    [Theory]
    [InlineData(W.Noa)]     // DoesChores = false and no chore category
    [InlineData(W.Mila)]    // Mil: Standard accounts only
    [InlineData(W.Gus)]
    [InlineData(W.Ina)]
    [InlineData(W.Dan)]     // another molecule
    public async Task AChoresSubjectOutsideTheRoster_IsInvalid(int userId)
    {
        await ShouldRejectAsync("chores:1", AnnotationAnchorKind.PersonDay, userId,
            AnchorValidationError.Invalid, AnchorRejection.SubjectNotInRoster);
    }

    // ---- PersonDay: Overview ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Alice)]
    [InlineData(W.Ina)]     // Overview lists inactive people under its "inactive" filter
    [InlineData(W.Noa)]
    public async Task AnOverviewSubjectOfTheDesk_IsValid(int userId)
    {
        var result = await ValidateAsync("overview:1", AnnotationAnchorKind.PersonDay, userId);

        result.Ok.Should().BeTrue();
        result.SubjectFacts.Should().Be(new SubjectFacts(userId, W.Desk1, true));
    }

    [Theory]
    [InlineData(W.Pat, W.Desk4)]
    [InlineData(W.Bob, W.Desk2)]    // same molecule, another desk
    public async Task AnOverviewSubjectFromAnotherDesk_IsForbidden(int userId, int homeDesk)
    {
        var result = await ShouldRejectAsync("overview:1", AnnotationAnchorKind.PersonDay, userId,
            AnchorValidationError.Forbidden, AnchorRejection.SubjectOtherDesk);

        result.SubjectFacts.Should().Be(new SubjectFacts(userId, homeDesk, false));
    }

    [Theory]
    [InlineData(W.Mila)]
    [InlineData(W.Gus)]
    public async Task AnOverviewSubjectThatIsNotAStandardAccount_IsInvalid(int userId)
    {
        await ShouldRejectAsync("overview:1", AnnotationAnchorKind.PersonDay, userId,
            AnchorValidationError.Invalid, AnchorRejection.SubjectNotInRoster);
    }

    // ---- DutySlot ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0)]   // Hakam (built-in)
    [InlineData(1)]   // Lead (built-in)
    [InlineData(5)]   // active OnDutyTypeConfig
    public async Task AKnownDutyType_IsValid(int typeValue)
    {
        await ShouldAcceptAsync("onduty:1", AnnotationAnchorKind.DutySlot, typeValue);
    }

    [Theory]
    [InlineData(6)]   // inactive OnDutyTypeConfig
    [InlineData(2)]
    [InlineData(-1)]
    public async Task AnUnknownDutyType_IsInvalid(int typeValue)
    {
        await ShouldRejectAsync("onduty:1", AnnotationAnchorKind.DutySlot, typeValue,
            AnchorValidationError.Invalid, AnchorRejection.DutyTypeUnknown);
    }

    // ---- tab level: the tab itself ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts:1:1:tab4")]      // TextTab belongs to (1, Text)
    [InlineData("shifts:1:2:tab1")]      // Geo belongs to (1, Alhut)
    [InlineData("shifts:1:1:tab5")]      // TechTab belongs to (6, tech)
    [InlineData("shifts:6:tech:tab1")]
    [InlineData("shifts:1:1:tab99")]
    public async Task ATabOfAnotherCalendar_IsInvalid(string scopeKey)
    {
        await ShouldRejectAsync(scopeKey, AnnotationAnchorKind.DateHeader, 0,
            AnchorValidationError.Invalid, AnchorRejection.TabNotOnCalendar);
    }

    [Theory]
    [InlineData(AnnotationAnchorKind.DateHeader, 0)]
    [InlineData(AnnotationAnchorKind.ShiftSlot, W.AlhutEvening)]   // the inactive tab's own selection
    [InlineData(AnnotationAnchorKind.PersonDay, W.Bob)]
    public async Task AWriteToAnInactiveTab_IsInvalid(AnnotationAnchorKind kind, int targetId)
    {
        await ShouldRejectAsync("shifts:1:1:tab3", kind, targetId,
            AnchorValidationError.Invalid, AnchorRejection.TabInactive);
    }

    // ---- tab level: ShiftSlot ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts:1:1:tab1", W.AlhutMorning)]   // the tab's selection
    [InlineData("shifts:1:1:tab1", W.HomeShared)]     // HOME
    [InlineData("shifts:1:1:tab1", W.HomePmAlhut)]    // HOME_PM
    [InlineData("shifts:1:1:tab1", W.OfflineAlhut)]   // OFFLINE
    [InlineData("shifts:1:1:tab1", W.SharedTactical)] // a shared null-job-type row
    [InlineData("shifts:1:1:tab1", W.AreaShared)]     // a shared null-job-type area row
    [InlineData("shifts:1:1:tab2", W.AlhutEvening)]   // Tacti: empty selection = every row of the calendar
    [InlineData("shifts:1:1:tab2", W.AreaAlhut)]
    [InlineData("shifts:1:2:tab4", W.TextOnly)]
    [InlineData("shifts:1:2:tab4", W.SharedTactical)]
    [InlineData("shifts:6:tech:tab5", W.TechA)]
    [InlineData("shifts:6:tech:tab5", W.TechHome)]
    [InlineData("shifts:6:tech:tab5", W.TechOffline)]
    public async Task AShiftTypeInTheTabsView_IsValid(string scopeKey, int shiftTypeId)
    {
        await ShouldAcceptAsync(scopeKey, AnnotationAnchorKind.ShiftSlot, shiftTypeId);
    }

    [Theory]
    [InlineData("shifts:1:1:tab1", W.AlhutEvening)]   // on the calendar, not in Geo's view
    [InlineData("shifts:1:1:tab1", W.AreaAlhut)]
    [InlineData("shifts:1:2:tab4", W.TextEvening)]
    [InlineData("shifts:6:tech:tab5", W.TechB)]       // on Tech the explicit selection governs
    [InlineData("shifts:6:tech:tab5", W.AreaShared)]  // ...also for a null-job-type area row
    public async Task AShiftTypeOutsideTheTabsView_IsInvalid(string scopeKey, int shiftTypeId)
    {
        await ShouldRejectAsync(scopeKey, AnnotationAnchorKind.ShiftSlot, shiftTypeId,
            AnchorValidationError.Invalid, AnchorRejection.ShiftTypeNotOnTab);
    }

    [Fact]
    public async Task AShiftTypeOffTheCalendar_IsRefusedAsSuchOnATabToo()
    {
        await ShouldRejectAsync("shifts:1:1:tab1", AnnotationAnchorKind.ShiftSlot, W.TextOnly,
            AnchorValidationError.Invalid, AnchorRejection.ShiftTypeNotOnCalendar);
    }

    // ---- tab level: PersonDay (R90) ---------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Alice)]   // Desk1 is Geo's desk
    [InlineData(W.Mila)]
    [InlineData(W.Bob)]     // Desk2, cross-over: live AlhutMorning on D
    public async Task ASubjectOnTheTabRoster_IsValid(int userId)
    {
        var result = await ValidateAsync("shifts:1:1:tab1", AnnotationAnchorKind.PersonDay, userId);

        result.Ok.Should().BeTrue("user {0} is on Geo's roster (rejected: {1})", userId, result.Reason);
        result.SubjectFacts.InRoster.Should().BeTrue();
    }

    [Theory]
    [InlineData(W.Hana, W.Desk2)]    // live HOME_PM on D: HOME shows on every tab but pulls nobody onto one (L31)
    [InlineData(W.Frank, W.Desk2)]   // live AlhutEvening on D: not a shift type Geo shows
    [InlineData(W.Gil, W.Desk2)]     // live AreaShared on D: an area type without molecule is not in the calendar's assignments
    [InlineData(W.Eve, W.Desk2)]     // her only assignment is 40 days away
    [InlineData(W.Carol, W.Desk1)]   // Geo's desk, but not on the Alhut roster: the tab roster is a subset of it
    [InlineData(W.Gus, W.Desk1)]
    public async Task ASubjectOffTheTabRoster_IsInvalid(int userId, int homeDesk)
    {
        var result = await ShouldRejectAsync("shifts:1:1:tab1", AnnotationAnchorKind.PersonDay, userId,
            AnchorValidationError.Invalid, AnchorRejection.SubjectNotInRoster);

        result.SubjectFacts.Should().Be(new SubjectFacts(userId, homeDesk, false));
    }

    [Theory]
    [InlineData(30, true)]     // assignment on D-30
    [InlineData(-30, true)]    // assignment on D+30
    [InlineData(31, false)]    // assignment on D-31
    [InlineData(-31, false)]   // assignment on D+31
    [InlineData(0, true)]
    public async Task ACrossOverRow_CountsWithinThirtyDaysOfTheAnchorDate(int anchorOffsetFromAssignment, bool accepted)
    {
        // R90: Eve (Desk2, not one of Geo's desks) has ONE live AlhutMorning assignment, on EveDate. An anchor on
        // EveDate+30 sees it on D-30; an anchor on EveDate-30 sees it on D+30.
        var anchorDate = W.EveDate.AddDays(anchorOffsetFromAssignment);

        var result = await ValidateAsync("shifts:1:1:tab1", AnnotationAnchorKind.PersonDay, W.Eve, anchorDate);

        result.Ok.Should().Be(accepted);
        result.SubjectFacts.Should().Be(new SubjectFacts(W.Eve, W.Desk2, accepted));
    }

    [Theory]
    [InlineData(W.Frank)]
    [InlineData(W.Eve)]
    [InlineData(W.Alice)]
    public async Task ATabWithoutDesks_KeepsTheWholeRoster(int userId)
    {
        await ShouldAcceptAsync("shifts:1:1:tab2", AnnotationAnchorKind.PersonDay, userId);
    }

    [Fact]
    public async Task ATabWithoutDesks_IsStillASubsetOfTheRoster()
    {
        await ShouldRejectAsync("shifts:1:1:tab2", AnnotationAnchorKind.PersonDay, W.Carol,
            AnchorValidationError.Invalid, AnchorRejection.SubjectNotInRoster);
    }

    [Fact]
    public async Task TheTextTabsRoster_IsItsDesksTextPeople()
    {
        await ShouldAcceptAsync("shifts:1:2:tab4", AnnotationAnchorKind.PersonDay, W.Tali);
        await ShouldRejectAsync("shifts:1:2:tab4", AnnotationAnchorKind.PersonDay, W.Carol,
            AnchorValidationError.Invalid, AnchorRejection.SubjectNotInRoster);
    }
}
