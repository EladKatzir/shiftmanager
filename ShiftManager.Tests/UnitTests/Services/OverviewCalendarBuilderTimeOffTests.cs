using System.Globalization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// EVT-03 (D5, D28, AC 11, DEF-TEAMX): the Overview/Team builder must show a person's approved time off and chores
/// wherever the person is a row of an AUTHORIZED view. Before the fix the builder read <c>TimeOffRequests</c> and
/// <c>Chores</c> through the tenant query filter of the VIEWER's active desk, so Team for another desk dropped them.
///
/// <para>With the calendar annotations switch ON (<see cref="IAnnotationFeature"/>) the two loads run
/// <c>IgnoreQueryFilters()</c> strictly over the row users the caller passed in (the caller has already authorized
/// the desk), keep only <c>Approved</c> requests and collapse the fan-out copies of one leave
/// (<c>LeaveGroupId ?? Id</c>). With the switch OFF they are exactly today's tenant-filtered loads.</para>
///
/// <para>Real SQLite over the FND-01 <see cref="CalendarAnnotationWorld"/>; the builder runs over a context that
/// carries the tenant query filters of the VIEWER's active desk, as a request's context does in production, so a
/// missing <c>IgnoreQueryFilters()</c> shows up as a missing badge instead of passing on an unfiltered context.</para>
///
/// <para>Subjects: Alice (Desk1, Alhut), Bob (Desk2, Alhut), Dan (Desk3, Molecule 2). The week under test starts on
/// <see cref="CalendarAnnotationWorld.D"/>.</para>
/// </summary>
public sealed class OverviewCalendarBuilderTimeOffTests : IDisposable
{
    private static readonly DateOnly Start = W.D;
    private static readonly DateOnly End = W.D.AddDays(6);

    private readonly CalendarAnnotationWorld _world = W.Create();
    private readonly List<AppDbContext> _contexts = new();

    public void Dispose()
    {
        foreach (var context in _contexts) context.Dispose();
        _world.Dispose();
    }

    // ---- cross-desk positives (switch ON) -------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_TeamOfAnotherDesk_ShowsTheApprovedVacationOfTheViewedDesksPerson()
    {
        AddLeave(W.Alice, W.Desk1, Start.AddDays(1), Start.AddDays(2));

        var (vm, _) = await BuildAsync(viewerDesk: W.Desk2, viewedDesk: W.Desk1, switchOn: true, W.Alice);

        Cell(vm, W.Alice, Start).Overlay.Should().BeNull("the leave starts the next day");
        OverlayOf(vm, W.Alice, Start.AddDays(1)).HasVacation.Should().BeTrue();
        OverlayOf(vm, W.Alice, Start.AddDays(2)).HasVacation.Should().BeTrue();
        Cell(vm, W.Alice, Start.AddDays(3)).Overlay.Should().BeNull("the leave ended the day before");
    }

    [Fact]
    public async Task SwitchOn_TeamOfAnotherDesk_ShowsTheDayAtLabelNotTheVacationBadge()
    {
        AddLeave(W.Alice, W.Desk1, Start.AddDays(2), Start.AddDays(2), type: TimeOffType.DayAt, label: "Beach");

        var (vm, _) = await BuildAsync(W.Desk2, W.Desk1, switchOn: true, W.Alice);

        var overlay = OverlayOf(vm, W.Alice, Start.AddDays(2));
        overlay.DayAtLabel.Should().Be("Beach");
        overlay.HasVacation.Should().BeFalse("a Day-at request renders as its own label, never the palm-tree (PDR-06 keeps today's mapping)");
    }

    [Fact]
    public async Task SwitchOn_AfterRendersAsTheVacationBadge_AsToday()
    {
        // PDR-06 (a): "After" is rendered as today — the same badge as Vacation; no new distinction is introduced.
        AddLeave(W.Alice, W.Desk1, Start.AddDays(3), Start.AddDays(3), type: TimeOffType.After);

        var (vm, _) = await BuildAsync(W.Desk2, W.Desk1, switchOn: true, W.Alice);

        var overlay = OverlayOf(vm, W.Alice, Start.AddDays(3));
        overlay.HasVacation.Should().BeTrue();
        overlay.DayAtLabel.Should().BeNull();
    }

