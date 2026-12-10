using FluentAssertions;
using ShiftManager.Models.Support;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// P0-07 (DEF-ODX, always on): a duty may be created, changed or deleted only by someone allowed to edit on-call
/// FOR THE TARGET PERSON. Before the fix, any holder of AssignHakamDuties / AssignKatzinDuties / ManageOnDuty /
/// EditOnCallCalendar ANYWHERE could write any person's duty, across areas and Projects (BV-13d/e).
///
/// <para>The rule (one place, <c>IOnDutyService.CanManageDutyForUserAsync</c>): resolve the target's home desk
/// (<c>AppUser.CompanyId</c>, not a CompanyMembership row); true iff the actor holds AdminAccess, or one of the four
/// grants through <c>HasGrantWithScopeAsync(actor, grant, companyId: targetDesk, targetUserId: target)</c>, so the
/// hierarchy cascade covers company-, molecule- and area-scoped grants and a self-scoped grant covers only the
/// holder's own duties. No desk → false (never an all-null scope); a deleted target → AdminAccess only.</para>
///
/// <para>This file drives the rule through the two service writers every caller funnels into
/// (<c>CreateForActorAsync</c>, <c>CancelForActorAsync</c>: QuickAddOnDuty, DeleteOnDuty, Public/OnDuty and the draft
/// commit), using the API that already existed before P0-07. <c>OnDutyScopeTests.Rule.cs</c> covers the new
/// interface methods directly. Real SQLite + real GrantService (see <see cref="OnDutyScopeWorld"/>).</para>
/// </summary>
public sealed partial class OnDutyScopeTests : IDisposable
{
    private static readonly DateOnly D = new(2027, 1, 12);
    private readonly W _w = W.Create();

    public void Dispose() => _w.Dispose();

    private async Task<bool> CreateAsync(int actor, int target)
    {
        var (success, _, _, _, _) = await _w.NewOnDutyService().CreateForActorAsync(actor, target, D, OnDutyType.Hakam);
        return success;
    }

    private async Task<bool> CancelAsync(int actor, int onDutyId)
    {
        var (success, _) = await _w.NewOnDutyService().CancelForActorAsync(actor, onDutyId);
        return success;
    }

    // ---- area-scoped editor (EditOnCallCalendar @ Area 1) ------------------------------------------------------

    [Theory]
    [InlineData(W.UserA, true)]   // own desk, Area 1
    [InlineData(W.UserB, true)]   // another desk, same area: the area grant cascades over every desk in it
    [InlineData(W.UserC, false)]  // Area 2
    [InlineData(W.UserP2, false)] // Project 2
    public async Task AreaEditor_Create_IsScopedToTheTargetsArea(int target, bool allowed)
    {
        (await CreateAsync(W.AreaEditor, target)).Should().Be(allowed);
        (await _w.HasActiveDutyAsync(target, D)).Should().Be(allowed, "a refused create must not write a row");
    }

    [Theory]
    [InlineData(W.UserA, true)]
    [InlineData(W.UserB, true)]
    [InlineData(W.UserC, false)]
    [InlineData(W.UserP2, false)]
    public async Task AreaEditor_Cancel_IsScopedToTheTargetsArea(int target, bool allowed)
    {
        var id = await _w.AddLiveDutyAsync(target, D);

        (await CancelAsync(W.AreaEditor, id)).Should().Be(allowed);
        (await _w.IsActiveDutyAsync(id)).Should().Be(!allowed, "a refused cancel must leave the duty active");
    }

    // ---- desk-scoped Assigner (EditOnCallCalendar @ DeskA, SameAsRole) -----------------------------------------

    [Theory]
    [InlineData(W.UserA, true)]   // own desk: an Assigner keeps managing their desk's people
    [InlineData(W.UserB, false)]  // another desk in the same molecule and area
    [InlineData(W.UserC, false)]
    public async Task Assigner_CreateAndCancel_OnlyForTheirOwnDesk(int target, bool allowed)
    {
        (await CreateAsync(W.Assigner, target)).Should().Be(allowed);

        var id = await _w.AddLiveDutyAsync(target, D, OnDutyType.Lead);
        (await CancelAsync(W.Assigner, id)).Should().Be(allowed);
        (await _w.IsActiveDutyAsync(id)).Should().Be(!allowed);
    }

    // ---- molecule-scoped manager (ManageOnDuty @ Molecule 1) ---------------------------------------------------

    [Theory]
    [InlineData(W.UserA, true)]
    [InlineData(W.UserB, true)]   // DeskB is in Molecule 1
    [InlineData(W.UserC, false)]  // Molecule 2
    public async Task MoleculeManager_Create_IsScopedToTheMolecule(int target, bool allowed)
        => (await CreateAsync(W.MoleculeManager, target)).Should().Be(allowed);

