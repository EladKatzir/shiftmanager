using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// P0-07 (DEF-ODX), inventory item 4: On-Call Draft Mode honours the per-target rule at BOTH ends.
/// <list type="bullet">
/// <item>Staging (<c>StageDutyAssignAsync</c> / <c>StageDutyClearAsync</c>) refuses a person the draft's owner may
/// not manage: nothing is staged.</item>
/// <item>Commit re-authorizes every touched cell against the people that cell CHANGES (staged − live and
/// live − staged), at commit time: a grant removed after staging, or a cell staged before this fix that touches an
/// out-of-scope person, is reported Unauthorized and applies nothing. The rest of the GLOBAL baseline (an
/// out-of-area person already on the same (type, date)) is not a change, so it never makes a cell unauthorized
/// (Spec D §3 scope landmine).</item>
/// </list>
/// Real <see cref="DraftDutyService"/> + <see cref="DraftLifecycle"/> + <see cref="OnDutyService"/> +
/// <see cref="GrantService"/> over real SQLite (<see cref="OnDutyScopeWorld"/>).
/// </summary>
public sealed class DraftDutyScopeTests : IDisposable
{
    private static readonly DateOnly D = new(2027, 1, 12);
    private static readonly DateOnly D2 = new(2027, 1, 13);
    private const int Hakam = (int)OnDutyType.Hakam;
    private readonly W _w = W.Create();

    public void Dispose() => _w.Dispose();

    private (DraftDutyService Svc, DraftLifecycle Life) Build()
    {
        var svc = new DraftDutyService(_w.Db, _w.NewOnDutyService());
        return (svc, new DraftLifecycle(_w.Db, new IDraftReconciler[] { svc }));
    }

    private static DraftScope Scope(int areaId = W.Area1) =>
        new(DraftSurface.OnCall, MoleculeId: null, JobTypeId: null, AreaId: areaId, WeekStart: D, WeekEnd: D2);

    private Task<List<int>> LiveAsync(DateOnly date) =>
        _w.Db.OnDuties.AsNoTracking()
            .Where(o => o.Type == OnDutyType.Hakam && o.Date == date && o.CanceledAt == null)
            .Select(o => o.UserId).ToListAsync();

    /// <summary>A cell as a pre-P0-07 draft could have staged it (no staging check then).</summary>
    private async Task SeedCellAsync(int draftId, DateOnly date, int[] baseline, int[] staged)
    {
        _w.Db.DraftDutyCells.Add(new DraftDutyCell
        {
            DraftSessionId = draftId, DutyTypeValue = Hakam, WorkDate = date,
            BaselineUserIds = DraftCell.Encode(baseline.ToList()),
            StagedUserIds = DraftCell.Encode(staged.ToList())
        });
        await _w.Db.SaveChangesAsync();
        _w.Db.ChangeTracker.Clear();
    }

    // ---- staging -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.UserA, true)]
    [InlineData(W.UserB, true)]
    [InlineData(W.UserC, false)]   // Area 2
    [InlineData(W.UserP2, false)]  // Project 2
    public async Task StageAssign_RefusesAPersonTheOwnerMayNotManage(int target, bool allowed)
    {
        var (svc, life) = Build();
        var draft = await life.EnterAsync(W.AreaEditor, Scope());

        (await svc.StageDutyAssignAsync(draft.Id, Hakam, D, target)).Should().Be(allowed);

        var overlay = await svc.GetDutyOverlayAsync(draft.Id);
        if (allowed) overlay.Single().UserIds.Should().Contain(target);
        else overlay.Should().BeEmpty("a refused stage must not create a draft cell");
    }

