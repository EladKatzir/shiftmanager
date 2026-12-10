using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// P0-07 (DEF-ODX), inventory item 6: the duty rotation writes <see cref="OnDuty"/> rows behind only the page policy
/// <c>Grant:ManageOnDuty</c>, so a rotation could assign anyone it queued. <c>AssignNextAsync</c> (and
/// <c>GenerateAssignmentsAsync</c>, which loops it) now applies the per-target rule to each queued user for the
/// acting user: an out-of-scope user is skipped and reported in the rotation log with the reason <c>SCOPE</c>,
/// exactly like the existing INACTIVE / VACATION / CONFLICT / RANK skips, and the queue moves on. Scheduling rules
/// (vacation, conflict, rank) are untouched. Real SQLite + real OnDutyService + GrantService (<see cref="OnDutyScopeWorld"/>).
/// </summary>
public sealed class DutyRotationScopeTests : IDisposable
{
    private static readonly DateOnly D = new(2027, 1, 12);
    private readonly W _w = W.Create();

    public void Dispose() => _w.Dispose();

    private DutyRotationService Service()
    {
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(W.DeskA);
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabledAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(false);
        return new DutyRotationService(_w.Db, tenant.Object, NullLogger<DutyRotationService>.Instance, flags.Object,
            _w.NewOnDutyService());
    }

    private async Task<int> RotationAsync(params int[] queue)
    {
        var rotation = new DutyRotation
        {
            CompanyId = W.DeskA, DutyType = OnDutyType.Hakam, Frequency = RotationFrequency.Daily,
            Name = "p007", IncludeWeekends = true, CreatedBy = W.Admin
        };
        _w.Db.DutyRotations.Add(rotation);
        await _w.Db.SaveChangesAsync();
        for (var i = 0; i < queue.Length; i++)
            _w.Db.DutyRotationEntries.Add(new DutyRotationEntry { DutyRotationId = rotation.Id, UserId = queue[i], Position = i });
        await _w.Db.SaveChangesAsync();
        _w.Db.ChangeTracker.Clear();
        return rotation.Id;
    }

    private Task<List<DutyRotationLog>> LogsAsync(int rotationId) =>
        _w.Db.DutyRotationLogs.AsNoTracking().Where(l => l.DutyRotationId == rotationId).OrderBy(l => l.Id).ToListAsync();

    private Task<List<int>> AssignedUsersAsync() =>
        _w.Db.OnDuties.AsNoTracking().Where(o => o.CanceledAt == null).Select(o => o.UserId).ToListAsync();

    [Fact]
    public async Task AssignNext_SkipsAndReportsOutOfScopeUsers_ThenAssignsTheFirstInScopeOne()
    {
        var rotationId = await RotationAsync(W.UserC, W.UserP2, W.UserA);

        var (success, _, onDuty) = await Service().AssignNextAsync(rotationId, D, assignedBy: W.AreaEditor);

        success.Should().BeTrue();
        onDuty!.UserId.Should().Be(W.UserA);
        (await AssignedUsersAsync()).Should().BeEquivalentTo(new[] { W.UserA });

        var logs = await LogsAsync(rotationId);
        logs.Where(l => l.SkipReason == "SCOPE").Select(l => l.SkippedUserId)
            .Should().BeEquivalentTo(new int?[] { W.UserC, W.UserP2 }, "every skipped out-of-scope user is reported");
        logs.Should().ContainSingle(l => l.AssignedUserId == W.UserA && l.OnDutyId == onDuty.Id);
    }

    [Fact]
    public async Task AssignNext_WhenEveryQueuedUserIsOutOfScope_WritesNothing()
    {
        var rotationId = await RotationAsync(W.UserC, W.UserP2, W.Deskless);

        var (success, _, onDuty) = await Service().AssignNextAsync(rotationId, D, assignedBy: W.AreaEditor);

        success.Should().BeFalse();
        onDuty.Should().BeNull();
        (await AssignedUsersAsync()).Should().BeEmpty();
        (await LogsAsync(rotationId)).Should().HaveCount(3).And.OnlyContain(l => l.SkipReason == "SCOPE");
    }

    [Fact]
    public async Task GenerateAssignments_AssignsOnlyInScopeUsers_ForADeskScopedRunner()
    {
        // The Assigner's grant covers DeskA only: UserB (DeskB, same area) is out of their scope.
        var rotationId = await RotationAsync(W.UserA, W.UserB, W.Assigner);

        var count = await Service().GenerateAssignmentsAsync(rotationId, D, D.AddDays(3), generatedBy: W.Assigner);

        count.Should().Be(4);
        (await AssignedUsersAsync()).Should().NotContain(W.UserB).And.OnlyContain(u => u == W.UserA || u == W.Assigner);
        (await LogsAsync(rotationId)).Where(l => l.SkipReason == "SCOPE").Should().NotBeEmpty()
            .And.OnlyContain(l => l.SkippedUserId == W.UserB);
    }

    [Fact]
    public async Task AssignNext_ForAnAdminAccessRunner_AssignsAnyone()
    {
        var rotationId = await RotationAsync(W.UserP2);

        var (success, _, onDuty) = await Service().AssignNextAsync(rotationId, D, assignedBy: W.Admin);

        success.Should().BeTrue();
        onDuty!.UserId.Should().Be(W.UserP2);
    }

    [Fact]
    public async Task AssignNext_KeepsTheExistingSkipsAheadOfTheScopeCheck()
    {
        // An inactive in-scope user is still reported INACTIVE (not SCOPE): the scope check only adds a reason.
        await _w.Db.Users.Where(u => u.Id == W.UserB).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
        var rotationId = await RotationAsync(W.UserB, W.UserA);

        var (success, _, onDuty) = await Service().AssignNextAsync(rotationId, D, assignedBy: W.AreaEditor);

        success.Should().BeTrue();
        onDuty!.UserId.Should().Be(W.UserA);
        (await LogsAsync(rotationId)).Should().ContainSingle(l => l.SkippedUserId == W.UserB && l.SkipReason == "INACTIVE");
    }
}
