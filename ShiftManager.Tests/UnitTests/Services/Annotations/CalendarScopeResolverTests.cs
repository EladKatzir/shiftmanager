using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// FND-01: <see cref="ICalendarScopeResolver"/> turns a client ScopeKey into the calendar a caller may read — parse,
/// then the Project bound (the calendar's Project must be the caller's ACTIVE desk's Project, even for an Owner with
/// Project-scoped grants in both Projects), then the per-kind viewability of 05 §3 (R91 for On-Duty).
///
/// <para>Real SQLite, two Projects (<see cref="CalendarAnnotationWorld"/>); every request runs the real
/// <c>TenantResolver</c> (Owner selector / member cookie) and the real <c>GrantService</c> over a context that carries
/// the tenant query filters of the request's active desk.</para>
/// </summary>
public sealed class CalendarScopeResolverTests : IDisposable
{
    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    private async Task<CalendarContext> ResolveAsync(int userId, string? scopeKey, int? switchedDesk = null)
    {
        using var caller = _world.As(userId, switchedDesk);
        return await W.Resolver(caller).ResolveAsync(scopeKey!, userId);
    }

    private async Task ShouldBeNotFoundAsync(int userId, string scopeKey, int? switchedDesk = null)
    {
        var context = await ResolveAsync(userId, scopeKey, switchedDesk);
        context.CanView.Should().BeFalse("{0} must not resolve for user {1}", scopeKey, userId);
        context.Ref.Should().BeNull();
        context.ProjectId.Should().BeNull();
        context.ReadOnlyReason.Should().BeNull();
    }

    private async Task<CalendarContext> ShouldBeWritableAsync(int userId, string scopeKey, int projectId,
        int? switchedDesk = null)
    {
        var context = await ResolveAsync(userId, scopeKey, switchedDesk);
        context.CanView.Should().BeTrue("{0} must resolve for user {1}", scopeKey, userId);
        context.Ref!.ScopeKey.Should().Be(scopeKey);
        context.ProjectId.Should().Be(projectId);
        context.ReadOnlyReason.Should().BeNull();
        return context;
    }

    // ---- Project bound ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts:4:3")]
    [InlineData("chores:4")]
    [InlineData("onduty:3")]
    [InlineData("overview:4")]
    public async Task AProject2Calendar_IsNotFoundForAProject1Owner_EvenWithProjectScopedGrantsThere(string scopeKey)
    {
        // The Owner holds ViewShifts/ViewAllShifts/ViewChores/EditOnCallCalendar scoped to Project 2 and ViewAllAreas,
        // so every per-kind rule alone would say yes: the Project bound must refuse first.
        await ShouldBeNotFoundAsync(W.Owner, scopeKey);
    }

    [Fact]
    public async Task TheOwnersProject1Calendars_Resolve()
    {
        await ShouldBeWritableAsync(W.Owner, "shifts:1:1", W.Project1);
        await ShouldBeWritableAsync(W.Owner, "shifts:6:tech", W.Project1);
        await ShouldBeWritableAsync(W.Owner, "chores:2", W.Project1);
        await ShouldBeWritableAsync(W.Owner, "onduty:2", W.Project1);
        await ShouldBeWritableAsync(W.Owner, "overview:1", W.Project1);
    }

    [Fact]
    public async Task AnOwnerWhoSelectedAProject2Desk_IsBoundToProject2()
    {
        await ShouldBeWritableAsync(W.Owner, "shifts:4:3", W.Project2, switchedDesk: W.Desk4);
        await ShouldBeWritableAsync(W.Owner, "overview:4", W.Project2, switchedDesk: W.Desk4);
        await ShouldBeWritableAsync(W.Owner, "onduty:3", W.Project2, switchedDesk: W.Desk4);

        await ShouldBeNotFoundAsync(W.Owner, "shifts:1:1", switchedDesk: W.Desk4);
        await ShouldBeNotFoundAsync(W.Owner, "overview:1", switchedDesk: W.Desk4);
        // R91: the home desk's area (Area 1) drops out once the active desk is in another Project
        await ShouldBeNotFoundAsync(W.Owner, "onduty:1", switchedDesk: W.Desk4);
    }

    [Fact]
    public async Task AProject2User_GetsNothingFromProject1()
    {
        await ShouldBeWritableAsync(W.P2User, "overview:4", W.Project2);
        await ShouldBeWritableAsync(W.P2User, "shifts:4:3", W.Project2);
        await ShouldBeNotFoundAsync(W.P2User, "overview:1");
        await ShouldBeNotFoundAsync(W.P2User, "onduty:1");
        await ShouldBeNotFoundAsync(W.P2User, "chores:1");
    }

    // ---- On-Duty (R91) -------------------------------------------------------------------------------------------

