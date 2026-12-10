using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using Xunit;
using static ShiftManager.Tests.Helpers.ShiftAssignScopeWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-09 (DEF-AES, BV-12): the live assignment paths of <see cref="TableModel"/> are authorized by the shift type's
/// own scope — never by the caller's login desk (AssignEmployee) and never by the instance's stamped desk (Clear and
/// every other instance-based handler) — and a new instance is stamped inside the type's scope.
///
/// <para>BV-12 shape: the Molecule-1 ("Oren") admin assigned a Molecule-2 ("Ella") employee into a Molecule-2 shift;
/// the instance was stamped with the Oren admin's desk, so the Ella admin got 403 when clearing it.</para>
/// </summary>
public sealed class AssignEmployeeScopeTests
{
    private static readonly DateOnly D = ShiftAssignScopeWorld.D;

    private static void VerifyNoLiveAssign(RequestScope req)
        => req.Assignment.Verify(s => s.AssignShiftAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(),
            It.IsAny<string?>(), It.IsAny<string?>()), Times.Never);

    // ---------------------------------------------------------------- AssignEmployee

    [Fact]
    public async Task AssignEmployee_Molecule1Admin_IntoAMolecule2Shift_Gets403_AndNoInstanceIsCreated()
    {
        using var w = Create();
        using var req = w.As(M1Admin);

        var result = await req.Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest
        { ShiftTypeId = StM2, Date = D, UserId = EmpB2 });

        StatusOf(result).Should().Be(403);
        (await w.InstancesOfAsync(StM2)).Should().BeEmpty("a refused assignment must not leave an instance behind");
        VerifyNoLiveAssign(req);
    }

    [Fact]
    public async Task AssignEmployee_Molecule2Admin_IntoAMolecule2Shift_Succeeds_StampedInMolecule2()
    {
        using var w = Create();
        using var req = w.As(M2Admin);

        var result = await req.Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest
        { ShiftTypeId = StM2, Date = D, UserId = EmpB2 });

        StatusOf(result).Should().Be(200);
        Succeeded(result).Should().BeTrue();
        var instance = (await w.InstancesOfAsync(StM2)).Should().ContainSingle().Subject;
        instance.CompanyId.Should().Be(DeskB1, "the actor's own desk is in Molecule 2");
        req.Assignment.Verify(s => s.AssignShiftAsync(EmpB2, instance.Id, M2Admin, It.IsAny<string?>(), It.IsAny<string?>()), Times.Once);
    }

    [Fact]
    public async Task AssignEmployee_ClaimDeskOutsideTheMolecule_StampsTheAssigneesDeskInsideIt()
    {
        using var w = Create();
        using var req = w.As(AreaAdmin); // home DeskA1 (Molecule 1); Area-1 grant covers Molecule 2

        var result = await req.Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest
        { ShiftTypeId = StM2, Date = D, UserId = EmpB2 });

        Succeeded(result).Should().BeTrue();
        (await w.InstancesOfAsync(StM2)).Should().ContainSingle()
            .Which.CompanyId.Should().Be(DeskB2, "today's mis-stamp (the actor's DeskA1) is replaced by a desk inside Molecule 2");
    }

    [Fact]
    public async Task AssignEmployee_SwitchedMultiDeskMember_StampsTheActiveDesk()
    {
        using var w = Create();
        using var req = w.As(MultiDesk, switchedDesk: DeskA2);

        var result = await req.Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest
        { ShiftTypeId = StM1, Date = D, UserId = EmpA1 });

        Succeeded(result).Should().BeTrue();
        (await w.InstancesOfAsync(StM1)).Should().ContainSingle()
            .Which.CompanyId.Should().Be(DeskA2, "the switched (active) desk, not the login-claim desk DeskA1");
    }

    [Fact]
    public async Task AssignEmployee_SiblingMoleculeAssigner_OnAnAreaType_Succeeds_StampedOnTheirDesk()
    {
        using var w = Create();
        using var req = w.As(M2Admin);

        var result = await req.Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest
        { ShiftTypeId = StAreaWithMol, Date = D, UserId = EmpB2 });

        Succeeded(result).Should().BeTrue("RD-03: an assigner of a sibling molecule of the area may assign the area type");
        (await w.InstancesOfAsync(StAreaWithMol)).Should().ContainSingle().Which.CompanyId.Should().Be(DeskB1);
    }

    [Fact]
    public async Task AssignEmployee_OtherAreaAssigner_OnAnAreaType_Gets403_AndNoInstance()
    {
        using var w = Create();
        using var req = w.As(OtherAreaAdmin);

        var result = await req.Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest
        { ShiftTypeId = StAreaWithMol, Date = D, UserId = EmpA1 });

        StatusOf(result).Should().Be(403);
        (await w.InstancesOfAsync(StAreaWithMol)).Should().BeEmpty();
        VerifyNoLiveAssign(req);
    }

    [Fact]
    public async Task AssignEmployee_DepartmentLead_OnTheirMoleculesType_ForAnotherDeskOfTheMolecule_Succeeds()
    {
        using var w = Create();
        using var req = w.As(DeptLead);

        var result = await req.Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest
        { ShiftTypeId = StM1, Date = D, UserId = EmpA2 });

        Succeeded(result).Should().BeTrue("RD-11: a desk-scoped AssignShifts grant keeps today's reach on its molecule's types");
    }

    [Fact]
    public async Task AssignEmployee_DepartmentLead_OnAnotherMoleculesType_Gets403()
    {
        using var w = Create();
        using var req = w.As(DeptLead);

        var result = await req.Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest
        { ShiftTypeId = StM2, Date = D, UserId = EmpB2 });

        StatusOf(result).Should().Be(403);
        (await w.InstancesOfAsync(StM2)).Should().BeEmpty();
    }

    [Fact]
    public async Task AssignEmployee_JobTypeMismatch_Gets403()
    {
        using var w = Create();
        using var req = w.As(AlhutLead);

        var result = await req.Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest
        { ShiftTypeId = StM1Text, Date = D, UserId = EmpA1 });

        StatusOf(result).Should().Be(403);
        (await w.InstancesOfAsync(StM1Text)).Should().BeEmpty();
    }

    [Fact]
    public async Task AssignEmployee_TypeWhoseScopeHasNoDesk_IsRefused_AndNoInstanceIsCreated_EvenForAdminAccess()
    {
        using var w = Create();
        using var req = w.As(Admin);

        var result = await req.Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest
        { ShiftTypeId = StM6, Date = D, UserId = EmpA1 });

        Succeeded(result).Should().BeFalse("no desk lies inside Molecule 6, so none may be defaulted (today: the caller's DeskA1)");
        (await w.InstancesOfAsync(StM6)).Should().BeEmpty();
        VerifyNoLiveAssign(req);
    }

    [Fact]
    public async Task AssignEmployee_ExplicitInstanceId_JusticeMakeItReal_OwningMoleculeAdmin_FillsThatInstance()
    {
        using var w = Create();
        var (misStamped, _) = w.AddInstance(StM2, D, DeskA1, Slots((null, DeskA1)));
        using var req = w.As(M2Admin);

        var result = await req.Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest
        { ShiftTypeId = StM2, Date = D, UserId = EmpB1, ShiftInstanceId = misStamped });

        Succeeded(result).Should().BeTrue();
        req.Assignment.Verify(s => s.AssignShiftAsync(EmpB1, misStamped, M2Admin, It.IsAny<string?>(), It.IsAny<string?>()), Times.Once);
    }

    [Fact]
    public async Task AssignEmployee_ExplicitInstanceId_ForeignMoleculeAdmin_Gets403()
    {
        using var w = Create();
        var (misStamped, _) = w.AddInstance(StM2, D, DeskA1, Slots((null, DeskA1)));
        using var req = w.As(M1Admin);

        var result = await req.Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest
        { ShiftTypeId = StM2, Date = D, UserId = EmpA1, ShiftInstanceId = misStamped });

        StatusOf(result).Should().Be(403, "the stamped desk (DeskA1) does not make a Molecule-2 shift assignable by Molecule 1");
        VerifyNoLiveAssign(req);
    }

    // ---------------------------------------------------------------- ClearAssignment (BV-12)

    [Fact]
    public async Task ClearAssignment_OfAMisStampedInstance_ByTheOwningMoleculeAdmin_Succeeds()
    {
        using var w = Create();
        var (_, slots) = w.AddInstance(StM2, D, DeskA1, Slots((EmpB2, DeskB2)));
        using var req = w.As(M2Admin);

        var result = await req.Table().OnPostClearAssignmentAsync(new TableModel.ClearAssignmentRequest { AssignmentId = slots[0] });

        StatusOf(result).Should().Be(200);
        Succeeded(result).Should().BeTrue("the owning molecule's admin is no longer locked out of a mis-stamped instance");
        (await w.SlotAsync(slots[0]))!.UserId.Should().BeNull();
    }

    [Fact]
    public async Task ClearAssignment_OfAMisStampedInstance_ByTheForeignMoleculeAdmin_Gets403()
    {
        using var w = Create();
        var (_, slots) = w.AddInstance(StM2, D, DeskA1, Slots((EmpB2, DeskB2)));
        using var req = w.As(M1Admin);

        var result = await req.Table().OnPostClearAssignmentAsync(new TableModel.ClearAssignmentRequest { AssignmentId = slots[0] });

        StatusOf(result).Should().Be(403);
        (await w.SlotAsync(slots[0]))!.UserId.Should().Be(EmpB2);
    }

    // ---------------------------------------------------------------- every other instance-based handler

    public static TheoryData<string> InstanceHandlers => new()
    {
        "UnassignEmployee", "AssignUserToSlot", "ChangeUser", "AddTrainee", "RemoveTrainee",
        "UpdateShiftStaffing", "DetachInstance", "ResetInstanceToProgram", "DeleteShiftInstance", "ClearAssignment"
    };

    /// <summary>The BV-12 instance: a Molecule-2 shift stamped on the Molecule-1 desk DeskA1 (detached from a program so
    /// Reset reaches its authorization), one slot filled by a Molecule-2 employee, one empty slot.</summary>
    private static (int Instance, int Filled, int Empty) SeedMisStamped(ShiftAssignScopeWorld w)
    {
        var (instance, slots) = w.AddInstance(StM2, D, DeskA1, Slots((EmpB2, DeskB2), (null, DeskA1)),
            isDetached: true, originalProgramId: 77);
        return (instance, slots[0], slots[1]);
    }

    private static Task<IActionResult> InvokeAsync(TableModel t, string handler, (int Instance, int Filled, int Empty) s, int actor)
        => handler switch
        {
            "UnassignEmployee" => t.OnPostUnassignEmployeeAsync(new TableModel.UnassignEmployeeRequest { AssignmentId = s.Filled }),
            "AssignUserToSlot" => t.OnPostAssignUserToSlotAsync(new TableModel.AssignUserToSlotRequest { AssignmentId = s.Empty, UserId = EmpB1 }),
            "ChangeUser" => t.OnPostChangeUserAsync(new TableModel.ChangeUserRequest { AssignmentId = s.Filled, NewUserId = EmpB1 }),
            "AddTrainee" => t.OnPostAddTraineeAsync(new TableModel.AddTraineeRequest { AssignmentId = s.Filled, TraineeUserId = EmpB1 }),
            "RemoveTrainee" => t.OnPostRemoveTraineeAsync(new TableModel.RemoveTraineeRequest { AssignmentId = s.Filled }),
            "UpdateShiftStaffing" => t.OnPostUpdateShiftStaffingAsync(new TableModel.UpdateShiftStaffingRequest { ShiftInstanceId = s.Instance, StaffingRequired = 3 }),
            "DetachInstance" => t.OnPostDetachInstanceAsync(new TableModel.DetachInstanceRequest { ShiftInstanceId = s.Instance, Reason = "p009" }),
            "ResetInstanceToProgram" => t.OnPostResetInstanceToProgramAsync(new TableModel.ResetInstanceRequest { ShiftInstanceId = s.Instance }),
            // Molecule mode for the owning admin (the lookup keys off the type's molecule); company mode (the stamped
            // desk is the actor's own desk) for the foreign admin — both reach the authorization.
            "DeleteShiftInstance" => t.OnPostDeleteShiftInstanceAsync(new TableModel.DeleteShiftInstanceRequest
            { ShiftInstanceId = s.Instance, MoleculeId = actor == M2Admin ? Molecule2 : null }),
            "ClearAssignment" => t.OnPostClearAssignmentAsync(new TableModel.ClearAssignmentRequest { AssignmentId = s.Filled }),
            _ => throw new ArgumentOutOfRangeException(nameof(handler), handler, null)
        };

    [Theory]
    [MemberData(nameof(InstanceHandlers))]
    public async Task InstanceHandler_OnAMisStampedInstance_OwningMoleculeAdmin_IsAuthorizedByTheShiftType(string handler)
    {
        using var w = Create();
        var seeded = SeedMisStamped(w);
        using var req = w.As(M2Admin);

        var result = await InvokeAsync(req.Table(), handler, seeded, M2Admin);

        StatusOf(result).Should().NotBe(403, $"{handler} must authorize through the instance's shift type (Molecule 2), not its stamped desk");
        Succeeded(result).Should().BeTrue($"{handler} by the owning molecule's admin applies");
    }

    [Theory]
    [MemberData(nameof(InstanceHandlers))]
    public async Task InstanceHandler_OnAMisStampedInstance_ForeignMoleculeAdmin_Gets403(string handler)
    {
        using var w = Create();
        var seeded = SeedMisStamped(w);
        using var req = w.As(M1Admin);

        var result = await InvokeAsync(req.Table(), handler, seeded, M1Admin);

        StatusOf(result).Should().Be(403, $"{handler}: the stamped desk DeskA1 must not authorize Molecule 1 on a Molecule-2 shift");
        (await w.InstancesOfAsync(StM2)).Should().ContainSingle("nothing was deleted");
        (await w.SlotAsync(seeded.Filled))!.UserId.Should().Be(EmpB2, "nothing was changed");
    }
}
