using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-07 (R164, PD-4): <c>IDeskShiftVisibilityService</c> over real SQLite - hiding is stored for the CURRENT tenant desk only,
/// is idempotent, and reading returns the current desk's hidden shift types (one query), never another desk's.
/// </summary>
public sealed class DeskShiftVisibilityServiceTests : IDisposable
{
    private readonly K _kit = K.Create();

    public void Dispose() => _kit.Dispose();

    [Fact]
    public async Task Hide_StoresOneRow_ForTheCurrentDesk_StampedWithTheUserAndTheTime()
    {
        var before = DateTime.UtcNow.AddMinutes(-1);

        var changed = await _kit.VisibilityFor(K.DeskA).SetHiddenAsync(K.StMorningAlhut, hidden: true, K.EditorAll);

        changed.Should().BeTrue();
        var row = (await _kit.HiddenRowsAsync()).Should().ContainSingle().Subject;
        row.CompanyId.Should().Be(K.DeskA);
        row.ShiftTypeId.Should().Be(K.StMorningAlhut);
        row.HiddenByUserId.Should().Be(K.EditorAll);
        row.HiddenAt.Should().BeAfter(before).And.BeBefore(DateTime.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task Hide_IsStoredForTheViewedDesk_WhateverTheUsersHomeDesk()
    {
        // EditorAll's home desk is DeskA; a request that views DeskB (the desk switcher) hides for DeskB.
        await _kit.VisibilityFor(K.DeskB).SetHiddenAsync(K.StHome, hidden: true, K.EditorAll);

        (await _kit.HiddenRowsAsync()).Should().ContainSingle().Which.CompanyId.Should().Be(K.DeskB);
    }

    [Fact]
    public async Task Hide_Twice_IsIdempotent_OneRow_AndTheSecondCallReportsNoChange()
    {
        var service = _kit.VisibilityFor(K.DeskA);

        (await service.SetHiddenAsync(K.StHome, hidden: true, K.EditorAll)).Should().BeTrue();
        (await _kit.VisibilityFor(K.DeskA).SetHiddenAsync(K.StHome, hidden: true, K.EditorAlhut)).Should().BeFalse();

        var rows = await _kit.HiddenRowsAsync();
        rows.Should().ContainSingle();
        rows[0].HiddenByUserId.Should().Be(K.EditorAll, "the first stamp stays");
    }

    [Fact]
    public async Task Show_RemovesTheRow_AndShowingAVisibleTypeChangesNothing()
    {
        _kit.AddHidden(K.DeskA, K.StHome);

        (await _kit.VisibilityFor(K.DeskA).SetHiddenAsync(K.StHome, hidden: false, K.EditorAll)).Should().BeTrue();
        (await _kit.HiddenRowsAsync()).Should().BeEmpty();

        (await _kit.VisibilityFor(K.DeskA).SetHiddenAsync(K.StHome, hidden: false, K.EditorAll)).Should().BeFalse();
        (await _kit.HiddenRowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Show_NeverTouchesAnotherDesksRow()
    {
        _kit.AddHidden(K.DeskB, K.StHome);

        (await _kit.VisibilityFor(K.DeskA).SetHiddenAsync(K.StHome, hidden: false, K.EditorAll)).Should().BeFalse();

        (await _kit.HiddenRowsAsync()).Should().ContainSingle().Which.CompanyId.Should().Be(K.DeskB);
    }

    [Fact]
    public async Task Hide_OnOneDesk_LeavesTheOtherDeskVisible()
    {
        await _kit.VisibilityFor(K.DeskA).SetHiddenAsync(K.StHome, hidden: true, K.EditorAll);

        (await _kit.VisibilityFor(K.DeskA).GetHiddenShiftTypeIdsAsync()).Should().BeEquivalentTo(new[] { K.StHome });
        (await _kit.VisibilityFor(K.DeskB).GetHiddenShiftTypeIdsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Get_ReturnsTheCurrentDesksHiddenTypes_Only()
    {
        _kit.AddHidden(K.DeskA, K.StHome);
        _kit.AddHidden(K.DeskA, K.StHomeAm);
        _kit.AddHidden(K.DeskB, K.StOffline);

        (await _kit.VisibilityFor(K.DeskA).GetHiddenShiftTypeIdsAsync()).Should().BeEquivalentTo(new[] { K.StHome, K.StHomeAm });
        (await _kit.VisibilityFor(K.DeskB).GetHiddenShiftTypeIdsAsync()).Should().BeEquivalentTo(new[] { K.StOffline });
        (await _kit.VisibilityFor(K.DeskM2).GetHiddenShiftTypeIdsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Get_AfterAHideThroughTheSameContext_SeesIt_AndAfterAShowDoesNot()
    {
        var service = _kit.VisibilityFor(K.DeskA);

        await service.SetHiddenAsync(K.StOffline, hidden: true, K.EditorAll);
        (await service.GetHiddenShiftTypeIdsAsync()).Should().BeEquivalentTo(new[] { K.StOffline });

        await service.SetHiddenAsync(K.StOffline, hidden: false, K.EditorAll);
        (await service.GetHiddenShiftTypeIdsAsync()).Should().BeEmpty();
    }
}
