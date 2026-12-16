using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using static ShiftManager.Tests.UnitTests.Services.Justice.OnCallPoolTestWorld;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// The on-call pool rule (plan 4.6, <see cref="OnCallPool"/>) on a real SQLite database: explicit On is in; explicit Off is in only
/// when the last uncancelled assignment was CREATED after the switch; no row is in from the first uncancelled assignment of any date.
/// The comparison is on <c>OnDuty.CreatedAt</c>, never on <c>OnDuty.Date</c> (the P11 / P12 pair).
/// </summary>
public sealed class OnCallPoolTests : IDisposable
{
    private const int Hakam = 0;
    private const int Lead = 1;
    private static readonly DateOnly Today = new(2026, 12, 16);

    private readonly OnCallPoolTestWorld _world = new();

    public void Dispose()
    {
        _world.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<PoolState> StateAsync(AppUser user, int type = Hakam)
    {
        var states = await OnCallPool.GetStatesAsync(_world.Db, [user.Id], [type]);
        return states[(user.Id, type)];
    }

    // ---- P11 / P12: the CreatedAt-versus-Date pair ------------------------------------------------------------

    [Fact]
    public async Task P11_DutyDatedAfterTheOffSwitchButCreatedBeforeIt_StaysOut()
    {
        var p11 = _world.User("P11");
        _world.Pool(p11, Hakam, OnCallPoolMode.Off, Utc(2026, 12, 5));
        _world.Duty(p11, new DateOnly(2026, 12, 20), createdAtUtc: Utc(2026, 12, 3));

        var state = await StateAsync(p11);

        state.InPool.Should().BeFalse("the duty was assigned before the switch, whatever day it falls on");
        state.ExplicitOff.Should().BeTrue();
        state.LastAssignedAt.Should().Be(Utc(2026, 12, 3));
    }

    [Fact]
    public async Task P12_DutyDatedBeforeTheOffSwitchButCreatedAfterIt_ComesBackIn()
    {
        var p12 = _world.User("P12");
        _world.Pool(p12, Hakam, OnCallPoolMode.Off, Utc(2026, 12, 5));
        _world.Duty(p12, new DateOnly(2026, 12, 2), createdAtUtc: Utc(2026, 12, 8));

        var state = await StateAsync(p12);

        state.InPool.Should().BeTrue("the person was assigned again after being switched off");
        state.ExplicitOff.Should().BeFalse("counted, so not in the switched-off section");
        state.Mode.Should().Be(OnCallPoolMode.Off, "the row itself is untouched");
    }

    // ---- what counts as an assignment -------------------------------------------------------------------------

    [Fact]
    public async Task AStagedOnlyDraftCell_IsNotAnAssignment()
    {
        var p7 = _world.User("P7");
        _world.StagedDraft(p7, new DateOnly(2026, 12, 18));

        var state = await StateAsync(p7);

        state.InPool.Should().BeFalse("a draft stages a duty, it does not assign one");
        state.LastAssignedAt.Should().BeNull();
    }

    [Fact]
    public async Task ACancelledAndAnActiveDuty_CountOnTheActiveOneOnly()
    {
        var p = _world.User("Mixed");
        _world.Duty(p, new DateOnly(2026, 12, 10), createdAtUtc: Utc(2026, 12, 10));
        _world.Duty(p, new DateOnly(2026, 12, 14), createdAtUtc: Utc(2026, 12, 12), canceled: true);

        var state = await StateAsync(p);

        state.InPool.Should().BeTrue();
        state.LastAssignedAt.Should().Be(Utc(2026, 12, 10), "the newer duty is cancelled, so it must not count");
    }

    [Fact]
    public async Task ADutyOfToday_PutsThePersonInThePool()
    {
        var p9 = _world.User("P9");
        _world.Duty(p9, Today, createdAtUtc: Utc(2026, 12, 14));

        (await StateAsync(p9)).InPool.Should().BeTrue();
    }

    [Fact]
    public async Task NoRowAndNeverAssigned_IsOut()
    {
        var p1 = _world.User("P1");

        var state = await StateAsync(p1);

        (state.InPool, state.ExplicitOff, state.Mode, state.SetAt, state.LastAssignedAt)
            .Should().Be((false, false, (OnCallPoolMode?)null, (DateTime?)null, (DateTime?)null));
    }

    [Fact]
    public async Task NoRowAndAssignedInThePast_IsIn()
    {
        var p2 = _world.User("P2");
        _world.Duty(p2, new DateOnly(2026, 12, 10), createdAtUtc: Utc(2026, 11, 25));

        (await StateAsync(p2)).InPool.Should().BeTrue();
    }

    [Fact]
    public async Task NoRowAndAssignedForTheFuture_IsIn()
    {
        var p3 = _world.User("P3");
        _world.Duty(p3, new DateOnly(2027, 3, 1), createdAtUtc: Utc(2026, 12, 15));

        (await StateAsync(p3)).InPool.Should().BeTrue("a future duty counts: the person is already in the rota");
    }

    [Fact]
    public async Task OnlyCancelledDuties_IsOut()
    {
        var p6 = _world.User("P6");
        _world.Duty(p6, new DateOnly(2026, 12, 14), createdAtUtc: Utc(2026, 11, 25), canceled: true);

        var state = await StateAsync(p6);

        state.InPool.Should().BeFalse();
        state.LastAssignedAt.Should().BeNull();
    }

    // ---- the explicit switch ------------------------------------------------------------------------------------

    [Fact]
    public async Task ExplicitOn_IsIn_EvenWithoutAnyAssignment()
    {
        var p8 = _world.User("P8");
        _world.Pool(p8, Hakam, OnCallPoolMode.On, Utc(2026, 11, 25));

        var state = await StateAsync(p8);

        state.InPool.Should().BeTrue();
        state.ExplicitOff.Should().BeFalse();
        state.Mode.Should().Be(OnCallPoolMode.On);
    }

    [Fact]
    public async Task ExplicitOff_AfterTheLastAssignment_IsOut()
    {
        var p4 = _world.User("P4");
        _world.Duty(p4, new DateOnly(2026, 12, 3), createdAtUtc: Utc(2026, 11, 25));
        _world.Pool(p4, Hakam, OnCallPoolMode.Off, Utc(2026, 12, 5));

        var state = await StateAsync(p4);

        state.InPool.Should().BeFalse();
        state.ExplicitOff.Should().BeTrue();
        state.SetAt.Should().Be(Utc(2026, 12, 5));
        state.LastAssignedAt.Should().Be(Utc(2026, 11, 25));
    }

    [Fact]
    public async Task AnAssignmentCreatedAfterTheOffSwitch_BringsThePersonBack()
    {
        var p5 = _world.User("P5");
        _world.Pool(p5, Hakam, OnCallPoolMode.Off, Utc(2026, 12, 5));
        _world.Duty(p5, new DateOnly(2026, 12, 12), createdAtUtc: Utc(2026, 12, 8));

        var state = await StateAsync(p5);

        state.InPool.Should().BeTrue();
        state.ExplicitOff.Should().BeFalse();
    }

    [Fact]
    public async Task EachDutyType_IsDecidedOnItsOwn()
    {
        var p = _world.User("Both");
        _world.Duty(p, new DateOnly(2026, 12, 10), createdAtUtc: Utc(2026, 11, 25), type: Hakam);
        _world.Pool(p, Lead, OnCallPoolMode.Off, Utc(2026, 12, 5));
        _world.Duty(p, new DateOnly(2026, 12, 11), createdAtUtc: Utc(2026, 11, 26), type: Lead);
        _world.Pool(p, Hakam, OnCallPoolMode.On, Utc(2026, 12, 6));

        var states = await OnCallPool.GetStatesAsync(_world.Db, [p.Id], [Hakam, Lead, 7]);

        states.Should().HaveCount(3, "every requested (user, type) pair is answered");
        states[(p.Id, Hakam)].InPool.Should().BeTrue("Hakam: explicit On");
        states[(p.Id, Lead)].InPool.Should().BeFalse("Lead: switched off after its only assignment");
        states[(p.Id, Lead)].LastAssignedAt.Should().Be(Utc(2026, 11, 26), "the Hakam duty is not a Lead assignment");
        states[(p.Id, 7)].InPool.Should().BeFalse("a type nobody was ever assigned or switched on");
    }

    // ---- writes -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SetAsync_WritesOnlyWhereTheWishDiffersFromTheCurrentState()
    {
        var p = _world.User("Writer");
        var actor = _world.User("Admin");
        _world.Duty(p, new DateOnly(2026, 12, 10), createdAtUtc: Utc(2026, 11, 25), type: Hakam);
        var now = Utc(2026, 12, 16);

        var changed = await OnCallPool.SetAsync(_world.Db, p.Id,
            new Dictionary<int, bool> { [Hakam] = false, [Lead] = true, [7] = false }, actor.Id, now);

        changed.Should().BeEquivalentTo(new[] { Hakam, Lead }, "type 7 was already out and stays out");
        var rows = await _world.Db.UserOnDutyPools.AsNoTracking().Where(r => r.UserId == p.Id).OrderBy(r => r.TypeValue).ToListAsync();
        rows.Select(r => (r.TypeValue, r.Mode, r.SetAt, r.SetByUserId)).Should().Equal(
            (Hakam, OnCallPoolMode.Off, now, (int?)actor.Id),
            (Lead, OnCallPoolMode.On, now, (int?)actor.Id));
        (await StateAsync(p, Hakam)).InPool.Should().BeFalse("the untick took effect");
        (await StateAsync(p, Lead)).InPool.Should().BeTrue();

        var again = await OnCallPool.SetAsync(_world.Db, p.Id,
            new Dictionary<int, bool> { [Hakam] = false, [Lead] = true, [7] = false }, actor.Id, now.AddHours(1));

        again.Should().BeEmpty("nothing differs any more");
        (await _world.Db.UserOnDutyPools.AsNoTracking().CountAsync(r => r.UserId == p.Id)).Should().Be(2);
        (await _world.Db.UserOnDutyPools.AsNoTracking().Where(r => r.UserId == p.Id).Select(r => r.SetAt).Distinct().CountAsync())
            .Should().Be(1, "an unchanged row is not restamped");
    }

    [Fact]
    public async Task SetAsync_UpsertsOneRowPerType_WhenTheSwitchIsFlippedBackAndForth()
    {
        var p = _world.User("Flipper");
        var actor = _world.User("Admin");
        var other = _world.User("Other Admin");

        await OnCallPool.SetAsync(_world.Db, p.Id, new Dictionary<int, bool> { [Lead] = true }, actor.Id, Utc(2026, 12, 1));
        await OnCallPool.SetAsync(_world.Db, p.Id, new Dictionary<int, bool> { [Lead] = false }, actor.Id, Utc(2026, 12, 2));
        await OnCallPool.SetAsync(_world.Db, p.Id, new Dictionary<int, bool> { [Lead] = true }, other.Id, Utc(2026, 12, 3));

        var rows = await _world.Db.UserOnDutyPools.AsNoTracking().Where(r => r.UserId == p.Id).ToListAsync();
        var row = rows.Should().ContainSingle("one row per (user, type)").Subject;
        (row.Mode, row.SetAt, row.SetByUserId).Should().Be((OnCallPoolMode.On, Utc(2026, 12, 3), (int?)other.Id));
        (await StateAsync(p, Lead)).InPool.Should().BeTrue();
    }

    // ---- the duty types -----------------------------------------------------------------------------------------

    [Fact]
    public async Task KnownTypesAsync_ListsTheBuiltInsAndTheActiveCustomTypes_InTypeValueOrder_WithTheirNames()
    {
        _world.CustomType(7, "Reserve", "מילואים", active: true);
        _world.CustomType(3, "Retired", "פרש", active: false);
        _world.CustomType(2, "Gate", "שער", active: true);

        var types = await OnCallPool.KnownTypesAsync(_world.Db);

        types.Select(t => t.TypeValue).Should().Equal(0, 1, 2, 7);
        types[0].Name.Should().Be(new FairnessName("Hakam", null, null));
        types[1].Name.Should().Be(new FairnessName("Lead", null, null));
        types[2].Name.Should().Be(new FairnessName(null, "Gate", "שער"));
        types[3].Name.Should().Be(new FairnessName(null, "Reserve", "מילואים"));
    }

    [Fact]
    public async Task KnownTypesAsync_MarksLeadAndTheOfficerRankTypes_AsOfficerOnly()
    {
        _world.CustomType(2, "Gate", "שער", officerOnly: false);
        _world.CustomType(7, "Command", "פיקוד", officerOnly: true);

        var types = await OnCallPool.KnownTypesAsync(_world.Db);

        types.Select(t => (t.TypeValue, t.OfficerOnly)).Should().Equal((0, false), (1, true), (2, false), (7, true));
    }

    // ---- the query ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheLastAssignedQuery_TranslatesOnRealSqlite_AndComparesCreatedAtNotDate()
    {
        var counter = new AnnotationQueryCounter();
        using var world = new OnCallPoolTestWorld(counter);
        var a = world.User("A");
        var b = world.User("B");
        // A: Hakam created Dec 3 (dated far ahead), Dec 9 (dated in the past) and a CANCELLED one created Dec 14; Lead created Dec 1.
        world.Duty(a, new DateOnly(2027, 1, 20), Utc(2026, 12, 3), type: Hakam);
        world.Duty(a, new DateOnly(2026, 12, 1), Utc(2026, 12, 9), type: Hakam);
        world.Duty(a, new DateOnly(2026, 12, 2), Utc(2026, 12, 14), type: Hakam, canceled: true);
        world.Duty(a, new DateOnly(2026, 12, 4), Utc(2026, 12, 1), type: Lead);
        // B: one duty with a sub-second stamp, to pin the text comparison of two stamps that differ only in the fraction.
        world.Duty(b, new DateOnly(2026, 12, 5), new DateTime(2026, 12, 7, 8, 30, 15, 500, DateTimeKind.Utc), type: Hakam);
        world.Duty(b, new DateOnly(2026, 12, 6), new DateTime(2026, 12, 7, 8, 30, 15, 0, DateTimeKind.Utc), type: Hakam);
        counter.Reset();

        var states = await OnCallPool.GetStatesAsync(world.Db, [a.Id, b.Id], [Hakam, Lead]);

        states[(a.Id, Hakam)].LastAssignedAt.Should().Be(Utc(2026, 12, 9), "MAX(CreatedAt) of the uncancelled rows, not the latest Date");
        states[(a.Id, Lead)].LastAssignedAt.Should().Be(Utc(2026, 12, 1));
        states[(b.Id, Hakam)].LastAssignedAt.Should().Be(new DateTime(2026, 12, 7, 8, 30, 15, 500));
        states[(b.Id, Lead)].LastAssignedAt.Should().BeNull();
        counter.Commands.Should().Contain(sql => sql.Contains("MAX(", StringComparison.Ordinal) && sql.Contains("\"OnDuties\"", StringComparison.Ordinal),
            "the maximum is taken by the database, in one grouped query");
        counter.Commands.Should().HaveCount(2, "one grouped read of OnDuties plus one read of the switches, whatever the number of people");
    }
}