    [Fact]
    public async Task AViewAllAreasHolder_SeesEveryActiveAreaOfTheirProject_AndNoneOfTheOther()
    {
        await ShouldBeWritableAsync(W.AreaViewer, "onduty:1", W.Project1);
        await ShouldBeWritableAsync(W.AreaViewer, "onduty:2", W.Project1);
        await ShouldBeNotFoundAsync(W.AreaViewer, "onduty:4"); // inactive area of Project 1
        await ShouldBeNotFoundAsync(W.AreaViewer, "onduty:3"); // Project 2
    }

    [Fact]
    public async Task WithoutViewAllAreas_OnlyTheHomeDesksAreaAndOnCallGrantAreasResolve()
    {
        // No grant: the home desk's area only
        await ShouldBeWritableAsync(W.Employee, "onduty:1", W.Project1);
        await ShouldBeNotFoundAsync(W.Employee, "onduty:2");

        // Home Area 2 + EditOnCallCalendar at Molecule 1 → Area 1
        await ShouldBeWritableAsync(W.OnCallEditor, "onduty:2", W.Project1);
        await ShouldBeWritableAsync(W.OnCallEditor, "onduty:1", W.Project1);
        await ShouldBeNotFoundAsync(W.OnCallEditor, "onduty:3");
    }

    [Fact]
    public async Task AnAreaGrantThatIsNotAnOnCallGrant_DoesNotOpenTheArea()
    {
        // R91: deliberately narrower than the On-Call page, which offers the area of ANY grant row with an AreaId
        // (OnCall.cshtml.cs:288-311, DEF-OCAREA). ViewChores at Area 1 is such a row.
        await ShouldBeWritableAsync(W.AreaChoreViewer, "onduty:2", W.Project1);
        await ShouldBeNotFoundAsync(W.AreaChoreViewer, "onduty:1");
    }

    [Fact]
    public async Task OwnArea_IsTheHomeDesksArea_NotTheSwitchedDesks()
    {
        // R91 mirrors OnCall.cshtml.cs:276-286: AppUser.CompanyId → Company.Molecule.AreaId. MultiDesk's home desk
        // is in Area 1; switched to Desk7 (Area 2, same Project) Area 2 is not "own".
        await ShouldBeWritableAsync(W.MultiDesk, "onduty:1", W.Project1, switchedDesk: W.Desk7);
        await ShouldBeNotFoundAsync(W.MultiDesk, "onduty:2", switchedDesk: W.Desk7);
    }

    // ---- Overview --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OverviewOfATeamVisibleDesk_IsReadableAndReadOnly()
    {
        var context = await ResolveAsync(W.Lead, "overview:2");

        context.CanView.Should().BeTrue();
        context.Ref.Should().Be(CalendarRef.Overview(W.Desk2));
        context.ProjectId.Should().Be(W.Project1);
        context.ReadOnlyReason.Should().Be(CalendarReadOnlyReason.TeamProjection);
    }

    [Fact]
    public async Task OverviewOfTheActiveDesk_IsWritable_EvenWhenItIsAlsoTeamVisible()
    {
        await ShouldBeWritableAsync(W.Lead, "overview:1", W.Project1);
        await ShouldBeWritableAsync(W.Employee, "overview:1", W.Project1);
    }

    [Theory]
    [InlineData(W.Lead, "overview:3")]       // Desk3 is in Molecule 2: outside the Lead's ViewAllShifts
    [InlineData(W.Lead, "overview:4")]
    [InlineData(W.Employee, "overview:2")]   // no grant: only the active desk
    [InlineData(W.Employee, "overview:99")]  // no such desk
    public async Task OverviewOfADeskThatIsNeitherActiveNorTeamVisible_IsNotFound(int userId, string scopeKey)
    {
        await ShouldBeNotFoundAsync(userId, scopeKey);
    }

    // ---- switched desk ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASwitchedDesk_IsTheActiveDesk_ReadableAndWritable()
    {
        await ShouldBeWritableAsync(W.MultiDesk, "overview:7", W.Project1, switchedDesk: W.Desk7);
        await ShouldBeWritableAsync(W.MultiDesk, "chores:7", W.Project1, switchedDesk: W.Desk7);

        // The home desk is no longer the active desk, and MultiDesk has no grant that reaches it.
        await ShouldBeNotFoundAsync(W.MultiDesk, "overview:1", switchedDesk: W.Desk7);
        await ShouldBeNotFoundAsync(W.MultiDesk, "shifts:1:1", switchedDesk: W.Desk7);
        await ShouldBeNotFoundAsync(W.MultiDesk, "chores:1", switchedDesk: W.Desk7);
    }

    [Fact]
    public async Task WithoutASwitch_TheHomeDeskIsTheActiveDesk()
    {
        await ShouldBeWritableAsync(W.MultiDesk, "overview:1", W.Project1);
        await ShouldBeWritableAsync(W.MultiDesk, "shifts:1:1", W.Project1);
        await ShouldBeWritableAsync(W.MultiDesk, "chores:1", W.Project1);
        await ShouldBeNotFoundAsync(W.MultiDesk, "overview:7");
    }

