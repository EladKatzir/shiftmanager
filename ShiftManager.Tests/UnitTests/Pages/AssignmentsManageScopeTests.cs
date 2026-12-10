using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Pages.Assignments;
using ShiftManager.Tests.Helpers;
using Xunit;
using static ShiftManager.Tests.Helpers.ShiftAssignScopeWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-09 (DEF-AES): /Assignments/Manage — the GET creates an instance and the POST assigns into it, so both are
/// authorized by the shift type's own scope (not "the caller's desk equals the type's effective desk", which for a
/// molecule type is always the caller's own desk), reuse the shared (type, date) instance instead of creating a
/// second one per desk, and stamp a new instance inside the type's scope. Remove / AssignTrainee / RemoveTrainee
/// are authorized by the slot's shift type too (they used the slot's desk and skipped the check whenever the
/// tenant filter hid the row).
/// </summary>
public sealed class AssignmentsManageScopeTests
{
    private static readonly DateOnly D = ShiftAssignScopeWorld.D;

    private static void ShouldBeAccessDenied(IActionResult result)
        => result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/AccessDenied");

    // ---------------------------------------------------------------- GET / POST

    [Fact]
    public async Task Get_ByAForeignMoleculeAdmin_IsAccessDenied_AndCreatesNoInstance()
    {
        using var w = Create();
        using var req = w.As(M1Admin);

        var result = await req.Manage(StM2, D).OnGetAsync();

        ShouldBeAccessDenied(result);
        (await w.InstancesOfAsync(StM2)).Should().BeEmpty();
    }

    [Fact]
    public async Task Get_WithoutAnyAssignGrant_IsAccessDenied_AndCreatesNoInstance()
    {
        using var w = Create();
        using var req = w.As(NoGrant);

        var result = await req.Manage(StM1, D).OnGetAsync();

        ShouldBeAccessDenied(result);
        (await w.InstancesOfAsync(StM1)).Should().BeEmpty();
    }