    [Fact]
    public async Task SwitchOn_TeamOfAnotherDesk_ShowsTheChoresOfTheViewedDesksPerson()
    {
        AddChoreType(id: 1, nameEn: "Kitchen duty");
        AddChore(W.Alice, W.Desk1, Start.AddDays(1), "ignored title", choreTypeId: 1); // named by its type
        AddChore(W.Alice, W.Desk1, Start.AddDays(1), "Guard");                         // untyped: named by its title

        var (vm, _) = await BuildAsync(W.Desk2, W.Desk1, switchOn: true, W.Alice);

        var chores = Cell(vm, W.Alice, Start.AddDays(1)).Assignments.Where(a => a.Role == "chore").Select(a => a.Name);
        chores.Should().BeEquivalentTo("Kitchen duty", "Guard");
        Cell(vm, W.Alice, Start).Assignments.Should().BeEmpty();
    }

    [Fact]
    public async Task SwitchOn_ALeaveStampedOnAnotherDeskThanTheViewersAndTheRowsIsStillShown()
    {
        // The leave of a desk-1 person was entered (and stamped) on desk 3; the viewer sits on desk 2. The rows are
        // the authorized set, so the stamp is irrelevant.
        AddLeave(W.Alice, W.Desk3, Start.AddDays(4), Start.AddDays(4));

        var (vm, _) = await BuildAsync(W.Desk2, W.Desk1, switchOn: true, W.Alice);

        OverlayOf(vm, W.Alice, Start.AddDays(4)).HasVacation.Should().BeTrue();
    }

    [Fact]
    public async Task SwitchOn_ARequestCrossingTheWindowEdgesRendersOnlyTheVisibleDays()
    {
        AddLeave(W.Alice, W.Desk1, Start.AddDays(-4), Start.AddDays(1));   // enters from before the window
        AddLeave(W.Bob, W.Desk2, Start.AddDays(5), Start.AddDays(12));     // runs past the window end

        var (vm, _) = await BuildAsync(W.Desk3, W.Desk1, switchOn: true, W.Alice, W.Bob);

        VacationDays(vm, W.Alice).Should().Equal(Start, Start.AddDays(1));
        VacationDays(vm, W.Bob).Should().Equal(End.AddDays(-1), End);
    }

    // ---- status filter (switch ON): only Approved ----------------------------------------------------------------

    [Theory]
    [InlineData(RequestStatus.Pending)]
    [InlineData(RequestStatus.PendingSecondApproval)]
    [InlineData(RequestStatus.Declined)]
    [InlineData(RequestStatus.Canceled)]
    public async Task SwitchOn_ARequestThatIsNotApprovedIsNeverRenderedAsLeave(RequestStatus status)
    {
        AddLeave(W.Alice, W.Desk1, Start.AddDays(1), Start.AddDays(2), status: status);
        AddLeave(W.Alice, W.Desk1, Start.AddDays(3), Start.AddDays(3), status: status, type: TimeOffType.DayAt, label: "Beach");

        var (vm, _) = await BuildAsync(W.Desk2, W.Desk1, switchOn: true, W.Alice);

        vm.Rows.Single().Cells.Values.Should().OnlyContain(c => c.Overlay == null,
            "{0} requests are not leave (AC 11, NT-21)", status);
    }

    [Fact]
    public async Task SwitchOn_ACanceledChoreIsNeverRendered()
    {
        AddChore(W.Alice, W.Desk1, Start.AddDays(1), "Kitchen", canceled: true);

        var (vm, _) = await BuildAsync(W.Desk2, W.Desk1, switchOn: true, W.Alice);

        vm.Rows.Single().Cells.Values.Should().OnlyContain(c => c.Assignments.Count == 0);
    }

    // ---- fan-out copies --------------------------------------------------------------------------------------------

    [Fact]
    public void CollapseFanOutCopies_KeepsOneRequestPerLogicalLeave()
    {
        var group = Guid.NewGuid();
        var requests = new List<TimeOffRequest>
        {
            Request(id: 12, W.Alice, W.Desk2, group),   // fan-out copy on desk 2
            Request(id: 11, W.Alice, W.Desk1, group),   // the primary on desk 1
            Request(id: 13, W.Alice, W.Desk1, null),    // an ordinary leave of the same person: its own logical leave
            Request(id: 14, W.Alice, W.Desk1, null),    // another ordinary leave: not merged with it
            Request(id: 21, W.Bob, W.Desk2, Guid.NewGuid()), // a different group
            Request(id: 31, W.Bob, W.Desk2, group)           // the same group id on another person: never merged with Alice's
        };

        var kept = OverviewCalendarBuilder.CollapseFanOutCopies(requests);

        kept.Select(r => r.Id).Should().Equal(11, 13, 14, 21, 31);
    }

