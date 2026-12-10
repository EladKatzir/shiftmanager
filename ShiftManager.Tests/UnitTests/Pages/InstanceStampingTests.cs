using System.Globalization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using Xunit;
using static ShiftManager.Tests.Helpers.ShiftAssignScopeWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-09 (DEF-AES): every instance-creation site of <see cref="TableModel"/> stamps the new instance AND its slots
/// on a desk inside the shift type's scope, resolved by the scope service — never the caller's login desk
/// (EnsureShiftInstance, CreateShiftInstance) and never a desk copied from another instance (FillRange). FillRange is
/// authorized through the source instance's shift type, not its stamped desk, so a legacy mis-stamp neither locks out
/// the owning molecule nor lets the foreign one spread it.
/// </summary>
public sealed class InstanceStampingTests
{
    private static readonly DateOnly D = ShiftAssignScopeWorld.D;
    private static readonly DateOnly D1 = D.AddDays(1);
    private static readonly DateOnly D2 = D.AddDays(2);

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task ShouldBeStampedAsync(ShiftAssignScopeWorld w, ShiftManager.Models.ShiftInstance instance, int desk, int slotCount)
    {
        instance.CompanyId.Should().Be(desk);
        var slots = await w.SlotsOfAsync(instance.Id);
        slots.Should().HaveCount(slotCount);
        slots.Should().OnlyContain(s => s.CompanyId == desk, "slots of a new instance carry the instance's desk");
    }

    // ---------------------------------------------------------------- EnsureShiftInstance / CreateShiftInstance

    [Fact]
    public async Task Ensure_ByAnAreaAdminWhoseDeskIsOutsideTheMolecule_StampsInsideTheMolecule()
    {
        using var w = Create();
        using var req = w.As(AreaAdmin);

        var result = await req.Table().OnPostEnsureShiftInstanceAsync(new TableModel.EnsureShiftInstanceRequest
        { ShiftTypeId = StM2, Date = D, StaffingRequired = 2 });

        Succeeded(result).Should().BeTrue();
        var instance = (await w.InstancesOfAsync(StM2)).Should().ContainSingle().Subject;
        await ShouldBeStampedAsync(w, instance, DeskB1, 2);
    }

    [Fact]
    public async Task Create_ByAnAreaAdminWhoseDeskIsOutsideTheMolecule_StampsInsideTheMolecule()
    {
        using var w = Create();
        using var req = w.As(AreaAdmin);

        var result = await req.Table().OnPostCreateShiftInstanceAsync(new TableModel.CreateShiftInstanceRequest
        { ShiftTypeId = StM2, Date = D, StaffingRequired = 2 });

        Succeeded(result).Should().BeTrue();
        var instance = (await w.InstancesOfAsync(StM2)).Should().ContainSingle().Subject;
        await ShouldBeStampedAsync(w, instance, DeskB1, 2);
    }

    [Fact]
    public async Task Ensure_ByAnAreaTypeAssignerWhoseDeskIsOutsideTheArea_StampsInsideTheArea()
    {
        using var w = Create();
        using var req = w.As(Project1Holder); // Project-1 grant, own desk DeskC in Area 2

        var result = await req.Table().OnPostEnsureShiftInstanceAsync(new TableModel.EnsureShiftInstanceRequest
        { ShiftTypeId = StAreaNoMol, Date = D, StaffingRequired = 1 });

        Succeeded(result).Should().BeTrue();
        var instance = (await w.InstancesOfAsync(StAreaNoMol)).Should().ContainSingle().Subject;
        await ShouldBeStampedAsync(w, instance, DeskA1, 1);
    }

    [Fact]
    public async Task Ensure_BySwitchedMultiDeskMember_StampsTheActiveDesk_SoTheInstanceIsVisibleOnIt()
    {
        using var w = Create();
        using var req = w.As(MultiDesk, switchedDesk: DeskA2);

        var result = await req.Table().OnPostEnsureShiftInstanceAsync(new TableModel.EnsureShiftInstanceRequest
        { ShiftTypeId = StM1, Date = D, StaffingRequired = 1 });

        Succeeded(result).Should().BeTrue();
        var instance = (await w.InstancesOfAsync(StM1)).Should().ContainSingle().Subject;
        await ShouldBeStampedAsync(w, instance, DeskA2, 1);
        (await req.Db.ShiftInstances.AsNoTracking().AnyAsync(i => i.Id == instance.Id))
            .Should().BeTrue("the tenant filter of the active desk shows the instance the member just created");
    }

    [Fact]
    public async Task Ensure_ByTheMoleculesOwnAdmin_StampsTheirDesk_AsToday()
    {
        using var w = Create();
        using var req = w.As(M1Admin);

        var result = await req.Table().OnPostEnsureShiftInstanceAsync(new TableModel.EnsureShiftInstanceRequest
        { ShiftTypeId = StM1, Date = D, StaffingRequired = 1 });

        Succeeded(result).Should().BeTrue();
        await ShouldBeStampedAsync(w, (await w.InstancesOfAsync(StM1)).Single(), DeskA1, 1);
    }

