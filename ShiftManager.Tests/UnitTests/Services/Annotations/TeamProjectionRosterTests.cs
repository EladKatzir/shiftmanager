using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// SEC-1: <see cref="ITeamProjectionRoster"/>, the one gate that narrows a Team projection to the people the Team page lists.
/// Real SQLite over <see cref="CalendarAnnotationWorld"/>, the real resolver for the contexts (a context cannot be built by hand:
/// only the resolver makes one), and the real job type service unless a test pins what the molecule offers.
/// </summary>
public sealed class TeamProjectionRosterTests : IAsyncLifetime
{
    private const int TeamViewer = W.POtherDeskDirector;   // Desk2's Director: Desk1 is a Team projection
    private const int DeskMember = W.PEmployee;            // Desk1's own viewer
    private const int Nobody = 987654;

    private W _world = null!;

    public async Task InitializeAsync()
    {
        _world = W.Create();
        await _world.SeedPersonasAsync();
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    private static Task<CalendarContext> ContextAsync(W.Caller caller, int userId, string scope) =>
        W.Resolver(caller).ResolveAsync(scope, userId);

    private static TeamProjectionRoster Roster(W.Caller caller) => new(caller.Db, W.JobTypes(caller.Db));

    // ---- when the rule applies ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OnlyATeamProjectionOfAnOverviewDesk_IsATeamProjection()
    {
        // One request at a time: the callers share the ambient HttpContext of the accessor, so two live callers would mix.
        CalendarContext team, own, shifts;
        using (var viewer = _world.As(TeamViewer))
            team = await ContextAsync(viewer, TeamViewer, "overview:1");
        using (var member = _world.As(DeskMember))
        {
            own = await ContextAsync(member, DeskMember, "overview:1");
            shifts = await ContextAsync(member, DeskMember, "shifts:1:1");
        }

        team.ReadOnlyReason.Should().Be(CalendarReadOnlyReason.TeamProjection, "the premise: this viewer reaches Desk1 through Team");
        using var db = _world.As(TeamViewer);
        var roster = Roster(db);
        roster.IsTeamProjection(team, H.OverviewDesk1).Should().BeTrue();
        roster.IsTeamProjection(own, H.OverviewDesk1).Should().BeFalse("the desk's own Overview is not narrowed");
        roster.IsTeamProjection(shifts, H.ShiftsM1).Should().BeFalse("no other calendar is narrowed");
        roster.IsTeamProjection(team, H.ShiftsM1).Should().BeFalse("the rule is about an Overview desk, whatever the context says");
    }

    [Fact]
    public async Task AContextThatIsNoTeamProjection_IsNeverNarrowed_AndTheMoleculeIsNotEvenRead()
    {
        using var member = _world.As(DeskMember);
        var strict = new Mock<IJobTypeService>(MockBehavior.Strict);   // any call would throw
        var roster = new TeamProjectionRoster(member.Db, strict.Object);
        var own = await ContextAsync(member, DeskMember, "overview:1");

        (await roster.HidesPersonAsync(own, H.OverviewDesk1, W.Ina)).Should().BeFalse();
        (await roster.HidesPersonAsync(own, H.OverviewDesk1, Nobody)).Should().BeFalse();
        (await roster.HidesAsync(own, H.Person(H.OverviewDesk1, W.Rina))).Should().BeFalse();
        (await roster.ListedPeopleAsync(own, H.OverviewDesk1)).Should().BeNull("null = no narrowing");
    }

    // ---- who is hidden -----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Alice, false)]   // Desk1, Alhut: listed
    [InlineData(W.Carol, false)]   // Desk1, Text (another job type of the same molecule): listed
    [InlineData(W.Ina, true)]      // inactive
    [InlineData(W.Rina, true)]     // no job type
    [InlineData(W.Mila, true)]     // a Mil account
    [InlineData(W.Bob, true)]      // another desk
    [InlineData(W.Gus, true)]      // a group account
    [InlineData(W.Pat, true)]      // another Project
    [InlineData(Nobody, true)]     // nobody
    public async Task ATeamViewer_IsHiddenExactlyThePeopleTheTeamPageDoesNotList(int person, bool hidden)
    {
        using var viewer = _world.As(TeamViewer);
        var context = await ContextAsync(viewer, TeamViewer, "overview:1");
        var roster = Roster(viewer);

        (await roster.HidesPersonAsync(context, H.OverviewDesk1, person)).Should().Be(hidden);
        (await roster.HidesAsync(context, H.Person(H.OverviewDesk1, person))).Should().Be(hidden);
    }

    [Fact]
    public async Task APersonWhoseJobTypeIsOfAnotherMolecule_IsHidden()
    {
        _world.Db.Users.IgnoreQueryFilters().Single(u => u.Id == W.Carol).JobTypeId = W.P2Job;
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
        using var viewer = _world.As(TeamViewer);
        var context = await ContextAsync(viewer, TeamViewer, "overview:1");

        (await Roster(viewer).HidesPersonAsync(context, H.OverviewDesk1, W.Carol)).Should().BeTrue();
        (await Roster(viewer).HidesPersonAsync(context, H.OverviewDesk1, W.Alice)).Should().BeFalse();
    }

    [Fact]
    public async Task OnlyAPersonCellIsNarrowed_TheDateHeaderOfATeamProjectionIsNot()
    {
        using var viewer = _world.As(TeamViewer);
        var context = await ContextAsync(viewer, TeamViewer, "overview:1");

        (await Roster(viewer).HidesAsync(context, H.Header(H.OverviewDesk1))).Should().BeFalse();
    }

    [Fact]
    public async Task AMoleculeThatOffersNoJobType_ListsNobody()
    {
        using var viewer = _world.As(TeamViewer);
        var context = await ContextAsync(viewer, TeamViewer, "overview:1");
        var jobTypes = new Mock<IJobTypeService>();
        jobTypes.Setup(j => j.GetJobTypesForMoleculeAsync(It.IsAny<int>())).ReturnsAsync(new List<JobType>());
        var roster = new TeamProjectionRoster(viewer.Db, jobTypes.Object);

        (await roster.HidesPersonAsync(context, H.OverviewDesk1, W.Alice)).Should().BeTrue();
        (await roster.ListedPeopleAsync(context, H.OverviewDesk1))!.Should().BeEmpty();
    }

    // ---- one predicate: the Team page's -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheGate_IsTheTeamPagePredicate_OverEveryJobTypeOfTheMolecule_ForEveryUserOfTheWorld()
    {
        using var viewer = _world.As(TeamViewer);
        var context = await ContextAsync(viewer, TeamViewer, "overview:1");
        var roster = Roster(viewer);
        var jobTypeIds = (await W.JobTypes(viewer.Db).GetJobTypesForMoleculeAsync(W.Molecule1)).Select(j => j.Id).ToList();
        jobTypeIds.Should().NotBeEmpty();

        // SECURITY-AUDITED: SAFE — test-only read of every user of the world to compare the gate with the Team page's own predicate.
        var everyone = await viewer.Db.Users.IgnoreQueryFilters().AsNoTracking().Select(u => u.Id).ToListAsync();
        var onTheTeamPage = await CalendarRosterQueries.UsersForTeam(viewer.Db.Users.IgnoreQueryFilters(), W.Desk1, jobTypeIds)
            .Select(u => u.Id).ToListAsync();
        onTheTeamPage.Should().NotBeEmpty();
        onTheTeamPage.Should().NotBeEquivalentTo(everyone, "the premise: the Team page is narrower than the world");

        foreach (var user in everyone.Append(Nobody))
        {
            (await roster.HidesPersonAsync(context, H.OverviewDesk1, user)).Should().Be(!onTheTeamPage.Contains(user), $"user {user}");
        }
        (await roster.ListedPeopleAsync(context, H.OverviewDesk1))!.Should().BeEquivalentTo(onTheTeamPage);
    }
}