    [Fact]
    public async Task SwitchOn_TwoFanOutCopiesOfOneLeaveRenderOnce()
    {
        var group = Guid.NewGuid();
        AddLeave(W.Alice, W.Desk1, Start.AddDays(1), Start.AddDays(1), type: TimeOffType.DayAt, label: "Beach", group: group);
        AddLeave(W.Alice, W.Desk2, Start.AddDays(1), Start.AddDays(1), type: TimeOffType.DayAt, label: "Beach", group: group);

        var (vm, db) = await BuildAsync(W.Desk3, W.Desk1, switchOn: true, W.Alice);

        var overlay = OverlayOf(vm, W.Alice, Start.AddDays(1));
        overlay.DayAtLabel.Should().Be("Beach");
        overlay.HasVacation.Should().BeFalse();
        VacationDays(vm, W.Alice).Should().BeEmpty();
        db.ChangeTracker.Entries<TimeOffRequest>().Should().HaveCount(2,
            "both copies are read (the viewer's desk holds neither); the collapse happens after the load");
    }

    // ---- authorized set only --------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_RowsOutsideTheAuthorizedUserSetAreNeverLoaded()
    {
        AddLeave(W.Alice, W.Desk1, Start.AddDays(1), Start.AddDays(1));
        AddChore(W.Alice, W.Desk1, Start.AddDays(1), "Kitchen");
        // People the caller did NOT pass in: same desk, another desk of the molecule, another molecule.
        AddLeave(W.Carol, W.Desk1, Start.AddDays(1), Start.AddDays(1));
        AddChore(W.Carol, W.Desk1, Start.AddDays(1), "Secret-Carol");
        AddLeave(W.Bob, W.Desk2, Start.AddDays(1), Start.AddDays(1));
        AddChore(W.Bob, W.Desk2, Start.AddDays(1), "Secret-Bob");
        AddLeave(W.Dan, W.Desk3, Start.AddDays(1), Start.AddDays(1));
        AddChore(W.Dan, W.Desk3, Start.AddDays(1), "Secret-Dan");

        var (vm, db) = await BuildAsync(W.Desk2, W.Desk1, switchOn: true, W.Alice);

        vm.Rows.Select(r => r.Id).Should().Equal($"user-{W.Alice}");
        db.ChangeTracker.Entries<TimeOffRequest>().Select(e => e.Entity.UserId).Distinct()
            .Should().Equal(new[] { W.Alice }, "the loads are filtered by the caller's row users in the query itself");
        db.ChangeTracker.Entries<Chore>().Select(e => e.Entity.UserId).Distinct()
            .Should().Equal(new[] { W.Alice });
    }

    [Fact]
    public async Task SwitchOn_TheOverviewRosterOfADesk_ShowsItsPeoplesLeaveAndChoresWhateverDeskStampedThem()
    {
        // The Overview roster comes from CalendarRosterQueries.UsersForOverview (FND-01): the desk's Standard accounts.
        AddLeave(W.Alice, W.Desk2, Start.AddDays(1), Start.AddDays(1));          // desk-1 person, request stamped on desk 2
        AddChore(W.Carol, W.Desk2, Start.AddDays(2), "Kitchen");                  // desk-1 person, chore stamped on desk 2
        AddLeave(W.Bob, W.Desk2, Start.AddDays(1), Start.AddDays(1));            // desk-2 person: not on this roster

        var db = TrackedContext(W.Desk1);
        // SECURITY-AUDITED: SAFE — test fixture; the roster predicate re-scopes to the desk under test.
        var roster = await CalendarRosterQueries.UsersForOverview(db.Users.IgnoreQueryFilters(), W.Desk1)
            .Where(u => u.IsActive).OrderBy(u => u.Id).ToListAsync();
        var vm = await NewBuilder(db, switchOn: true).BuildAsync(W.Desk1, roster, Start, End, "week", canEditNotes: false);

        OverlayOf(vm, W.Alice, Start.AddDays(1)).HasVacation.Should().BeTrue();
        Cell(vm, W.Carol, Start.AddDays(2)).Assignments.Should().ContainSingle(a => a.Role == "chore" && a.Name == "Kitchen");
        vm.Rows.Should().NotContain(r => r.Id == $"user-{W.Bob}");
    }

