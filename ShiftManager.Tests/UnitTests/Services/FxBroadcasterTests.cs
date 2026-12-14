using System.Text.Json;
using FluentAssertions;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-2 (C37 and the sweep): the two broadcasters every non-calendar writer uses to tell the peers' open calendars that a chore or a
/// shift changed. Same contract as the OD-02 <see cref="IOnCallBroadcaster"/>: ONE event per distinct group after the write is
/// committed; switch off (FF_CALENDAR_ANNOTATIONS) = nothing sent; a failing hub is swallowed; the event carries ids, dates, the type
/// and the change type, never a title or a note; and a group is never broader than the molecule the change belongs to.
/// Real SQLite (<see cref="OnDutyScopeWorld"/>), a recording hub.
/// </summary>
public sealed class FxBroadcasterTests
{
    private static readonly string[] GroupsChores1Chores2 = { "chores-1", "chores-2" };
    private static readonly string[] GroupsShifts10Shifts15Shifts16 = { "shifts-1-0", "shifts-1-5", "shifts-1-6" };
    private static readonly string[] GroupsShifts15Shifts25 = { "shifts-1-5", "shifts-2-5" };
    private static readonly int[] Ids9999 = { 9999 };
    private static readonly string[] GroupsShifts38Shifts30 = { "shifts-3-8", "shifts-3-0" };

    private static readonly DateOnly D = new(2027, 2, 9);
    private static readonly DateOnly D2 = new(2027, 2, 10);
    private const string SecretTitle = "SECRET-TITLE-guard-the-vault";
    private const string SecretNote = "SECRET-NOTE-sam-is-sick-again";

    private static Chore ChoreRow(int id, int userId, int? moleculeId, DateOnly date, int? typeId = null) => new()
    {
        Id = id,
        UserId = userId,
        MoleculeId = moleculeId,
        Date = date,
        ChoreTypeId = typeId,
        Title = SecretTitle,
        Notes = SecretNote,
        CompanyId = W.DeskA
    };

    // =========================================================================================================
    // ChoreBroadcaster
    // =========================================================================================================

    [Fact]
    public async Task Chore_SwitchOn_SendsExactlyOneEvent_ToTheMoleculeGroup_WithoutTitleOrNotes()
    {
        using var kit = new FxBroadcastKit();

        await kit.Chores.NotifyChoreAsync(ChoreRow(41, W.UserA, W.Molecule1, D, typeId: 7), ChoreChange.Assigned);

        var sent = kit.Hub.ChoreCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("chores-1");
        sent.InTransaction.Should().BeFalse();
        sent.Event.Should().Be(new CalendarChoreChangedEvent(41, W.UserA, D, 7, string.Empty, "assigned"));
        JsonSerializer.Serialize(sent.Event).Should().NotContain(SecretTitle).And.NotContain(SecretNote);
        kit.Hub.PrimarySends.Should().Be(1, "no other kind of event");
    }

