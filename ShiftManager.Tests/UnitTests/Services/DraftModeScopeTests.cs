using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using Xunit;
using static ShiftManager.Tests.Helpers.ShiftAssignScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// P0-09 (DEF-AES) — Draft Mode, the owner's approved exception to "never change the draft commit": entering a draft
/// needs a viewable molecule AND the right to assign on that (molecule, job type) board; staging refuses shift types
/// the draft board does not render and cells the caller cannot assign; the commit re-authorizes every cell by the
/// shift type's own scope (a cross-molecule cell is reported Unauthorized and creates NO instance) and stamps new
/// instances inside the type's scope. Real SQLite + real DraftLifecycle / DraftModeService / GrantService.
/// </summary>
public sealed class DraftModeScopeTests
{
    private static readonly DateOnly D = ShiftAssignScopeWorld.D;
    private static readonly DateOnly WeekStart = D.AddDays(-(int)D.DayOfWeek);
    private static readonly DateOnly WeekEnd = WeekStart.AddDays(6);

    private static TableModel.EnterDraftRequest Enter(int moleculeId, int? jobTypeId = Alhut)
        => new() { MoleculeId = moleculeId, JobTypeId = jobTypeId, WeekStart = WeekStart, WeekEnd = WeekEnd };

    // ---------------------------------------------------------------- EnterDraft

