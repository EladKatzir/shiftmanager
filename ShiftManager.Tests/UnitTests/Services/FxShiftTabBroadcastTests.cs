using FluentAssertions;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-2 round 2: the calendar tabs admin (create, rename, delete, re-choose desks, re-choose shift types) announces
/// <c>TabsChanged</c> to the ONE Shifts calendar the tab belongs to - <c>shifts-{molecule}-{jobType ?? 0}</c> - after the commit,
/// and nothing for a refused or unknown change. The Shifts page answers with a guarded reload (tests/js/tabs-changed.test.js).
/// </summary>
public sealed class FxShiftTabBroadcastTests : IDisposable
{
    private static readonly int[] Ids1 = { 1 };

    private readonly FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private ShiftTabService Tabs() => new(_kit.Db, _kit.Shifts);

    private async Task<int> CreateTabAsync(int moleculeId = 1, int? jobTypeId = 5, string name = "Alpha")
    {
        var tab = await new ShiftTabService(_kit.Db).CreateAsync(moleculeId, jobTypeId, name, name + "-he");   // no broadcaster: seeding only
        return tab!.Id;
    }

    [Fact]
    public async Task Create_AnnouncesOnce_ToTheTabsOwnCalendar_AfterTheCommit()
    {
        var tab = await Tabs().CreateAsync(1, 5, "Alpha", "Alpha-he");

        tab.Should().NotBeNull();
        var sent = _kit.Hub.Tabs.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.Should().Be(new ShiftManager.Hubs.CalendarTabsChangedEvent(1, 5, tab!.Id, ShiftChange.Created));
        sent.InTransaction.Should().BeFalse();
        _kit.Hub.Total.Should().Be(1, "a tab change sends no other kind of event");
    }

    [Fact]
    public async Task EveryWriter_StaysSilentInsideAnOpenTransaction_AndTheCallerAnnouncesAfterItsCommit()
    {
        await using (var tx = await _kit.Db.Database.BeginTransactionAsync())
        {
            var tab = await Tabs().CreateAsync(1, 5, "Alpha", "Alpha-he");
            (await Tabs().RenameAsync(tab!.Id, "Beta", "Beta-he", null, true)).Should().BeTrue();
            (await Tabs().SetCompaniesForTabAsync(tab.Id, new[] { W.DeskA })).Should().BeTrue();
            (await Tabs().SetShiftTypesForTabAsync(tab.Id, Array.Empty<int>())).Should().BeTrue();
            _kit.Hub.Attempts.Should().Be(0, "inside the transaction nothing is sent: it can still roll back");

            await tx.CommitAsync();
            await Tabs().AnnounceTabChangedAsync(tab.Id, ShiftChange.Created);
        }

        var sent = _kit.Hub.Tabs.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.ChangeType.Should().Be(ShiftChange.Created);
        sent.InTransaction.Should().BeFalse();
    }

    [Fact]
    public async Task AnnounceTabChanged_ForATabThatIsGone_SendsNothing()
    {
        await Tabs().AnnounceTabChangedAsync(98765, ShiftChange.Updated);

        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Create_OnTheTechCalendar_GoesToTheJobTypeLessGroup()
    {
        await Tabs().CreateAsync(1, null, "Alpha", "Alpha-he");

        _kit.Hub.Tabs.Should().ContainSingle().Which.Group.Should().Be("shifts-1-0");
    }

    [Fact]
    public async Task Rename_Announces_TheUpdate_ToTheTabsOwnCalendar()
    {
        var id = await CreateTabAsync();

        (await Tabs().RenameAsync(id, "Beta", "Beta-he", null, true)).Should().BeTrue();

        var sent = _kit.Hub.Tabs.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.TabId.Should().Be(id);
        sent.Event.ChangeType.Should().Be(ShiftChange.Updated);
    }

    [Fact]
    public async Task Delete_Announces_TheDeletion_WithTheOldTabId()
    {
        var id = await CreateTabAsync();

        (await Tabs().DeleteAsync(id)).Should().BeTrue();

        var sent = _kit.Hub.Tabs.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.Should().Be(new ShiftManager.Hubs.CalendarTabsChangedEvent(1, 5, id, ShiftChange.Deleted));
    }

    [Fact]
    public async Task SetCompanies_Announces_ToTheTabsOwnCalendar()
    {
        var id = await CreateTabAsync();

        (await Tabs().SetCompaniesForTabAsync(id, new[] { W.DeskA })).Should().BeTrue();

        var sent = _kit.Hub.Tabs.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.ChangeType.Should().Be(ShiftChange.Updated);
    }

    [Fact]
    public async Task SetShiftTypes_Announces_ToTheTabsOwnCalendar()
    {
        var id = await CreateTabAsync();
        var shiftType = await _kit.AddShiftTypeAsync(1, 5);

        (await Tabs().SetShiftTypesForTabAsync(id, new[] { shiftType })).Should().BeTrue();

        _kit.Hub.Tabs.Should().ContainSingle().Which.Group.Should().Be("shifts-1-5");
    }

    [Fact]
    public async Task ARefusedOrUnknownChange_AnnouncesNothing()
    {
        var id = await CreateTabAsync();
        var service = Tabs();

        (await service.CreateAsync(1, 5, "", "")).Should().BeNull();                                  // blank names
        (await service.CreateAsync(1, 5, "Alpha", "Other-he")).Should().BeNull();                     // duplicate name
        (await service.RenameAsync(9999, "X", "X-he", null, true)).Should().BeFalse();                // unknown tab
        (await service.DeleteAsync(9999)).Should().BeFalse();                                         // unknown tab
        (await service.SetCompaniesForTabAsync(9999, new[] { W.DeskA })).Should().BeFalse();
        (await service.SetCompaniesForTabAsync(id, new[] { W.DeskC })).Should().BeFalse();            // a desk of another molecule
        (await service.SetShiftTypesForTabAsync(9999, Ids1)).Should().BeFalse();

        _kit.Hub.Total.Should().Be(0);
    }

    [Fact]
    public async Task ADeadHub_DoesNotTurnTheStoredChangeIntoAnError()
    {
        _kit.Hub.Fail = true;

        var tab = await Tabs().CreateAsync(1, 5, "Alpha", "Alpha-he");

        tab.Should().NotBeNull("the tab is stored; only the announcement failed");
        _kit.Hub.Attempts.Should().Be(1);
    }

    [Fact]
    public async Task SetLastTab_IsAPersonalPreference_AndAnnouncesNothing()
    {
        var id = await CreateTabAsync();

        await Tabs().SetLastTabAsync(W.UserA, 1, 5, id);

        _kit.Hub.Total.Should().Be(0);
    }
}