    [Fact]
    public async Task SwitchOn_OverviewCountsAreNotInflatedByFanOutCopies()
    {
        // Three desks hold a copy of one leave of Alice; every day of it must count once.
        var group = Guid.NewGuid();
        AddLeave(W.Alice, W.Desk1, Start.AddDays(1), Start.AddDays(3), group: group);
        AddLeave(W.Alice, W.Desk2, Start.AddDays(1), Start.AddDays(3), group: group);
        AddLeave(W.Alice, W.Desk3, Start.AddDays(1), Start.AddDays(3), group: group);
        AddLeave(W.Carol, W.Desk1, Start.AddDays(2), Start.AddDays(2));

        var (vm, _) = await BuildAsync(W.Desk1, W.Desk1, switchOn: true, W.Alice, W.Carol);

        VacationDays(vm, W.Alice).Should().Equal(Start.AddDays(1), Start.AddDays(2), Start.AddDays(3));
        VacationDays(vm, W.Carol).Should().Equal(Start.AddDays(2));
        vm.Rows.Sum(r => r.Cells.Values.Count(c => c.Overlay?.HasVacation == true)).Should().Be(4);
    }

    // ---- switch OFF: today's tenant-filtered loads ----------------------------------------------------------------

    [Fact]
    public async Task SwitchOff_TeamOfAnotherDesk_StillDropsTheViewedDesksLeaveAndChores_AsToday()
    {
        AddLeave(W.Alice, W.Desk1, Start.AddDays(1), Start.AddDays(2));
        AddChore(W.Alice, W.Desk1, Start.AddDays(1), "Kitchen");

        var (vm, _) = await BuildAsync(W.Desk2, W.Desk1, switchOn: false, W.Alice);

        vm.Rows.Single().Cells.Values.Should().OnlyContain(c => c.Overlay == null && c.Assignments.Count == 0,
            "switch off is exactly today's tenant-filtered result (DEF-TEAMX stays until the switch is on)");
    }

    [Fact]
    public async Task SwitchOff_ReadsTheRowsStampedOnTheViewersDeskOnly_AsToday()
    {
        AddLeave(W.Alice, W.Desk1, Start.AddDays(1), Start.AddDays(1));   // not the viewer's desk: invisible
        AddLeave(W.Alice, W.Desk2, Start.AddDays(2), Start.AddDays(2));   // the viewer's desk: visible
        AddChore(W.Alice, W.Desk1, Start.AddDays(1), "Hidden-chore");
        AddChore(W.Alice, W.Desk2, Start.AddDays(2), "Visible-chore");

        var (vm, db) = await BuildAsync(W.Desk2, W.Desk1, switchOn: false, W.Alice);

        VacationDays(vm, W.Alice).Should().Equal(Start.AddDays(2));
        Cell(vm, W.Alice, Start.AddDays(2)).Assignments.Should().ContainSingle(a => a.Name == "Visible-chore");
        Cell(vm, W.Alice, Start.AddDays(1)).Assignments.Should().BeEmpty();
        db.ChangeTracker.Entries<TimeOffRequest>().Should().OnlyContain(e => e.Entity.CompanyId == W.Desk2);
        db.ChangeTracker.Entries<Chore>().Should().OnlyContain(e => e.Entity.CompanyId == W.Desk2);
    }

    [Fact]
    public async Task SwitchOff_StillShowsOnlyApprovedAndCollapsesNothingExtra()
    {
        AddLeave(W.Alice, W.Desk2, Start.AddDays(1), Start.AddDays(1), status: RequestStatus.Pending);
        AddLeave(W.Alice, W.Desk2, Start.AddDays(2), Start.AddDays(2));

        var (vm, _) = await BuildAsync(W.Desk2, W.Desk2, switchOn: false, W.Alice);

        VacationDays(vm, W.Alice).Should().Equal(Start.AddDays(2));
    }

    [Fact]
    public async Task TheSwitchIsReadThroughIAnnotationFeature_OncePerBuild()
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(true);
        AddLeave(W.Alice, W.Desk1, Start, Start);
        var db = TrackedContext(W.Desk2);