    [Fact]
    public async Task EnterDraft_OnAForeignMolecule_Returns403_AndOpensNoSession()
    {
        using var w = Create();
        using var req = w.As(M1Admin);

        var result = await req.Table().OnPostEnterDraftAsync(Enter(Molecule2));

        StatusOf(result).Should().Be(403);
        (await w.Db.DraftSessions.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task EnterDraft_OnAViewableMoleculeWithoutTheRightToAssignThere_Returns403()
    {
        using var w = Create();
        using var req = w.As(AreaViewerM1Assigner); // views all of Area 1, assigns only in Molecule 1

        var result = await req.Table().OnPostEnterDraftAsync(Enter(Molecule2));

        StatusOf(result).Should().Be(403);
        (await w.Db.DraftSessions.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task EnterDraft_WithoutAnyAssignGrant_OnTheOwnMolecule_Returns403()
    {
        using var w = Create();
        using var req = w.As(NoGrant);

        var result = await req.Table().OnPostEnterDraftAsync(Enter(Molecule1));

        StatusOf(result).Should().Be(403);
        (await w.Db.DraftSessions.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(M1Admin, Molecule1)]
    [InlineData(AreaAdmin, Molecule2)]   // area grant, sibling molecule viewable through ViewShifts at Area 1
    [InlineData(DeptLead, Molecule1)]    // RD-11 desk-scoped grant on its own molecule's board
    public async Task EnterDraft_WhereTheCallerMayAssign_OpensTheSession(int actor, int moleculeId)
    {
        using var w = Create();
        using var req = w.As(actor);

        var result = await req.Table().OnPostEnterDraftAsync(Enter(moleculeId));

        Succeeded(result).Should().BeTrue();
        (await w.Db.DraftSessions.SingleAsync()).MoleculeId.Should().Be(moleculeId);
    }

    // ---------------------------------------------------------------- staging

    public static TheoryData<string> StagingHandlers => new() { "AssignEmployee", "DraftClear", "DraftAddTrainee", "DraftRemoveTrainee" };

    private static Task<IActionResult> StageAsync(TableModel t, string handler, int draftId, int shiftTypeId, int userId)
        => handler switch
        {
            "AssignEmployee" => t.OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest
            { ShiftTypeId = shiftTypeId, Date = D, UserId = userId, DraftSessionId = draftId }),
            "DraftClear" => t.OnPostDraftClearAsync(new TableModel.DraftClearRequest
            { DraftSessionId = draftId, ShiftTypeId = shiftTypeId, Date = D, UserId = userId }),
            "DraftAddTrainee" => t.OnPostDraftAddTraineeAsync(new TableModel.DraftAddTraineeRequest
            { DraftSessionId = draftId, ShiftTypeId = shiftTypeId, Date = D, PrimaryUserId = userId, TraineeUserId = EmpA2 }),
            "DraftRemoveTrainee" => t.OnPostDraftRemoveTraineeAsync(new TableModel.DraftRemoveTraineeRequest
            { DraftSessionId = draftId, ShiftTypeId = shiftTypeId, Date = D, PrimaryUserId = userId }),
            _ => throw new ArgumentOutOfRangeException(nameof(handler), handler, null)
        };

    [Theory]
    [MemberData(nameof(StagingHandlers))]
    public async Task Staging_AForeignMoleculesShiftType_IsRefused_AndStagesNothing(string handler)
    {
        using var w = Create();
        var draftId = await w.AddDraftAsync(M1Admin, Molecule1, Alhut);
        using var req = w.As(M1Admin);

        var result = await StageAsync(req.Table(), handler, draftId, StM2, EmpB2);

        Succeeded(result).Should().BeFalse($"{handler} must not stage a Molecule-2 shift into a Molecule-1 draft");
        StatusOf(result).Should().BeOneOf(403, 404);
        (await w.Db.DraftCells.CountAsync()).Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(StagingHandlers))]
    public async Task Staging_ByAUserWhoCannotAssignTheCell_IsRefused(string handler)
    {
        using var w = Create();
        // A draft that exists without the right to assign (e.g. entered before the fix): every cell is re-checked.
        var draftId = await w.AddDraftAsync(NoGrant, Molecule1, Alhut);
        using var req = w.As(NoGrant);

        var result = await StageAsync(req.Table(), handler, draftId, StM1, EmpA1);

        Succeeded(result).Should().BeFalse();
        StatusOf(result).Should().Be(403);
        (await w.Db.DraftCells.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Staging_AShiftTypeTheDraftBoardDoesNotRender_IsRefused_EvenForAnAuthorizedCaller()
    {
        using var w = Create();
        var draftId = await w.AddDraftAsync(AreaAdmin, Molecule1, Alhut); // AreaAdmin may assign StM2, but not on this board
        using var req = w.As(AreaAdmin);

        var result = await req.Table().OnPostDraftClearAsync(new TableModel.DraftClearRequest
        { DraftSessionId = draftId, ShiftTypeId = StM2, Date = D, UserId = EmpB2 });

        StatusOf(result).Should().Be(404, "a shift type outside the draft's (molecule, job type) board does not belong to the draft");
        (await w.Db.DraftCells.CountAsync()).Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(StagingHandlers))]
    public async Task Staging_OnTheOwnBoard_IsAllowed(string handler)
    {
        using var w = Create();
        var draftId = await w.AddDraftAsync(M1Admin, Molecule1, Alhut);
        using var req = w.As(M1Admin);

        var result = await StageAsync(req.Table(), handler, draftId, StM1, EmpA1);

        Succeeded(result).Should().BeTrue();
    }

    [Fact]
    public async Task Staging_AnAreaTypeRenderedOnTheBoard_ByASiblingMoleculeAssigner_IsAllowed()
    {
        using var w = Create();
        var draftId = await w.AddDraftAsync(M2Admin, Molecule2, Alhut);
        using var req = w.As(M2Admin);

        var result = await StageAsync(req.Table(), "AssignEmployee", draftId, StAreaWithMol, EmpB2);

        Succeeded(result).Should().BeTrue("the Area-1 type renders on every molecule of Area 1 (RD-03)");
    }

    // ---------------------------------------------------------------- commit

    private static async Task<JsonElement> CommitAsync(RequestScope req, int draftId)
    {
        var result = await req.Table().OnPostCommitDraftAsync(new TableModel.DraftActionRequest { DraftSessionId = draftId });
        return BodyOf(result);
    }

    private static int[] RowIds(JsonElement body, string property)
        => body.GetProperty(property).EnumerateArray().Select(e => e.GetProperty("rowId").GetInt32()).ToArray();

    [Fact]
    public async Task Commit_OfACrossMoleculeCell_IsReportedUnauthorized_AndCreatesNoInstance()
    {
        using var w = Create();
        // A Molecule-1 draft holding a Molecule-2 cell — e.g. staged before the fix and committed after it.
        var draftId = await w.AddDraftAsync(M1Admin, Molecule1, Alhut);
        await w.AddStagedCellAsync(draftId, StM2, D, EmpB2);
        using var req = w.As(M1Admin);

        var body = await CommitAsync(req, draftId);

        RowIds(body, "unauthorized").Should().Equal(StM2);
        RowIds(body, "applied").Should().BeEmpty();
        (await w.InstancesOfAsync(StM2)).Should().BeEmpty("an unauthorized cell must not create a live instance");
    }

    [Fact]
    public async Task Commit_ByAnAreaAdminOutsideTheMolecule_StampsTheNewInstanceOnTheAssigneesDesk()
    {
        using var w = Create();
        var draftId = await w.AddDraftAsync(AreaAdmin, Molecule2, Alhut); // AreaAdmin's desk DeskA1 is in Molecule 1
        await w.AddStagedCellAsync(draftId, StM2, D, EmpB2);
        using var req = w.As(AreaAdmin);

        var body = await CommitAsync(req, draftId);

        RowIds(body, "applied").Should().Equal(StM2);
        (await w.InstancesOfAsync(StM2)).Should().ContainSingle()
            .Which.CompanyId.Should().Be(DeskB2, "reconcile stamps inside Molecule 2, never the committer's outside desk");
    }

    [Fact]
    public async Task Commit_ByAnAreaAdminOutsideTheMolecule_NoAssigneeInside_StampsTheFallbackDesk()
    {
        using var w = Create();
        var draftId = await w.AddDraftAsync(AreaAdmin, Molecule2, Alhut);
        await w.AddStagedCellAsync(draftId, StM2, D, EmpC);
        using var req = w.As(AreaAdmin);

        var body = await CommitAsync(req, draftId);

        RowIds(body, "applied").Should().Equal(StM2);
        (await w.InstancesOfAsync(StM2)).Should().ContainSingle().Which.CompanyId.Should().Be(DeskB1);
    }

    [Fact]
    public async Task Commit_ByASwitchedMember_StampsTheActiveDesk()
    {
        using var w = Create();
        var draftId = await w.AddDraftAsync(MultiDesk, Molecule1, Alhut);
        await w.AddStagedCellAsync(draftId, StM1, D, EmpA1);
        using var req = w.As(MultiDesk, switchedDesk: DeskA2);

        var body = await CommitAsync(req, draftId);

        RowIds(body, "applied").Should().Equal(StM1);
        (await w.InstancesOfAsync(StM1)).Should().ContainSingle().Which.CompanyId.Should().Be(DeskA2);
    }

    [Fact]
    public async Task Commit_ByTheOwningMoleculeAdmin_AppliesAndStampsTheirDesk()
    {
        using var w = Create();
        var draftId = await w.AddDraftAsync(M2Admin, Molecule2, Alhut);
        await w.AddStagedCellAsync(draftId, StM2, D, EmpB2);
        using var req = w.As(M2Admin);

        var body = await CommitAsync(req, draftId);

        RowIds(body, "applied").Should().Equal(StM2);
        RowIds(body, "unauthorized").Should().BeEmpty();
        (await w.InstancesOfAsync(StM2)).Should().ContainSingle().Which.CompanyId.Should().Be(DeskB1);
    }

    [Fact]
    public async Task Commit_ClearOfAMisStampedInstance_ByTheOwningMoleculeAdmin_Applies()
    {
        using var w = Create();
        var (_, slots) = w.AddInstance(StM2, D, DeskA1, Slots((EmpB2, DeskB2)));
        var draftId = await w.AddDraftAsync(M2Admin, Molecule2, Alhut);
        using (var stage = w.As(M2Admin))
        {
            Succeeded(await stage.Table().OnPostDraftClearAsync(new TableModel.DraftClearRequest
            { DraftSessionId = draftId, ShiftTypeId = StM2, Date = D, UserId = EmpB2 })).Should().BeTrue();
        }
        using var req = w.As(M2Admin);

        var body = await CommitAsync(req, draftId);

        RowIds(body, "applied").Should().Equal(StM2);
        (await w.SlotAsync(slots[0]))!.UserId.Should().BeNull("the owning molecule can clear a legacy mis-stamped slot through a draft");
    }
}