    // ---- Shifts ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ShiftsCalendars_FollowShiftCalendarAccess()
    {
        // own molecule (Desk1 → Molecule 1), both of its job types and its tabs
        await ShouldBeWritableAsync(W.Employee, "shifts:1:1", W.Project1);
        await ShouldBeWritableAsync(W.Employee, "shifts:1:2", W.Project1);
        await ShouldBeWritableAsync(W.Employee, "shifts:1:1:tab1", W.Project1);
        await ShouldBeWritableAsync(W.Employee, "shifts:1:2:tab4", W.Project1);
        // no ViewShifts: another molecule is not viewable
        await ShouldBeNotFoundAsync(W.Employee, "shifts:2:1");
        await ShouldBeNotFoundAsync(W.Employee, "shifts:6:tech");
        // ViewShifts at Molecule 2
        await ShouldBeWritableAsync(W.M2ShiftViewer, "shifts:2:1", W.Project1);
        // ViewAllShifts is a Team grant, not a Shifts-calendar grant (ShiftCalendarAccess reads ViewShifts)
        await ShouldBeNotFoundAsync(W.Lead, "shifts:2:1");
    }

    [Theory]
    [InlineData("shifts:6:1")]      // Tech calendar with a job type
    [InlineData("shifts:7:tech")]   // Workforce molecule without job types: there is no tech calendar
    [InlineData("shifts:1:tech")]   // Workforce molecule: a job type is required
    [InlineData("shifts:1:3")]      // a job type Molecule 1 cannot resolve (Area 3)
    [InlineData("shifts:8:1")]      // inactive molecule
    [InlineData("shifts:99:1")]     // no such molecule
    [InlineData("chores:8")]
    [InlineData("chores:99")]
    [InlineData("onduty:99")]
    public async Task CalendarsThatDoNotExist_AreNotFound_EvenForTheOwner(string scopeKey)
    {
        await ShouldBeNotFoundAsync(W.Owner, scopeKey);
    }

    [Theory]
    [InlineData("shifts:1:1:tab4")]   // TextTab belongs to (1, Text)
    [InlineData("shifts:1:2:tab1")]   // Geo belongs to (1, Alhut)
    [InlineData("shifts:6:tech:tab1")]
    [InlineData("shifts:1:1:tab5")]   // TechTab belongs to (6, tech)
    [InlineData("shifts:1:1:tab99")]
    public async Task ATabOfAnotherCalendar_IsNotFound(string scopeKey)
    {
        await ShouldBeNotFoundAsync(W.Owner, scopeKey);
    }

    [Fact]
    public async Task AnInactiveTab_IsReadable_ButReadOnly()
    {
        var context = await ResolveAsync(W.Employee, "shifts:1:1:tab3");

        context.CanView.Should().BeTrue("PDR-12: an inactive tab's level stays readable");
        context.Ref.Should().Be(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabOldInactive));
        context.ProjectId.Should().Be(W.Project1);
        context.ReadOnlyReason.Should().Be(CalendarReadOnlyReason.InactiveTab);
    }

    // ---- Chores ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ChoresCalendars_FollowViewChoresAssignChoresAndTheActiveDesksMolecule()
    {
        await ShouldBeWritableAsync(W.Employee, "chores:1", W.Project1);
        await ShouldBeNotFoundAsync(W.Employee, "chores:2");

        await ShouldBeWritableAsync(W.ChoreAssigner, "chores:2", W.Project1);
        await ShouldBeWritableAsync(W.ChoreAssigner, "chores:1", W.Project1);
        await ShouldBeNotFoundAsync(W.ChoreAssigner, "chores:6");

        // ViewChores at Area 1: every active molecule of the area, plus the own (Desk7 → Molecule 7)
        await ShouldBeWritableAsync(W.AreaChoreViewer, "chores:1", W.Project1);
        await ShouldBeWritableAsync(W.AreaChoreViewer, "chores:2", W.Project1);
        await ShouldBeWritableAsync(W.AreaChoreViewer, "chores:6", W.Project1);
        await ShouldBeWritableAsync(W.AreaChoreViewer, "chores:7", W.Project1);
        await ShouldBeNotFoundAsync(W.AreaChoreViewer, "chores:8");
    }

    // ---- malformed input -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts:1")]
    [InlineData("shifts:01:1")]
    [InlineData("shifts:1:1 ")]
    [InlineData("overview:1:2")]
    [InlineData("")]
    [InlineData(null)]
    public async Task AMalformedKey_IsNotFound(string? scopeKey)
    {
        var context = await ResolveAsync(W.Owner, scopeKey);

        context.CanView.Should().BeFalse();
        context.Ref.Should().BeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ANonPositiveUserId_IsNotFound(int userId)
    {
        using var caller = _world.As(W.Employee);

        var context = await W.Resolver(caller).ResolveAsync("overview:1", userId);

        context.CanView.Should().BeFalse();
    }
}
