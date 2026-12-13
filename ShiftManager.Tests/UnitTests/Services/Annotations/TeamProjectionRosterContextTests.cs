using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// SEC-1 fix round 1 (review m5): the gate ties the calendar it is asked about to the context the resolver made for it. A Team
/// projection context of desk 1 says nothing about desk 2's roster: asked about another desk's calendar the gate FAILS CLOSED (a
/// person there is hidden, nobody is listed, it is no Team projection of that calendar) instead of answering from the other desk's
/// Team list. Every real caller passes the matching pair, so this changes no answer; it removes a way to misuse the gate.
/// </summary>
public sealed class TeamProjectionRosterContextTests : IAsyncLifetime
{
    private const int TeamViewer = W.POtherDeskDirector;
    private static readonly CalendarRef Desk2Overview = CalendarRef.Overview(W.Desk2);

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

    private async Task<(CalendarContext Context, TeamProjectionRoster Roster, W.Caller Caller)> Desk1TeamAsync()
    {
        var caller = _world.As(TeamViewer);
        var context = await W.Resolver(caller).ResolveAsync(H.OverviewDesk1.ScopeKey, TeamViewer);
        context.ReadOnlyReason.Should().Be(CalendarReadOnlyReason.TeamProjection, "the premise");
        return (context, new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)), caller);
    }

    [Fact]
    public async Task ACalendarOfAnotherDesk_IsNotATeamProjectionOfTheContext()
    {
        var (context, roster, caller) = await Desk1TeamAsync();
        using (caller)
        {
            roster.IsTeamProjection(context, H.OverviewDesk1).Should().BeTrue("the matching pair");
            roster.IsTeamProjection(context, Desk2Overview).Should().BeFalse("the context is desk 1's");
        }
    }

    [Fact]
    public async Task APersonOfACalendarThatIsNotTheContextsOwn_IsHidden_EvenWhenThatDeskWouldListThem()
    {
        var (context, roster, caller) = await Desk1TeamAsync();
        using (caller)
        {
            // Bob is a Desk2 person the Team page of Desk2 lists: asked against desk 1's Team context, the gate must not
            // answer from desk 2's roster.
            (await roster.HidesPersonAsync(context, Desk2Overview, W.Bob)).Should().BeTrue();
            (await roster.HidesAsync(context, H.Person(Desk2Overview, W.Bob))).Should().BeTrue();
        }
    }

    [Fact]
    public async Task NobodyIsListed_ForACalendarThatIsNotTheContextsOwn()
    {
        var (context, roster, caller) = await Desk1TeamAsync();
        using (caller)
        {
            (await roster.ListedPeopleAsync(context, Desk2Overview))!.Should().BeEmpty();
            (await roster.ListedPeopleAsync(context, H.OverviewDesk1))!.Should().Contain(W.Alice, "the matching pair still lists");
        }
    }

    [Fact]
    public async Task AContextThatIsNoTeamProjection_StaysUnnarrowed_WhateverCalendarIsAsked()
    {
        using var caller = _world.As(W.PEmployee);
        var own = await W.Resolver(caller).ResolveAsync(H.OverviewDesk1.ScopeKey, W.PEmployee);
        var roster = new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db));

        (await roster.HidesPersonAsync(own, Desk2Overview, W.Bob)).Should().BeFalse();
        (await roster.ListedPeopleAsync(own, Desk2Overview)).Should().BeNull();
    }
}