    [Fact]
    public async Task Ensure_OfATypeWhoseScopeHasNoDesk_CreatesNothing_EvenForAdminAccess()
    {
        using var w = Create();
        using var req = w.As(Admin);

        var result = await req.Table().OnPostEnsureShiftInstanceAsync(new TableModel.EnsureShiftInstanceRequest
        { ShiftTypeId = StM6, Date = D, StaffingRequired = 1 });

        Succeeded(result).Should().BeFalse("no desk lies inside Molecule 6; none may be defaulted (today: the caller's DeskA1)");
        (await w.InstancesOfAsync(StM6)).Should().BeEmpty();
    }

    [Fact]
    public async Task Create_ByAForeignMoleculeAdmin_Gets403_AndCreatesNothing()
    {
        using var w = Create();
        using var req = w.As(M1Admin);

        var result = await req.Table().OnPostCreateShiftInstanceAsync(new TableModel.CreateShiftInstanceRequest
        { ShiftTypeId = StM2, Date = D, StaffingRequired = 1 });

        StatusOf(result).Should().Be(403);
        (await w.InstancesOfAsync(StM2)).Should().BeEmpty();
    }

    // ---------------------------------------------------------------- FillRange

    [Fact]
    public async Task FillRange_FromAMisStampedSource_ByTheOwningMoleculeAdmin_IsAllowed_AndStampsTheNewInstanceByTheService()
    {
        using var w = Create();
        var (source, _) = w.AddInstance(StM2, D, DeskA1, Slots((EmpB2, DeskB2), (null, DeskA1)));
        using var req = w.As(M2Admin);

        var result = await req.Table().OnPostFillRangeAsync(new TableModel.FillRangeRequest
        { SourceInstanceId = source, TargetDates = new List<string> { Iso(D1) }, Mode = "staffing" });

        StatusOf(result).Should().NotBe(403, "the source's stamped desk must not lock the owning molecule out");
        Succeeded(result).Should().BeTrue();
        var created = (await w.InstancesOfAsync(StM2)).Single(i => i.WorkDate == D1);
        await ShouldBeStampedAsync(w, created, DeskB1, 2);
    }

    [Fact]
    public async Task FillRange_FromAMisStampedSource_ByTheForeignMoleculeAdmin_Gets403_AndCreatesNothing()
    {
        using var w = Create();
        var (source, _) = w.AddInstance(StM2, D, DeskA1, Slots((EmpB2, DeskB2)));
        using var req = w.As(M1Admin);

        var result = await req.Table().OnPostFillRangeAsync(new TableModel.FillRangeRequest
        { SourceInstanceId = source, TargetDates = new List<string> { Iso(D1), Iso(D2) }, Mode = "exact" });

        StatusOf(result).Should().Be(403, "the stamped desk (the caller's own DeskA1) must not authorize a Molecule-2 shift");
        (await w.InstancesOfAsync(StM2)).Should().ContainSingle("only the source exists — the mis-stamp did not spread");
    }

    [Fact]
    public async Task FillRange_Exact_ByAnAreaAdminWhoseDeskIsOutsideTheMolecule_StampsByTheService_NotCopiedFromTheSource()
    {
        using var w = Create();
        var (source, _) = w.AddInstance(StM2, D, DeskB1, Slots((EmpB2, DeskB1)));
        using var req = w.As(AreaAdmin);

        var result = await req.Table().OnPostFillRangeAsync(new TableModel.FillRangeRequest
        { SourceInstanceId = source, TargetDates = new List<string> { Iso(D1) }, Mode = "exact" });

        Succeeded(result).Should().BeTrue();
        var created = (await w.InstancesOfAsync(StM2)).Single(i => i.WorkDate == D1);
        created.CompanyId.Should().Be(DeskB2, "the copied assignee's home desk inside Molecule 2 — the actor's DeskA1 is outside it");
        var slots = await w.SlotsOfAsync(created.Id);
        slots.Should().ContainSingle().Which.UserId.Should().Be(EmpB2);
        slots.Should().OnlyContain(s => s.CompanyId == DeskB2);
    }

    [Fact]
    public async Task FillRange_IntoAnExistingInstance_StampsTheNewSlotsWithThatInstancesDesk()
    {
        using var w = Create();
        var (source, _) = w.AddInstance(StM2, D, DeskB1, Slots((EmpB2, DeskB1)));
        var (existing, _) = w.AddInstance(StM2, D1, DeskB2, Slots((null, DeskB2)));
        using var req = w.As(M2Admin);

        var result = await req.Table().OnPostFillRangeAsync(new TableModel.FillRangeRequest
        { SourceInstanceId = source, TargetDates = new List<string> { Iso(D1) }, Mode = "exact" });

        Succeeded(result).Should().BeTrue();
        (await w.InstancesOfAsync(StM2)).Should().HaveCount(2, "the existing instance is reused");
        var slots = await w.SlotsOfAsync(existing);
        slots.Should().ContainSingle().Which.UserId.Should().Be(EmpB2);
        slots.Should().OnlyContain(s => s.CompanyId == DeskB2, "a slot belongs to its own instance's desk, never the source's");
    }
}