    [Fact]
    public async Task StageClear_RefusesToUnstageSomeoneElsesDuty()
    {
        await _w.AddLiveDutyAsync(W.UserC, D); // Area 2, globally live on (Hakam, D)
        var (svc, life) = Build();
        var draft = await life.EnterAsync(W.AreaEditor, Scope());

        (await svc.StageDutyClearAsync(draft.Id, Hakam, D, W.UserC)).Should().BeFalse();

        (await svc.GetDutyOverlayAsync(draft.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task StageAssign_AnAssigner_MayStageOnlyTheirDesk()
    {
        var (svc, life) = Build();
        var draft = await life.EnterAsync(W.Assigner, Scope());

        (await svc.StageDutyAssignAsync(draft.Id, Hakam, D, W.UserA)).Should().BeTrue();
        (await svc.StageDutyAssignAsync(draft.Id, Hakam, D2, W.UserB)).Should().BeFalse("UserB is on another desk");
    }

    // ---- commit --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Commit_InScopeChange_Applies_AndKeepsAnOutOfScopeLiveUserInTheGlobalBaseline()
    {
        await _w.AddLiveDutyAsync(W.UserC, D); // Area 2 person already on the same global cell
        var (svc, life) = Build();
        var draft = await life.EnterAsync(W.AreaEditor, Scope());
        (await svc.StageDutyAssignAsync(draft.Id, Hakam, D, W.UserA)).Should().BeTrue();

        var result = await life.CommitAsync(draft.Id, W.AreaEditor);

        result.Applied.Should().ContainSingle();
        result.Unauthorized.Should().BeEmpty("only UserA changes; UserC is baseline, not a change");
        (await LiveAsync(D)).Should().BeEquivalentTo(new[] { W.UserC, W.UserA });
    }

    [Fact]
    public async Task Commit_ReAuthorizesPerCell_AGrantRemovedAfterStaging_IsUnauthorizedAndNotApplied()
    {
        var (svc, life) = Build();
        var draft = await life.EnterAsync(W.AreaEditor, Scope());
        (await svc.StageDutyAssignAsync(draft.Id, Hakam, D, W.UserA)).Should().BeTrue();

        await _w.RevokeAllGrantsAsync(W.AreaEditor);
        var result = await life.CommitAsync(draft.Id, W.AreaEditor);

        result.Committed.Should().BeTrue();
        result.Applied.Should().BeEmpty();
        result.Unauthorized.Should().ContainSingle().Which.RowId.Should().Be(Hakam);
        (await LiveAsync(D)).Should().BeEmpty();
    }

    [Fact]
    public async Task Commit_ACellThatAddsAnOutOfScopePerson_IsUnauthorized_WhileAnInScopeCellApplies()
    {
        var (_, life) = Build();
        var draft = await life.EnterAsync(W.AreaEditor, Scope());
        await SeedCellAsync(draft.Id, D, baseline: Array.Empty<int>(), staged: new[] { W.UserC });  // pre-fix stage
        await SeedCellAsync(draft.Id, D2, baseline: Array.Empty<int>(), staged: new[] { W.UserA });

        var result = await life.CommitAsync(draft.Id, W.AreaEditor);

        result.Unauthorized.Should().ContainSingle().Which.WorkDate.Should().Be(D);
        result.Applied.Should().ContainSingle().Which.WorkDate.Should().Be(D2);
        (await LiveAsync(D)).Should().BeEmpty("the out-of-scope addition is not written");
        (await LiveAsync(D2)).Should().BeEquivalentTo(new[] { W.UserA });
    }

    [Fact]
    public async Task Commit_ACellThatRemovesAnOutOfScopePerson_IsUnauthorized_AndTheDutyStays()
    {
        await _w.AddLiveDutyAsync(W.UserP2, D);
        var (_, life) = Build();
        var draft = await life.EnterAsync(W.AreaEditor, Scope());
        await SeedCellAsync(draft.Id, D, baseline: new[] { W.UserP2 }, staged: new[] { W.UserA }); // pre-fix clear + add

        var result = await life.CommitAsync(draft.Id, W.AreaEditor);

        result.Unauthorized.Should().ContainSingle();
        result.Applied.Should().BeEmpty("a cell is authorized whole or not at all");
        (await LiveAsync(D)).Should().BeEquivalentTo(new[] { W.UserP2 });
    }

    [Fact]
    public async Task Commit_ByAnActorWhoIsNotTheDraftsOwner_IsUnauthorized()
    {
        var (svc, life) = Build();
        var draft = await life.EnterAsync(W.AreaEditor, Scope());
        (await svc.StageDutyAssignAsync(draft.Id, Hakam, D, W.UserA)).Should().BeTrue();

        // MoleculeManager may manage UserA, but the staged cell belongs to another person's draft: the commit
        // re-authorization finds no draft of theirs to read the change from, so it fails closed.
        var result = await life.CommitAsync(draft.Id, W.MoleculeManager);

        result.Applied.Should().BeEmpty();
        result.Unauthorized.Should().ContainSingle();
        (await LiveAsync(D)).Should().BeEmpty();
    }
}