    [Fact]
    public async Task Post_ByAForeignMoleculeAdmin_IsAccessDenied_AndNothingIsWritten()
    {
        using var w = Create();
        using var req = w.As(M1Admin);
        var page = req.Manage(StM2, D);
        page.SelectedUserId = EmpA1;

        var result = await page.OnPostAsync();

        ShouldBeAccessDenied(result);
        (await w.InstancesOfAsync(StM2)).Should().BeEmpty();
        (await w.Db.ShiftAssignments.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Get_ByTheOwningMoleculeAdmin_ReusesTheSharedInstanceOfTheTypeAndDate()
    {
        using var w = Create();
        var (existing, _) = w.AddInstance(StM2, D, DeskB2);
        using var req = w.As(M2Admin);
        var page = req.Manage(StM2, D);

        var result = await page.OnGetAsync();

        result.Should().BeOfType<PageResult>();
        (await w.InstancesOfAsync(StM2)).Should().ContainSingle("a molecule type has ONE instance per date, whatever desk stamped it");
        page.Instance.Id.Should().Be(existing);
    }

    [Fact]
    public async Task Get_ByAnAreaAdminOutsideTheMolecule_StampsTheNewInstanceInsideIt()
    {
        using var w = Create();
        using var req = w.As(AreaAdmin);

        var result = await req.Manage(StM2, D).OnGetAsync();

        result.Should().BeOfType<PageResult>();
        (await w.InstancesOfAsync(StM2)).Should().ContainSingle()
            .Which.CompanyId.Should().Be(DeskB1, "not the area admin's own DeskA1 (outside Molecule 2)");
    }

    [Fact]
    public async Task Get_ByTheOwningMoleculeAdmin_StampsTheirDesk()
    {
        using var w = Create();
        using var req = w.As(M2Admin);

        var result = await req.Manage(StM2, D).OnGetAsync();

        result.Should().BeOfType<PageResult>();
        (await w.InstancesOfAsync(StM2)).Should().ContainSingle().Which.CompanyId.Should().Be(DeskB1);
    }

    [Fact]
    public async Task Post_ByTheOwningMoleculeAdmin_AssignsIntoTheInstance()
    {
        using var w = Create();
        var (instance, _) = w.AddInstance(StM2, D, DeskB1); // StaffingRequired 1, no slot yet
        using var req = w.As(M2Admin);
        var page = req.Manage(StM2, D);
        page.SelectedUserId = EmpB1;

        var result = await page.OnPostAsync();

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().BeNull("success redirects back to the page");
        (await w.SlotsOfAsync(instance)).Should().ContainSingle().Which.UserId.Should().Be(EmpB1);
    }

    // ---------------------------------------------------------------- Remove

    [Fact]
    public async Task Remove_OfAMisStampedSlot_ByTheOwningMoleculeAdmin_Removes()
    {
        using var w = Create();
        var (_, slots) = w.AddInstance(StM2, D, DeskA1, Slots((EmpB2, DeskB2)));
        using var req = w.As(M2Admin);

        await req.Manage(StM2, D).OnPostRemoveAsync(slots[0]);

        (await w.SlotAsync(slots[0])).Should().BeNull("the owning molecule can remove a slot on its own shift type");
    }

    [Fact]
    public async Task Remove_OfAMisStampedSlot_ByTheForeignMoleculeAdmin_IsAccessDenied()
    {
        using var w = Create();
        var (_, slots) = w.AddInstance(StM2, D, DeskA1, Slots((EmpB2, DeskA1)));
        using var req = w.As(M1Admin);

        var result = await req.Manage(StM2, D).OnPostRemoveAsync(slots[0]);

        ShouldBeAccessDenied(result);
        (await w.SlotAsync(slots[0])).Should().NotBeNull("the slot's desk (DeskA1) does not authorize Molecule 1 on a Molecule-2 shift");
    }

    // ---------------------------------------------------------------- trainee handlers

    [Fact]
    public async Task AssignTrainee_OnAForeignMoleculesSlot_IsAccessDenied_EvenWhenTheTenantFilterHidesTheSlot()
    {
        using var w = Create();
        var (_, slots) = w.AddInstance(StM2, D, DeskB1, Slots((EmpB2, DeskB2)));
        using var req = w.As(M1Admin);

        var result = await req.Manage(StM2, D).OnPostAssignTraineeAsync(slots[0], EmpB1);

        ShouldBeAccessDenied(result);
        req.Trainee.Verify(t => t.AssignTraineeToShiftAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task AssignTrainee_OnAMisStampedSlotOnTheCallersDesk_ByTheForeignMoleculeAdmin_IsAccessDenied()
    {
        using var w = Create();
        var (_, slots) = w.AddInstance(StM2, D, DeskA1, Slots((EmpB2, DeskA1)));
        using var req = w.As(M1Admin);

        var result = await req.Manage(StM2, D).OnPostAssignTraineeAsync(slots[0], EmpA2);

        ShouldBeAccessDenied(result);
        req.Trainee.Verify(t => t.AssignTraineeToShiftAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task RemoveTrainee_OnAForeignMoleculesSlot_IsAccessDenied()
    {
        using var w = Create();
        var (_, slots) = w.AddInstance(StM2, D, DeskB1, Slots((EmpB2, DeskB2)));
        using var req = w.As(M1Admin);

        var result = await req.Manage(StM2, D).OnPostRemoveTraineeAsync(slots[0]);

        ShouldBeAccessDenied(result);
        req.Trainee.Verify(t => t.RemoveTraineeFromShiftAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task TraineeHandlers_OnAMisStampedSlot_ByTheOwningMoleculeAdmin_ReachTheTraineeService()
    {
        using var w = Create();
        var (_, slots) = w.AddInstance(StM2, D, DeskA1, Slots((EmpB2, DeskB2)));
        using var req = w.As(M2Admin);

        var assign = await req.Manage(StM2, D).OnPostAssignTraineeAsync(slots[0], EmpB1);
        var remove = await req.Manage(StM2, D).OnPostRemoveTraineeAsync(slots[0]);

        assign.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().BeNull("back to the page, not /AccessDenied");
        remove.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().BeNull();
        req.Trainee.Verify(t => t.AssignTraineeToShiftAsync(slots[0], EmpB1, M2Admin), Times.Once);
        req.Trainee.Verify(t => t.RemoveTraineeFromShiftAsync(slots[0], It.IsAny<string>(), M2Admin), Times.Once);
    }

    // ---------------------------------------------------------------- R79: the assignee desk
    // Manage opens THE shared (type, date) instance wherever it is stamped, so the people it offers and accepts are
    // the caller's ACTIVE desk's (BASE's effective rule) — provided that desk lies inside the shift type's scope —
    // not the instance's desk (which locked every assigner on another desk of the scope out). A new slot carries the
    // assignee's desk, as the calendar's AssignShiftAsync stamps it.

    private const string DeskOutsideScope = "AssignmentManage_DeskOutsideScope";

    private static void ShouldHaveAssigned(IActionResult result)
        => result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().BeNull("success redirects back to the page");

    [Fact]
    public async Task Get_ByTheOtherDesksMoleculeAdmin_OnADeskB1StampedInstance_ListsTheirOwnDesksPeople()
    {
        using var w = Create();
        w.AddInstance(StM2, D, DeskB1);
        using var req = w.As(M2AdminB2);
        var page = req.Manage(StM2, D);

        var result = await page.OnGetAsync();

        result.Should().BeOfType<PageResult>();
        page.ActiveUsers.Select(u => u.Id).Should().Contain(EmpB2, "the caller's active desk (DeskB2) lies inside Molecule 2")
            .And.NotContain(EmpB1, "the instance's desk is not the caller's desk");
        page.Error.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task Post_ByTheOtherDesksMoleculeAdmin_OnADeskB1StampedInstance_AssignsTheirDesksPerson()
    {
        using var w = Create();
        var (instance, _) = w.AddInstance(StM2, D, DeskB1);
        using var req = w.As(M2AdminB2);
        var page = req.Manage(StM2, D);
        page.SelectedUserId = EmpB2;

        var result = await page.OnPostAsync();

        ShouldHaveAssigned(result);
        var slot = (await w.SlotsOfAsync(instance)).Should().ContainSingle().Subject;
        slot.UserId.Should().Be(EmpB2);
        slot.CompanyId.Should().Be(DeskB2, "the slot carries the assignee's desk");
    }

    [Fact]
    public async Task Post_ByTheOtherDesksMoleculeAdmin_OfThePersonOfTheInstancesDesk_IsRefused()
    {
        using var w = Create();
        var (instance, _) = w.AddInstance(StM2, D, DeskB1);
        using var req = w.As(M2AdminB2);
        var page = req.Manage(StM2, D);
        page.SelectedUserId = EmpB1;

        var result = await page.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        page.Error.Should().NotBeNullOrEmpty();
        (await w.SlotsOfAsync(instance)).Should().BeEmpty("only the caller's active desk's people are offered and accepted");
    }

    [Fact]
    public async Task Post_ByAnAreaAdminWhoseActiveDeskIsInsideTheMolecule_OnAnotherDesksInstance_Assigns()
    {
        using var w = Create();
        var (instance, _) = w.AddInstance(StM1, D, DeskA2);
        using var req = w.As(AreaAdmin); // active desk DeskA1, inside Molecule 1
        var page = req.Manage(StM1, D);
        page.SelectedUserId = EmpA1;

        var result = await page.OnPostAsync();

        ShouldHaveAssigned(result);
        var slot = (await w.SlotsOfAsync(instance)).Should().ContainSingle().Subject;
        slot.UserId.Should().Be(EmpA1);
        slot.CompanyId.Should().Be(DeskA1);
    }

    [Fact]
    public async Task Post_ByASiblingMoleculeAreaTypeAssignerWhoseActiveDeskIsInsideTheArea_Assigns()
    {
        using var w = Create();
        var (instance, _) = w.AddInstance(StAreaWithMol, D, DeskA1); // creator molecule = Molecule 1
        using var req = w.As(M2Admin); // active desk DeskB1, Molecule 2, inside Area 1
        var page = req.Manage(StAreaWithMol, D);
        page.SelectedUserId = EmpB1;

        var result = await page.OnPostAsync();

        ShouldHaveAssigned(result);
        var slot = (await w.SlotsOfAsync(instance)).Should().ContainSingle().Subject;
        slot.UserId.Should().Be(EmpB1);
        slot.CompanyId.Should().Be(DeskB1);
    }

    [Fact]
    public async Task Post_ByADepartmentLead_OnAnotherDesksInstanceOfTheirMolecule_AssignsTheirDesksPerson()
    {
        using var w = Create();
        var (instance, _) = w.AddInstance(StM1, D, DeskA2);
        using var req = w.As(DeptLead); // desk-scoped grant on DeskA1 (RD-11)
        var page = req.Manage(StM1, D);
        page.SelectedUserId = EmpA1;

        var result = await page.OnPostAsync();

        ShouldHaveAssigned(result);
        var slot = (await w.SlotsOfAsync(instance)).Should().ContainSingle().Subject;
        slot.UserId.Should().Be(EmpA1);
        slot.CompanyId.Should().Be(DeskA1);
    }

    [Theory]
    [InlineData(AreaAdmin, StM2, DeskB1)]           // DeskA1 is outside Molecule 2
    [InlineData(Project1Holder, StAreaNoMol, DeskA1)] // DeskC is outside Area 1
    [InlineData(Admin, StM2, DeskB1)]               // AdminAccess: authorized, but DeskA1 is outside Molecule 2
    public async Task Get_ByAnAssignerWhoseActiveDeskIsOutsideTheScope_ShowsTheMessage_AndNoCandidates(
        int actor, int shiftTypeId, int instanceDesk)
    {
        using var w = Create();
        w.AddInstance(shiftTypeId, D, instanceDesk);
        using var req = w.As(actor);
        var page = req.Manage(shiftTypeId, D);

        var result = await page.OnGetAsync();

        result.Should().BeOfType<PageResult>("the caller may assign this type — only their desk cannot supply people");
        page.ActiveUsers.Should().BeEmpty();
        page.Error.Should().Be(DeskOutsideScope, "a clear message instead of an empty list");
    }

    [Theory]
    [InlineData(AreaAdmin, StM2, DeskB1, EmpA1)]
    [InlineData(AreaAdmin, StM2, DeskB1, EmpB1)]
    [InlineData(Project1Holder, StAreaNoMol, DeskA1, EmpC)]
    [InlineData(Admin, StM2, DeskB1, EmpA1)]
    public async Task Post_ByAnAssignerWhoseActiveDeskIsOutsideTheScope_IsRefused_AndNothingIsAssigned(
        int actor, int shiftTypeId, int instanceDesk, int selected)
    {
        using var w = Create();
        var (instance, _) = w.AddInstance(shiftTypeId, D, instanceDesk);
        using var req = w.As(actor);
        var page = req.Manage(shiftTypeId, D);
        page.SelectedUserId = selected;

        var result = await page.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        page.Error.Should().Be(DeskOutsideScope);
        (await w.SlotsOfAsync(instance)).Should().BeEmpty();
        (await w.Db.ShiftAssignments.CountAsync()).Should().Be(0);
    }
}
