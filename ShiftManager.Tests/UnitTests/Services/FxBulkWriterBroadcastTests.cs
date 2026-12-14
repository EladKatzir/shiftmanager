using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-2 round 2: the writers that change many rows at once (the vacation-to-HOME materialiser, the HOME rotation generation,
/// the program generation, the purge) announce ONE coalesced event per affected calendar group after the bulk commit - never
/// one per row - and never to <c>Clients.All</c> (the dead <c>ShiftsUpdated</c> event it replaces had no listener).
/// </summary>
public sealed class FxBulkWriterBroadcastTests : IDisposable
{
    private static readonly DateOnly Future = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);

    private readonly FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    // ---- HOME materialiser (vacation / after -> HOME rows) -----------------------------------------------------

    private HomeMaterialiserService Materialiser()
        => new(_kit.Db, NullLogger<HomeMaterialiserService>.Instance, new HomeTypeService(_kit.Db, NullLogger<HomeTypeService>.Instance), _kit.Shifts);

    private async Task<int> AddApprovedAfterAsync()
    {
        var request = new TimeOffRequest
        {
            CompanyId = W.DeskA, UserId = W.UserA, StartDate = Future, EndDate = Future, Type = TimeOffType.After, Status = RequestStatus.Approved
        };
        _kit.Db.TimeOffRequests.Add(request);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return request.Id;
    }

    [Fact]
    public async Task Materialiser_AnnouncesThePersonsRow_OncePerGroup_AfterItsOwnCommit()
    {
        var id = await AddApprovedAfterAsync();

        await Materialiser().SyncMaterialisedHomeRowsAsync(id);

        _kit.Hub.Assignment.Should().NotBeEmpty("the HOME rows (two instances) changed the person's row");
        _kit.Hub.Assignment.Select(a => a.Group).Should().OnlyHaveUniqueItems("one coalesced event per group, not one per HOME row");
        _kit.Hub.Assignment.Select(a => a.Group).Should().Contain("shifts-1-0");
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction && a.Event.UserId == W.UserA);
    }

    [Fact]
    public async Task Materialiser_InsideACallersTransaction_DoesNotAnnounce_TheCallerDoes()
    {
        var id = await AddApprovedAfterAsync();

        await using (var outer = await _kit.Db.Database.BeginTransactionAsync())
        {
            await Materialiser().SyncMaterialisedHomeRowsAsync(id);
            _kit.Hub.Attempts.Should().Be(0, "the caller's transaction is still open");
            await outer.CommitAsync();
        }
    }

    [Fact]
    public async Task Materialiser_ARequestThatChangesNothing_AnnouncesNothing()
    {
        var request = new TimeOffRequest
        {
            CompanyId = W.DeskA, UserId = W.UserA, StartDate = Future, EndDate = Future, Type = TimeOffType.After, Status = RequestStatus.Pending
        };
        _kit.Db.TimeOffRequests.Add(request);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();

        await Materialiser().SyncMaterialisedHomeRowsAsync(request.Id);   // pending: no HOME rows desired, none exist

        _kit.Hub.Attempts.Should().Be(0);
    }
}
