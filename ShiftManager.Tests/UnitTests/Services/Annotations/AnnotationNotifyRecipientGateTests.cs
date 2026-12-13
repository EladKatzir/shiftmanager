using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// LEG-04 + SEC-1 (review-SEC-1 forward note): <see cref="ICalendarAnnotationAuthorizer.FilterRecipientsAsync"/> is the
/// one place a notification's recipients are decided, and it must apply the Team-projection roster gate
/// (<see cref="ITeamProjectionRoster"/>) in the RECIPIENT's own context: a recipient for whom the calendar is a Team
/// projection is no reader of the cell of a person the Team page does not list — so they get no notification at all.
/// Real SQLite, real resolver / grants / roster.
/// </summary>
public sealed class AnnotationNotifyRecipientGateTests : IAsyncLifetime
{
    private const int TeamViewer = W.POtherDeskDirector;   // home Desk2: Overview Desk1 is a Team projection for them
    private const int DeskMember = W.PEmployee;            // home Desk1: Overview Desk1 is their own desk
    private const int Sender = W.PLead;
    private const int Nobody = 987654;

    private static readonly CalendarRef OverviewDesk1 = CalendarRef.Overview(W.Desk1);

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

    private async Task<IReadOnlyList<int>> ReadersAsync(CellAnchor anchor, params int[] candidates)
    {
        using var caller = _world.As(Sender);
        return await W.Authorizer(caller).FilterRecipientsAsync(anchor, candidates);
    }

    [Theory]
    [InlineData(W.Ina)]    // inactive member of Desk1
    [InlineData(W.Rina)]   // member of Desk1 without a job type
    [InlineData(W.Mila)]   // Mil account
    [InlineData(W.Gus)]    // GroupUser account
    [InlineData(W.Bob)]    // another desk's member
    [InlineData(Nobody)]
    public async Task ATeamOnlyViewer_IsNoRecipient_ForTheCellOfAPersonTheTeamPageDoesNotList(int hiddenPerson)
    {
        (await ReadersAsync(H.Person(OverviewDesk1, hiddenPerson), TeamViewer)).Should().BeEmpty(
            "a Team-only viewer must never learn about a person the Team page hides - not even that a note exists");
    }

    [Theory]
    [InlineData(W.Alice)]
    [InlineData(W.Carol)]
    public async Task ATeamOnlyViewer_StaysARecipient_ForTheCellOfAListedPerson(int listedPerson)
    {
        (await ReadersAsync(H.Person(OverviewDesk1, listedPerson), TeamViewer)).Should().Equal(TeamViewer);
    }

    [Theory]
    [InlineData(W.Ina)]
    [InlineData(W.Rina)]
    [InlineData(W.Alice)]
    public async Task TheDesksOwnMember_IsARecipient_ForEveryPersonOfTheirDesk(int person)
    {
        // Not a projection: the desk's own Overview lists inactive and job-type-less people too.
        (await ReadersAsync(H.Person(OverviewDesk1, person), DeskMember)).Should().Equal(DeskMember);
    }

    [Fact]
    public async Task OneCall_DecidesEveryRecipientInTheirOwnContext()
    {
        // Ina's cell on Overview Desk1: the desk's member reads it, the Team-only viewer does not, another molecule's
        // admin and another Project's manager cannot open the desk at all, an inactive account is nobody.
        var readers = await ReadersAsync(H.Person(OverviewDesk1, W.Ina),
            DeskMember, TeamViewer, W.POtherMoleculeAdmin, W.PP2Manager, W.Ina, W.PLead);

        readers.Should().Equal(DeskMember, W.PLead);
    }

    [Fact]
    public async Task TheGate_NarrowsPersonCellsOnly_AHeaderOfATeamProjectionIsStillReadable()
    {
        (await ReadersAsync(H.Header(OverviewDesk1), TeamViewer)).Should().Equal(TeamViewer);
    }
}
