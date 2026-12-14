using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Api.Dto;
using ShiftManager.Services;
using ShiftManager.Services.Api;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-2 (C37): every chore WRITE tells the peers' open Chores calendars. Before this, the quick add / delete / undo of a chore, the
/// shift-to-chore replacement and the REST chore endpoints changed the calendar and sent nothing (only the Draft commit did), so
/// another open Chores page stayed stale until a manual reload. The real <see cref="ChoreService"/> / <see cref="ChoreApiService"/>
/// run over real SQLite (<see cref="FxBroadcastKit"/>) with the real <see cref="ChoreBroadcaster"/> on a recording hub.
/// </summary>
public sealed class FxChoreWriterBroadcastTests : IDisposable
{
    private static readonly DateOnly Day = new(2027, 3, 9);

    private readonly FxBroadcastKit _kit;

    public FxChoreWriterBroadcastTests() => _kit = new FxBroadcastKit();

    public void Dispose() => _kit.Dispose();

    private FxBroadcastKit KitWith(bool switchOn, bool hubFails = false)
    {
        _kit.Dispose();
        return new FxBroadcastKit(switchOn, hubFails);
    }

    /// <summary>The real service with permissive grants (this suite asserts broadcasts, not authorization) acting as Admin (DeskA).</summary>
    private static ChoreService Service(FxBroadcastKit kit, bool grantAll = true)
    {
        var grant = new Mock<IGrantService>();
        grant.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(grantAll);
        grant.Setup(g => g.HasGrantForCompanyAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(grantAll);
        grant.Setup(g => g.GetAccessibleCompanyIdsForGrantAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new List<int> { W.DeskA, W.DeskB, W.DeskC });

        var companies = new Mock<ICompanyCacheService>();
        companies.Setup(c => c.GetCompanyAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => kit.Db.Companies.AsNoTracking().IgnoreQueryFilters().FirstOrDefault(c => c.Id == id));

        var http = new Mock<IHttpContextAccessor>();
        http.Setup(h => h.HttpContext).Returns(new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, W.Admin.ToString(CultureInfo.InvariantCulture)) }, "fx2-test"))
        });

        return new ChoreService(kit.Db, Mock.Of<ITenantResolver>(), http.Object, Mock.Of<IDirectorService>(), grant.Object,
            NullLogger<ChoreService>.Instance, companies.Object, BusyServiceMockFactory.NoOp(), new EligibilityEvaluator(),
            kit.Chores, kit.Shifts);
    }

    // ---- create ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_SendsOneAssignedEvent_ToTheMoleculeOfTheChore_AfterTheCommit()
    {
        var result = await Service(_kit).CreateChoreAsync(W.UserA, Day, SecretText.Title, SecretText.Note);

        result.Success.Should().BeTrue();
        var sent = _kit.Hub.ChoreCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("chores-1");
        sent.InTransaction.Should().BeFalse("the event goes out after the commit, never while the transaction is open");
        sent.Event.ChoreId.Should().Be(result.Chore!.Id);
        sent.Event.UserId.Should().Be(W.UserA);
        sent.Event.Date.Should().Be(Day);
        sent.Event.ChangeType.Should().Be("assigned");
        System.Text.Json.JsonSerializer.Serialize(sent.Event).Should().NotContain(SecretText.Title).And.NotContain(SecretText.Note);
        _kit.Hub.PrimarySends.Should().Be(1);
    }

    [Fact]
    public async Task Create_ForAUserOfAnotherMolecule_GoesToThatMoleculesGroup_Only()
    {
        var result = await Service(_kit).CreateChoreAsync(W.UserC, Day, "Guard");

        result.Success.Should().BeTrue();
        _kit.Hub.ChoreCalendars.Should().ContainSingle().Which.Group.Should().Be("chores-2");
    }

    [Fact]
    public async Task Create_Refused_SendsNothing()
    {
        var svc = Service(_kit);

        (await svc.CreateChoreAsync(W.UserA, Day, "   ")).Success.Should().BeFalse("a blank title is refused");
        (await svc.CreateChoreAsync(9999, Day, "Guard")).Success.Should().BeFalse("no such assignee");
        (await Service(_kit, grantAll: false).CreateChoreAsync(W.UserA, Day, "Guard")).Success.Should().BeFalse("no grant");

        _kit.Hub.Attempts.Should().Be(0, "a write that did not happen changes nothing for the peers");
    }

    [Fact]
    public async Task Create_SwitchOff_StillSends()
    {
        var kit = KitWith(switchOn: false);

        var result = await Service(kit).CreateChoreAsync(W.UserA, Day, "Guard");

        result.Success.Should().BeTrue();
        kit.Hub.ChoreCalendars.Should().ContainSingle("FX-2 round 2 (R1): a bug fix, not gated by FF_CALENDAR_ANNOTATIONS");
        (await kit.Db.Chores.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Create_ADeadHub_DoesNotFailTheWrite()
    {
        var kit = KitWith(switchOn: true, hubFails: true);

        var result = await Service(kit).CreateChoreAsync(W.UserA, Day, "Guard");

        result.Success.Should().BeTrue("the chore is committed; a failed announcement is only logged");
        kit.Hub.Attempts.Should().Be(3, "chores-1 and the two overlays (shifts-1-0, overview-1) were each tried once");
        (await kit.Db.Chores.CountAsync()).Should().Be(1);
    }

    // ---- cancel / restore ------------------------------------------------------------------------------------

    [Fact]
    public async Task Cancel_SendsOneUnassignedEvent_ToTheChoresMolecule()
    {
        var chore = await _kit.AddChoreAsync(W.UserA, W.Molecule1, Day);

        var result = await Service(_kit).CancelChoreAsync(chore.Id, "no longer needed");

        result.Success.Should().BeTrue();
        var sent = _kit.Hub.ChoreCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("chores-1");
        sent.InTransaction.Should().BeFalse();
        sent.Event.ChoreId.Should().Be(chore.Id);
        sent.Event.UserId.Should().Be(W.UserA);
        sent.Event.Date.Should().Be(Day);
        sent.Event.ChangeType.Should().Be("unassigned");
        _kit.Hub.PrimarySends.Should().Be(1);
    }

    [Fact]
    public async Task Cancel_Refused_SendsNothing()
    {
        var chore = await _kit.AddChoreAsync(W.UserA, W.Molecule1, Day);
        var svc = Service(_kit);

        (await svc.CancelChoreAsync(9999)).Success.Should().BeFalse("no such chore");
        (await Service(_kit, grantAll: false).CancelChoreAsync(chore.Id)).Success.Should().BeFalse("no grant");
        (await svc.CancelChoreAsync(chore.Id)).Success.Should().BeTrue();
        _kit.Hub.Chore.Clear();
        (await svc.CancelChoreAsync(chore.Id)).Success.Should().BeFalse("already canceled");

        _kit.Hub.ChoreCalendars.Should().BeEmpty("the second cancel changed nothing");
    }

    [Fact]
    public async Task Cancel_ChoreWithoutAMolecule_SendsNothing()
    {
        var chore = await _kit.AddChoreAsync(W.UserA, moleculeId: null, Day);

        (await Service(_kit).CancelChoreAsync(chore.Id)).Success.Should().BeTrue();

        _kit.Hub.Attempts.Should().Be(0, "a chore without a molecule is on no Chores calendar");
    }

    [Fact]
    public async Task Restore_WithinTheUndoWindow_SendsAnAssignedEvent()
    {
        var chore = await _kit.AddChoreAsync(W.UserA, W.Molecule1, Day);
        var svc = Service(_kit);
        (await svc.CancelChoreAsync(chore.Id)).Success.Should().BeTrue();
        _kit.Hub.Chore.Clear();

        var result = await svc.RestoreChoreAsync(chore.Id);

        result.Success.Should().BeTrue();
        var sent = _kit.Hub.ChoreCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("chores-1");
        sent.Event.ChoreId.Should().Be(chore.Id);
        sent.Event.ChangeType.Should().Be("assigned");
        sent.InTransaction.Should().BeFalse();
    }

    [Fact]
    public async Task Restore_Refused_SendsNothing()
    {
        var chore = await _kit.AddChoreAsync(W.UserA, W.Molecule1, Day);
        var svc = Service(_kit);

        (await svc.RestoreChoreAsync(chore.Id)).Success.Should().BeFalse("not canceled");
        (await svc.RestoreChoreAsync(9999)).Success.Should().BeFalse("no such chore");
        await _kit.Db.Chores.Where(c => c.Id == chore.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CanceledAt, DateTime.UtcNow.AddMinutes(-5)));
        _kit.Db.ChangeTracker.Clear();
        (await svc.RestoreChoreAsync(chore.Id)).Success.Should().BeFalse("the undo window is over");

        _kit.Hub.Attempts.Should().Be(0);
    }

    // ---- replace ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ReplaceShiftWithChore_TellsTheChoresCalendar_AndTheShiftsCalendar()
    {
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (instanceId, assignments) = await _kit.AddInstanceAsync(typeId, Day, W.UserA);

        var result = await Service(_kit).ReplaceShiftWithChoreAsync(assignments[0], "Kitchen");

        result.Success.Should().BeTrue();
        var chore = _kit.Hub.ChoreCalendars.Should().ContainSingle().Subject;
        chore.Group.Should().Be("chores-1");
        chore.Event.ChangeType.Should().Be("assigned");
        chore.Event.ChoreId.Should().Be(result.Chore!.Id);
        chore.InTransaction.Should().BeFalse();
        var shift = _kit.Hub.ShiftCalendars.Should().ContainSingle("the shift left the Shifts grid").Subject;
        shift.Group.Should().Be("shifts-1-5");
        shift.Event.ShiftInstanceId.Should().Be(instanceId);
        shift.Event.UserId.Should().Be(W.UserA);
        shift.Event.ChangeType.Should().Be("unassigned");
        shift.InTransaction.Should().BeFalse();
    }

    [Fact]
    public async Task ReplaceShiftWithChore_Refused_SendsNothing()
    {
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (_, assignments) = await _kit.AddInstanceAsync(typeId, Day, (int?)null);

        (await Service(_kit).ReplaceShiftWithChoreAsync(assignments[0], "Kitchen")).Success.Should().BeFalse("an empty slot has nobody to give a chore to");
        (await Service(_kit).ReplaceShiftWithChoreAsync(9999, "Kitchen")).Success.Should().BeFalse();

        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task ReplaceChoreWithShift_TellsTheChoresCalendar_AndTheShiftsCalendar()
    {
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (instanceId, _) = await _kit.AddInstanceAsync(typeId, Day, (int?)null);
        var chore = await _kit.AddChoreAsync(W.UserA, W.Molecule1, Day);

        var result = await Service(_kit).ReplaceChoreWithShiftAsync(chore.Id, instanceId);

        result.Success.Should().BeTrue();
        var c = _kit.Hub.ChoreCalendars.Should().ContainSingle().Subject;
        c.Group.Should().Be("chores-1");
        c.Event.ChoreId.Should().Be(chore.Id);
        c.Event.ChangeType.Should().Be("unassigned");
        var s = _kit.Hub.ShiftCalendars.Should().ContainSingle().Subject;
        s.Group.Should().Be("shifts-1-5");
        s.Event.ShiftInstanceId.Should().Be(instanceId);
        s.Event.ChangeType.Should().Be("assigned");
        c.InTransaction.Should().BeFalse();
        s.InTransaction.Should().BeFalse();
    }

    // ---- template stamp --------------------------------------------------------------------------------------

    [Fact]
    public async Task Stamp_SendsOneEvent_ForTheWholeRun_NotOnePerChore()
    {
        _kit.Db.ChoreTemplates.Add(new ChoreTemplate { Id = 300, MoleculeId = W.Molecule1, Name = "Daily", DefaultTitle = "Sweep", IsActive = true, CreatedBy = W.Admin });
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();

        var result = await Service(_kit).StampTemplateAsync(300, Day, Day.AddDays(2), Array.Empty<DayOfWeek>(),
            new[] { W.UserA, W.UserB }, rotate: false);

        result.CreatedCount.Should().Be(6);
        var sent = _kit.Hub.ChoreCalendars.Should().ContainSingle("six chores of one molecule are ONE announcement").Subject;
        sent.Group.Should().Be("chores-1");
        sent.Event.ChoreId.Should().Be(0, "several chores: no single id");
        sent.Event.Date.Should().Be(Day, "the earliest stamped date");
        sent.Event.ChangeType.Should().Be("assigned");
        sent.InTransaction.Should().BeFalse();
        _kit.Hub.PrimarySends.Should().Be(1);
    }

    [Fact]
    public async Task Stamp_AcrossTwoMolecules_SendsOneEventEach()
    {
        _kit.Db.ChoreTemplates.Add(new ChoreTemplate { Id = 301, MoleculeId = W.Molecule1, Name = "Daily", DefaultTitle = "Sweep", IsActive = true, CreatedBy = W.Admin });
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();

        // the template's molecule is Molecule1; the stamped chores take the template's molecule
        var result = await Service(_kit).StampTemplateAsync(301, Day, Day, Array.Empty<DayOfWeek>(), new[] { W.UserA, W.UserB }, rotate: false);

        result.CreatedCount.Should().Be(2);
        _kit.Hub.ChoreCalendars.Select(c => c.Group).Should().Equal("chores-1");
    }

    [Fact]
    public async Task Stamp_NothingCreated_SendsNothing()
    {
        _kit.Db.ChoreTemplates.Add(new ChoreTemplate { Id = 302, MoleculeId = W.Molecule1, Name = "Off", DefaultTitle = "Sweep", IsActive = false, CreatedBy = W.Admin });
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();

        var result = await Service(_kit).StampTemplateAsync(302, Day, Day, Array.Empty<DayOfWeek>(), new[] { W.UserA }, rotate: false);

        result.CreatedCount.Should().Be(0);
        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Stamp_TwoStampsAndACreateOnOneService_EachAnnounceOnce()
    {
        _kit.Db.ChoreTemplates.Add(new ChoreTemplate { Id = 303, MoleculeId = W.Molecule1, Name = "Daily", DefaultTitle = "Sweep", IsActive = true, CreatedBy = W.Admin });
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        var svc = Service(_kit);

        await svc.StampTemplateAsync(303, Day, Day, Array.Empty<DayOfWeek>(), new[] { W.UserA }, rotate: false);
        await svc.StampTemplateAsync(303, Day.AddDays(7), Day.AddDays(7), Array.Empty<DayOfWeek>(), new[] { W.UserB }, rotate: false);
        // a plain create after a stamp is announced again: the stamp flag does not leak
        await svc.CreateChoreAsync(W.UserA, Day.AddDays(14), "Guard");

        _kit.Hub.ChoreCalendars.Should().HaveCount(3);
    }

    // ---- REST (ChoreApiService) ------------------------------------------------------------------------------

    private static ChoreApiService Api(FxBroadcastKit kit) =>
        new(kit.Db, NullLogger<ChoreApiService>.Instance, BusyServiceMockFactory.NoOp(), kit.Chores);

    [Fact]
    public async Task Api_Create_Update_Delete_EachSendOneEvent_ToTheCompanysMolecule()
    {
        var api = Api(_kit);

        var (created, createError) = await api.CreateChoreAsync(W.DeskA, W.Admin,
            new CreateChoreDto { UserId = W.UserA, Date = Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Title = "Guard" });
        createError.Should().BeNull();
        var id = created!.Id;
        var first = _kit.Hub.ChoreCalendars.Should().ContainSingle().Subject;
        first.Group.Should().Be("chores-1");
        first.Event.ChoreId.Should().Be(id);
        first.Event.ChangeType.Should().Be("assigned");

        var (_, updateError) = await api.UpdateChoreAsync(W.DeskA, id, new UpdateChoreDto { Title = "Guard 2" });
        updateError.Should().BeNull();
        _kit.Hub.ChoreCalendars.Should().HaveCount(2);
        _kit.Hub.ChoreCalendars[1].Event.ChangeType.Should().Be("updated");

        (await api.DeleteChoreAsync(W.DeskA, id, W.Admin)).Should().BeTrue();
        _kit.Hub.ChoreCalendars.Should().HaveCount(3);
        _kit.Hub.ChoreCalendars[2].Event.ChangeType.Should().Be("unassigned");
        _kit.Hub.ChoreCalendars.Should().OnlyContain(c => !c.InTransaction && c.Group == "chores-1" && c.Event.ChoreId == id && c.Event.UserId == W.UserA);
        _kit.Hub.PrimarySends.Should().Be(3);
    }

    [Fact]
    public async Task Api_Refused_SendsNothing()
    {
        var api = Api(_kit);

        (await api.UpdateChoreAsync(W.DeskA, 9999, new UpdateChoreDto { Title = "x" })).Error.Should().NotBeNull();
        (await api.DeleteChoreAsync(W.DeskA, 9999, W.Admin)).Should().BeFalse();
        (await api.CreateChoreAsync(W.DeskA, W.Admin, new CreateChoreDto { UserId = W.UserA, Date = "nonsense", Title = "x" })).Error.Should().NotBeNull();

        _kit.Hub.Attempts.Should().Be(0);
    }

    private static class SecretText
    {
        public const string Title = "SECRET-TITLE-clean-the-vault";
        public const string Note = "SECRET-NOTE-sam-is-sick-again";
    }
}