        var vm = await NewBuilder(db, feature.Object).BuildAsync(
            W.Desk1, Rows(W.Alice), Start, End, "week", canEditNotes: false);

        feature.Verify(f => f.IsEnabledAsync(), Times.Once);
        OverlayOf(vm, W.Alice, Start).HasVacation.Should().BeTrue();
    }

    // ---- fixture helpers ------------------------------------------------------------------------------------------

    private async Task<(ExcelCalendarTableViewModel Vm, AppDbContext Db)> BuildAsync(
        int viewerDesk, int viewedDesk, bool switchOn, params int[] rowUserIds)
    {
        var db = TrackedContext(viewerDesk);
        var vm = await NewBuilder(db, switchOn).BuildAsync(
            viewedDesk, Rows(rowUserIds), Start, End, "week", canEditNotes: false);
        return (vm, db);
    }

    /// <summary>The caller's already-authorized row users, read through the unfiltered fixture context.</summary>
    private List<AppUser> Rows(params int[] userIds)
    {
        // SECURITY-AUDITED: SAFE — test fixture; reads the seeded users by id to hand them to the builder as rows.
        return _world.Db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => userIds.Contains(u.Id)).OrderBy(u => u.Id).ToList();
    }

    /// <summary>A context carrying the tenant query filters of <paramref name="viewerDesk"/> (the VIEWER's active desk).</summary>
    private AppDbContext TrackedContext(int viewerDesk)
    {
        var db = _world.ContextFor(viewerDesk);
        _contexts.Add(db);
        return db;
    }

    private static OverviewCalendarBuilder NewBuilder(AppDbContext db, bool switchOn) =>
        OverviewBuilderFactory.Create(db, switchOn);

    private static OverviewCalendarBuilder NewBuilder(AppDbContext db, IAnnotationFeature feature) =>
        OverviewBuilderFactory.Create(db, feature);

    private static ExcelCalendarCell Cell(ExcelCalendarTableViewModel vm, int userId, DateOnly date) =>
        vm.Rows.Single(r => r.Id == string.Create(CultureInfo.InvariantCulture, $"user-{userId}")).Cells[date];

    private static ExcelCalendarOverlay OverlayOf(ExcelCalendarTableViewModel vm, int userId, DateOnly date)
    {
        var overlay = Cell(vm, userId, date).Overlay;
        overlay.Should().NotBeNull("person {0} carries leave on {1}", userId, date);
        return overlay!;
    }

    private static List<DateOnly> VacationDays(ExcelCalendarTableViewModel vm, int userId) =>
        vm.Rows.Single(r => r.Id == string.Create(CultureInfo.InvariantCulture, $"user-{userId}")).Cells
            .Where(kv => kv.Value.Overlay?.HasVacation == true).Select(kv => kv.Key).OrderBy(d => d).ToList();

    private int AddLeave(int userId, int companyId, DateOnly from, DateOnly to,
        RequestStatus status = RequestStatus.Approved, TimeOffType type = TimeOffType.Vacation,
        string? label = null, Guid? group = null)
    {
        var request = Request(0, userId, companyId, group);
        request.StartDate = from;
        request.EndDate = to;
        request.Status = status;
        request.Type = type;
        request.Label = label;
        _world.Db.TimeOffRequests.Add(request);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        return request.Id;
    }

    private void AddChoreType(int id, string nameEn)
    {
        _world.Db.ChoreTypes.Add(new ChoreType
        {
            Id = id,
            MoleculeId = W.Molecule1,
            Name = nameEn,
            DisplayName = nameEn,
            NameEn = nameEn,
            CreatedByUserId = W.Owner
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private void AddChore(int userId, int companyId, DateOnly date, string title, bool canceled = false,
        int? choreTypeId = null)
    {
        _world.Db.Chores.Add(new Chore
        {
            CompanyId = companyId,
            MoleculeId = W.Molecule1,
            ChoreTypeId = choreTypeId,
            UserId = userId,
            Date = date,
            Title = title,
            CreatedBy = W.Owner,
            CreatedAt = DateTime.UtcNow,
            CanceledAt = canceled ? DateTime.UtcNow : null
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private static TimeOffRequest Request(int id, int userId, int companyId, Guid? group) => new()
    {
        Id = id,
        UserId = userId,
        CompanyId = companyId,
        LeaveGroupId = group,
        Status = RequestStatus.Approved,
        Type = TimeOffType.Vacation
    };
}