    [Fact]
    public async Task Chore_SwitchOff_StillSends()
    {
        using var kit = new FxBroadcastKit(switchOn: false);

        await kit.Chores.NotifyChoreAsync(ChoreRow(41, W.UserA, W.Molecule1, D), ChoreChange.Assigned);
        await kit.Chores.NotifyChoresAsync(new[] { ChoreRow(42, W.UserA, W.Molecule1, D) }, ChoreChange.Unassigned);
        await kit.Chores.NotifyAsync(W.Molecule1, new CalendarChoreChangedEvent(1, W.UserA, D, 0, string.Empty, "updated"));

        // FX-2 round 2 (R1): a bug fix, so not gated by FF_CALENDAR_ANNOTATIONS.
        kit.Hub.ChoreCalendars.Should().HaveCount(3);
        kit.Hub.ChoreCalendars.Should().OnlyContain(c => c.Group == "chores-1");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-4)]
    public async Task Chore_WithoutAMolecule_SendsNothing(int? moleculeId)
    {
        using var kit = new FxBroadcastKit();

        await kit.Chores.NotifyChoreAsync(ChoreRow(41, W.UserA, moleculeId, D), ChoreChange.Assigned);

        kit.Hub.Attempts.Should().Be(0, "a chore without a molecule is on no Chores calendar");
    }

    [Fact]
    public async Task Chore_AFailingSend_IsSwallowed()
    {
        using var kit = new FxBroadcastKit(hubFails: true);

        var act = () => kit.Chores.NotifyChoreAsync(ChoreRow(41, W.UserA, W.Molecule1, D), ChoreChange.Assigned);

        await act.Should().NotThrowAsync("the write is already committed: a dead hub is logged, not turned into an error");
        kit.Hub.Attempts.Should().Be(3, "chores-1 and the two overlays (shifts-1-0, overview-1) were each tried once; a dead send does not stop the next");
    }

    [Fact]
    public async Task Chores_ManyRows_SendOneEventPerDistinctMolecule()
    {
        using var kit = new FxBroadcastKit();
        var rows = new[]
        {
            ChoreRow(1, W.UserA, W.Molecule1, D2),
            ChoreRow(2, W.UserA, W.Molecule1, D),
            ChoreRow(3, W.UserB, W.Molecule1, D2),
            ChoreRow(4, W.UserC, W.Molecule2, D)
        };

        await kit.Chores.NotifyChoresAsync(rows, ChoreChange.Unassigned);

        kit.Hub.ChoreCalendars.Select(c => c.Group).Should().BeEquivalentTo(GroupsChores1Chores2, "one event per molecule, never one per chore");
        var m1 = kit.Hub.ChoreCalendars.Single(c => c.Group == "chores-1").Event;
        m1.ChoreId.Should().Be(0, "several chores of the molecule: no single id");
        m1.Date.Should().Be(D, "the earliest date");
        m1.ChangeType.Should().Be("unassigned");
        kit.Hub.ChoreCalendars.Single(c => c.Group == "chores-2").Event.ChoreId.Should().Be(4, "exactly one chore of the molecule: its id");
        kit.Hub.PrimarySends.Should().Be(2);
    }

    [Fact]
    public async Task Chores_NoRows_SendNothing()
    {
        using var kit = new FxBroadcastKit();

        await kit.Chores.NotifyChoresAsync(Array.Empty<Chore>(), ChoreChange.Unassigned);

        kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Chore_NotifyAsync_GoesToTheGroupOfTheMolecule_AndNowhereElse()
    {
        using var kit = new FxBroadcastKit();
        var evt = new CalendarChoreChangedEvent(9, W.UserB, D, 0, string.Empty, "updated");

        await kit.Chores.NotifyAsync(W.Molecule2, evt);
        await kit.Chores.NotifyAsync(0, evt);

        kit.Hub.ChoreCalendars.Should().ContainSingle().Which.Should().Be(("chores-2", evt, false));
    }

    // =========================================================================================================
    // ShiftBroadcaster
    // =========================================================================================================

    [Fact]
    public async Task Shift_AnInstanceOfATypedShiftType_GoesToItsOwnCalendarOnly()
    {
        using var kit = new FxBroadcastKit();
        var typeId = await kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (instanceId, _) = await kit.AddInstanceAsync(typeId, D, W.UserA);

        await kit.Shifts.NotifyInstancesAsync(new[] { instanceId }, W.UserA, ShiftChange.Unassigned);

        var sent = kit.Hub.ShiftCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.InTransaction.Should().BeFalse();
        sent.Event.ShiftInstanceId.Should().Be(instanceId);
        sent.Event.UserId.Should().Be(W.UserA);
        sent.Event.Date.Should().Be(D);
        sent.Event.ShiftTypeId.Should().Be(typeId);
        sent.Event.ChangeType.Should().Be("unassigned");
        kit.Hub.PrimarySends.Should().Be(1);
    }

    [Fact]
    public async Task Shift_AnInstanceOfASharedShiftType_GoesToTheTechCalendarAndEveryJobTypeCalendarOfTheMolecule_Only()
    {
        using var kit = new FxBroadcastKit();
        await kit.SetJobTypeAsync(W.UserA, 5);   // Molecule 1 (DeskA)
        await kit.SetJobTypeAsync(W.UserB, 6);   // Molecule 1 (DeskB)
        await kit.SetJobTypeAsync(W.UserC, 9);   // Molecule 2 (DeskC): another molecule
        var typeId = await kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: null, key: ShiftType.KEY_HOME);
        var (instanceId, _) = await kit.AddInstanceAsync(typeId, D, W.UserA);

        await kit.Shifts.NotifyInstancesAsync(new[] { instanceId }, W.UserA, ShiftChange.Assigned);

        kit.Hub.ShiftCalendars.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts10Shifts15Shifts16,
            "a shared type renders on the job-type-less calendar and on every job-type calendar that has people, inside Molecule 1");
        kit.Hub.ShiftCalendars.Should().OnlyContain(a => !a.InTransaction);
    }

    [Fact]
    public async Task Shift_SeveralInstancesOfOneCalendar_SendOneEvent_OfTwoMolecules_Two()
    {
        using var kit = new FxBroadcastKit();
        var t1 = await kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var t2 = await kit.AddShiftTypeAsync(W.Molecule2, jobTypeId: 5);
        var (i1, _) = await kit.AddInstanceAsync(t1, D, W.UserA);
        var (i2, _) = await kit.AddInstanceAsync(t1, D2, W.UserA);
        var (i3, _) = await kit.AddInstanceAsync(t2, D, W.UserC);

        await kit.Shifts.NotifyInstancesAsync(new[] { i1, i2 }, null, ShiftChange.Unassigned);
        kit.Hub.ShiftCalendars.Should().ContainSingle("two instances of one calendar: one event").Which.Group.Should().Be("shifts-1-5");

        await kit.Shifts.NotifyInstancesAsync(new[] { i1, i2, i3 }, null, ShiftChange.Unassigned);
        kit.Hub.ShiftCalendars.Skip(1).Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts15Shifts25);
    }

    [Fact]
    public async Task Shift_NothingToSay_SendsNothing()
    {
        using var kit = new FxBroadcastKit();

        await kit.Shifts.NotifyInstancesAsync(Array.Empty<int>(), null, ShiftChange.Unassigned);
        await kit.Shifts.NotifyInstancesAsync(Ids9999, null, ShiftChange.Unassigned);
        await kit.Shifts.NotifyShiftTypeAsync(9999, ShiftChange.Updated);
        await kit.Shifts.NotifyPersonAsync(W.DeletedUser, D, ShiftChange.Updated);
        await kit.Shifts.NotifyPersonAsync(W.Deskless, D, ShiftChange.Updated);

        kit.Hub.Attempts.Should().Be(0, "no such instance / shift type / person, or a person without a home molecule");
    }

    [Fact]
    public async Task Shift_SwitchOff_StillSends()
    {
        using var kit = new FxBroadcastKit(switchOn: false);
        var typeId = await kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (instanceId, _) = await kit.AddInstanceAsync(typeId, D, W.UserA);

        await kit.Shifts.NotifyInstancesAsync(new[] { instanceId }, W.UserA, ShiftChange.Unassigned);
        await kit.Shifts.NotifyShiftTypeAsync(typeId, ShiftChange.Updated);
        await kit.Shifts.NotifyPersonAsync(W.UserA, D, ShiftChange.Updated);
        await kit.Shifts.NotifyPersonAtAsync(W.UserA, W.Molecule1, 5, D, ShiftChange.Updated);

        // FX-2 round 2 (R1): a bug fix, so not gated by FF_CALENDAR_ANNOTATIONS.
        kit.Hub.ShiftCalendars.Count.Should().BeGreaterThanOrEqualTo(4, "at least one per call");
    }

    [Fact]
    public async Task Shift_AFailingSend_IsSwallowed()
    {
        using var kit = new FxBroadcastKit(hubFails: true);
        var typeId = await kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (instanceId, _) = await kit.AddInstanceAsync(typeId, D, W.UserA);

        var act = async () =>
        {
            await kit.Shifts.NotifyInstancesAsync(new[] { instanceId }, W.UserA, ShiftChange.Unassigned);
            await kit.Shifts.NotifyPersonAsync(W.UserA, D, ShiftChange.Updated);
        };

        await act.Should().NotThrowAsync();
        kit.Hub.Attempts.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Shift_AShiftTypeChange_GoesToTheCalendarsThatRenderIt()
    {
        using var kit = new FxBroadcastKit();
        var typed = await kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);

        await kit.Shifts.NotifyShiftTypeAsync(typed, ShiftChange.Updated);

        var sent = kit.Hub.ShiftCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.ShiftTypeId.Should().Be(typed);
        sent.Event.ChangeType.Should().Be("updated");
    }

    [Theory]
    [InlineData(W.UserA, 5, "shifts-1-5,shifts-1-0")]
    [InlineData(W.UserB, null, "shifts-1-0")]
    [InlineData(W.UserC, 9, "shifts-2-9,shifts-2-0")]
    [InlineData(W.MultiDesk, 4, "shifts-2-4,shifts-2-0")] // the HOME desk decides (DeskC), not the extra membership
    public async Task Shift_APersonsRow_GoesToTheirHomeMoleculeCalendars(int userId, int? jobTypeId, string expectedGroups)
    {
        var expected = expectedGroups.Split(',');   // an attribute argument cannot be a shared array (CA1861)
        using var kit = new FxBroadcastKit();
        await kit.SetJobTypeAsync(userId, jobTypeId);

        await kit.Shifts.NotifyPersonAsync(userId, D, ShiftChange.Updated);

        kit.Hub.ShiftCalendars.Select(a => a.Group).Should().BeEquivalentTo(expected);
        kit.Hub.ShiftCalendars.Should().OnlyContain(a => a.Event.UserId == userId && a.Event.Date == D && a.Event.ChangeType == "updated" && !a.InTransaction);
        kit.Hub.PrimarySends.Should().Be(expected.Length);
    }

    [Fact]
    public async Task Shift_APersonsOldHome_GoesToTheOldMoleculeCalendars()
    {
        using var kit = new FxBroadcastKit();

        await kit.Shifts.NotifyPersonAtAsync(W.UserA, W.Molecule3, 8, D, ShiftChange.Updated);

        kit.Hub.ShiftCalendars.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts38Shifts30);
        kit.Hub.ShiftCalendars.Should().OnlyContain(a => a.Event.UserId == W.UserA);
    }
}