    // ---- self-scoped grant (all-null EditOnCallCalendar) -------------------------------------------------------

    [Fact]
    public async Task SelfScopedHolder_MayWriteTheirOwnDuty_ButNoOneElses()
    {
        (await CreateAsync(W.SelfHolder, W.SelfHolder)).Should().BeTrue("a self-scoped grant covers the holder's own duties");
        (await CreateAsync(W.SelfHolder, W.UserA)).Should().BeFalse("a self-scoped grant never reaches another person");

        var other = await _w.AddLiveDutyAsync(W.UserA, D, OnDutyType.Lead);
        (await CancelAsync(W.SelfHolder, other)).Should().BeFalse();
        (await _w.IsActiveDutyAsync(other)).Should().BeTrue();
    }

    // ---- no grant / AdminAccess --------------------------------------------------------------------------------

    [Fact]
    public async Task Trainee_WithoutAnOnCallGrant_IsRefused()
    {
        (await CreateAsync(W.Trainee, W.UserA)).Should().BeFalse();
        (await CreateAsync(W.Trainee, W.Trainee)).Should().BeFalse();
        (await _w.CountDutiesAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(W.UserA)]
    [InlineData(W.UserC)]
    [InlineData(W.UserP2)] // unscoped AdminAccess: the accepted limitation DEF-PRJ (RD-04)
    public async Task AdminAccess_MayWriteAnyonesDuty(int target)
    {
        (await CreateAsync(W.Admin, target)).Should().BeTrue();

        var id = await _w.AddLiveDutyAsync(target, D, OnDutyType.Lead);
        (await CancelAsync(W.Admin, id)).Should().BeTrue();
    }

    // ---- cross-Project leak (BV-13d/e) -------------------------------------------------------------------------

    [Fact]
    public async Task Project2Manager_CannotWriteAProject1UsersDuty_BV13d()
    {
        (await CreateAsync(W.Project2Manager, W.UserA)).Should().BeFalse();
        (await CreateAsync(W.Project2Manager, W.UserP2)).Should().BeTrue("their own area is still theirs to manage");

        var p1Duty = await _w.AddLiveDutyAsync(W.UserA, D, OnDutyType.Lead);
        (await CancelAsync(W.Project2Manager, p1Duty)).Should().BeFalse();
        (await _w.IsActiveDutyAsync(p1Duty)).Should().BeTrue();
    }

    [Fact]
    public async Task Project1Manager_CannotCancelAProject2UsersDuty_BV13e()
    {
        var p2Duty = await _w.AddLiveDutyAsync(W.UserP2, D);

        (await CancelAsync(W.MoleculeManager, p2Duty)).Should().BeFalse();
        (await CancelAsync(W.AreaEditor, p2Duty)).Should().BeFalse();
        (await _w.IsActiveDutyAsync(p2Duty)).Should().BeTrue();
    }

    // ---- sad paths: no desk, deleted target, multi-desk member -------------------------------------------------

    [Fact]
    public async Task TargetWithoutADesk_IsRefused_EvenForAProjectWideEditor()
    {
        (await CreateAsync(W.AreaEditor, W.Deskless)).Should().BeFalse();
        (await CreateAsync(W.ProjectEditor, W.Deskless)).Should().BeFalse("no desk means no scope to check, never an all-null scope");
        (await _w.HasActiveDutyAsync(W.Deskless, D)).Should().BeFalse();
    }

    [Fact]
    public async Task DutyOfADeletedUser_CanBeCanceledOnlyWithAdminAccess()
    {
        var orphan = await _w.AddLiveDutyAsync(W.DeletedUser, D);

        (await CancelAsync(W.AreaEditor, orphan)).Should().BeFalse();
        (await CancelAsync(W.ProjectEditor, orphan)).Should().BeFalse();
        (await _w.IsActiveDutyAsync(orphan)).Should().BeTrue();

        (await CancelAsync(W.Admin, orphan)).Should().BeTrue();
    }

    [Fact]
    public async Task MultiDeskMember_IsJudgedByTheirHomeDesk_NotAMembership()
    {
        // MultiDesk's home desk is DeskC (Area 2); a CompanyMembership row also puts them in DeskA (Area 1).
        (await CreateAsync(W.AreaEditor, W.MultiDesk)).Should().BeFalse("the home desk decides, and it is in Area 2");
        (await CreateAsync(W.Assigner, W.MultiDesk)).Should().BeFalse("a membership in DeskA does not make DeskA's Assigner their manager");
        (await CreateAsync(W.OtherAreaDirector, W.MultiDesk)).Should().BeTrue("Area 2's editor manages them");
    }
}
