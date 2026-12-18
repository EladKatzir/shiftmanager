using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.TabsEditorKit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// Plan 11, C1 gap 4: tabs can be moved earlier / later and hidden without deleting them. <c>MoveAsync</c> first normalises the
/// tabs of the SAME (molecule, job type) - inactive ones included - to 0..n-1 in strip order, then swaps with the neighbour; a
/// no-op (first earlier, last later) writes nothing and says nothing. <c>SetActiveAsync</c> hides / shows. A hidden tab leaves the
/// strip (the Shifts page asks <c>GetTabsForMoleculeAsync(..., false)</c>), so a person whose remembered tab is hidden, or a URL
/// naming it, lands on All; the remembered choice itself is kept and works again when the tab is shown. Real SQLite.
/// </summary>
public sealed class ShiftTabReorderHideTests : IAsyncLifetime
{
    private const int Person = 10;

    private K _kit = null!;

    public async Task InitializeAsync() => _kit = await K.CreateAsync();

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    private async Task<(int T0, int T1, int T2)> ThreeTabsAsync(bool middleHidden = false)
    {
        var t0 = await _kit.AddTabAsync(K.M1, K.J10, "Zero", 0);
        var t1 = await _kit.AddTabAsync(K.M1, K.J10, "One", 1, active: !middleHidden);
        var t2 = await _kit.AddTabAsync(K.M1, K.J10, "Two", 2);
        return (t0.Id, t1.Id, t2.Id);
    }

    private async Task<List<int>> OrderAsync(int molecule = K.M1, int? jobType = K.J10) =>
        (await _kit.TabsAsync(molecule, jobType)).Select(t => t.Id).ToList();

    private void NothingWasAnnounced() =>
        _kit.Hub.Verify(h => h.NotifyTabsAsync(It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<string>()), Times.Never);

    // ---- move ----

    [Fact]
    public async Task MovingTheFirstTabEarlier_IsANoOp()
    {
        var (t0, t1, t2) = await ThreeTabsAsync();

        (await _kit.Service().MoveAsync(t0, -1)).Should().BeFalse();

        (await OrderAsync()).Should().Equal(t0, t1, t2);
        (await _kit.TabsAsync(K.M1, K.J10)).Select(t => t.SortOrder).Should().Equal(0, 1, 2);
        NothingWasAnnounced();
    }

    [Fact]
    public async Task MovingTheLastTabLater_IsANoOp()
    {
        var (t0, t1, t2) = await ThreeTabsAsync();

        (await _kit.Service().MoveAsync(t2, +1)).Should().BeFalse();

        (await OrderAsync()).Should().Equal(t0, t1, t2);
        NothingWasAnnounced();
    }

    [Fact]
    public async Task AMove_SwapsWithTheNeighbour_AndThePersistedOrderFollows()
    {
        var (t0, t1, t2) = await ThreeTabsAsync();

        (await _kit.Service().MoveAsync(t0, +1)).Should().BeTrue();

        (await OrderAsync()).Should().Equal(t1, t0, t2);
        _kit.Hub.Verify(h => h.NotifyTabsAsync(K.M1, K.J10, t0, ShiftChange.Updated), Times.Once, "the open calendars refresh their strip once");
    }

    [Fact]
    public async Task AMove_NormalisesTheSortOrderTo0ThroughNMinus1()
    {
        var a = await _kit.AddTabAsync(K.M1, K.J10, "A", 5);
        var b = await _kit.AddTabAsync(K.M1, K.J10, "B", 9);
        var c = await _kit.AddTabAsync(K.M1, K.J10, "C", 20);

        (await _kit.Service().MoveAsync(c.Id, -1)).Should().BeTrue();

        var tabs = await _kit.TabsAsync(K.M1, K.J10);
        tabs.Select(t => t.Id).Should().Equal(a.Id, c.Id, b.Id);
        tabs.Select(t => t.SortOrder).Should().Equal(0, 1, 2);
    }

    [Fact]
    public async Task AHiddenTab_KeepsItsSlot_WhenAnotherTabMovesAcrossIt()
    {
        var (t0, t1, t2) = await ThreeTabsAsync(middleHidden: true);

        (await _kit.Service().MoveAsync(t0, +1)).Should().BeTrue();

        var tabs = await _kit.TabsAsync(K.M1, K.J10);
        tabs.Select(t => t.Id).Should().Equal(t1, t0, t2);
        tabs.Select(t => t.SortOrder).Should().Equal(0, 1, 2);
        tabs.Single(t => t.Id == t1).IsActive.Should().BeFalse("moving never changes visibility");
    }

    [Fact]
    public async Task TiedSortOrderValues_AreNormalisedFirst_SoTheMoveStillSwaps()
    {
        var a = await _kit.AddTabAsync(K.M1, K.J10, "A", 0);
        var b = await _kit.AddTabAsync(K.M1, K.J10, "B", 0);
        var c = await _kit.AddTabAsync(K.M1, K.J10, "C", 0);
        (await OrderAsync()).Should().Equal(a.Id, b.Id, c.Id); // the strip breaks the tie by name

        (await _kit.Service().MoveAsync(a.Id, +1)).Should().BeTrue();

        var tabs = await _kit.TabsAsync(K.M1, K.J10);
        tabs.Select(t => t.Id).Should().Equal(b.Id, a.Id, c.Id);
        tabs.Select(t => t.SortOrder).Should().Equal(0, 1, 2);
    }

    [Fact]
    public async Task AMove_NeverTouchesAnotherJobTypesOrder()
    {
        var a10 = await _kit.AddTabAsync(K.M1, K.J10, "A", 0);
        var b10 = await _kit.AddTabAsync(K.M1, K.J10, "B", 1);
        var a11 = await _kit.AddTabAsync(K.M1, K.J11, "A", 7);
        var b11 = await _kit.AddTabAsync(K.M1, K.J11, "B", 8);

        (await _kit.Service().MoveAsync(a10.Id, +1)).Should().BeTrue();

        (await OrderAsync(K.M1, K.J10)).Should().Equal(b10.Id, a10.Id);
        var other = await _kit.TabsAsync(K.M1, K.J11);
        other.Select(t => t.Id).Should().Equal(a11.Id, b11.Id);
        other.Select(t => t.SortOrder).Should().Equal(7, 8);
    }

    [Fact]
    public async Task TechTabs_MoveAmongThemselves()
    {
        var a = await _kit.AddTabAsync(K.MTech, null, "A", 0);
        var b = await _kit.AddTabAsync(K.MTech, null, "B", 1);
        var onM1 = await _kit.AddTabAsync(K.M1, K.J10, "A", 0);

        (await _kit.Service().MoveAsync(b.Id, -1)).Should().BeTrue();

        (await OrderAsync(K.MTech, null)).Should().Equal(b.Id, a.Id);
        (await _kit.TabsAsync(K.M1, K.J10)).Select(t => (t.Id, t.SortOrder)).Should().Equal((onM1.Id, 0));
    }

    // ---- hide / show ----

    [Fact]
    public async Task AHiddenTab_IsNotOnTheStrip_ButStillOnTheAdminList()
    {
        var (t0, t1, t2) = await ThreeTabsAsync();

        (await _kit.Service().SetActiveAsync(t1, false)).Should().BeTrue();

        var strip = await _kit.Service().GetTabsForMoleculeAsync(K.M1, K.J10, includeInactive: false);
        strip.Select(t => t.Id).Should().Equal(t0, t2);
        (await OrderAsync()).Should().Equal(t0, t1, t2);
    }

    [Fact]
    public async Task ARememberedHiddenTab_ShowsAll_ButTheChoiceIsKept()
    {
        var (_, _, t2) = await ThreeTabsAsync();
        var service = _kit.Service();
        await service.SetLastTabAsync(Person, K.M1, K.J10, t2);

        await service.SetActiveAsync(t2, false);
        _kit.Db.ChangeTracker.Clear();
        var strip = await service.GetTabsForMoleculeAsync(K.M1, K.J10);
        var remembered = await service.GetLastTabAsync(Person, K.M1, K.J10);

        remembered.Should().Be(t2, "hiding keeps the remembered choice");
        ShiftsModel.ResolveActiveTab(strip, tabParamPresent: false, requestedTab: null, rememberedTab: remembered)
            .Should().BeNull("the remembered tab is not on the strip: All");
    }

    [Fact]
    public async Task AShownTab_IsRestoredToThePersonWhoHadIt()
    {
        var (_, _, t2) = await ThreeTabsAsync();
        var service = _kit.Service();
        await service.SetLastTabAsync(Person, K.M1, K.J10, t2);
        await service.SetActiveAsync(t2, false);

        await service.SetActiveAsync(t2, true);
        _kit.Db.ChangeTracker.Clear();
        var shown = await service.GetTabsForMoleculeAsync(K.M1, K.J10);
        var remembered = await service.GetLastTabAsync(Person, K.M1, K.J10);

        ShiftsModel.ResolveActiveTab(shown, tabParamPresent: false, requestedTab: null, rememberedTab: remembered)
            .Should().Be(t2, "shown again, the person is back on their tab");
    }

    [Fact]
    public async Task ATabIdInTheUrl_OfAHiddenTab_ShowsAll()
    {
        var (_, t1, _) = await ThreeTabsAsync();
        await _kit.Service().SetActiveAsync(t1, false);
        var strip = await _kit.Service().GetTabsForMoleculeAsync(K.M1, K.J10);

        ShiftsModel.ResolveActiveTab(strip, tabParamPresent: true, requestedTab: t1, rememberedTab: null).Should().BeNull();
    }

    [Fact]
    public async Task ACellNoteSave_OnAHiddenTab_IsRefused_ByTheExistingReadOnlyRule()
    {
        using var world = W.Create();
        await using var db = world.ContextFor(W.Desk7);
        var anchor = new CellAnchor(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo), AnnotationAnchorKind.DateHeader, W.D, 0);
        (await W.Validator(db).ValidateAsync(anchor)).Ok.Should().BeTrue("Geo is active: the note may be written");

        (await new ShiftTabService(db).SetActiveAsync(W.TabGeo, false)).Should().BeTrue();

        var refused = await W.Validator(db).ValidateAsync(anchor);
        refused.Ok.Should().BeFalse();
        refused.Reason.Should().Be(AnchorRejection.TabInactive, "an inactive tab is readable but takes no writes");
    }

    // ---- the page: audit rows and announcements ----

    [Fact]
    public async Task AMove_WritesOneShiftTabMovedRow()
    {
        var (t0, _, _) = await ThreeTabsAsync();
        var page = _kit.Page(new[] { K.M1 });

        var result = await page.OnPostMoveAsync(t0, "1");

        result.Should().BeOfType<RedirectToPageResult>();
        var rows = _kit.AuditCalls();
        rows.Should().ContainSingle();
        rows[0].Action.Should().Be("ShiftTabMoved");
        rows[0].EntityType.Should().Be("ShiftTab");
        rows[0].EntityId.Should().Be(t0);
        rows[0].Description.Should().Contain("'Zero'", "the tab is named in quotes, never by a bare id");
    }

    [Fact]
    public async Task Hiding_WritesOneShiftTabHiddenRow()
    {
        var (t0, _, _) = await ThreeTabsAsync();
        var page = _kit.Page(new[] { K.M1 });

        await page.OnPostSetActiveAsync(t0, false);

        var rows = _kit.AuditCalls();
        rows.Should().ContainSingle();
        rows[0].Action.Should().Be("ShiftTabHidden");
        rows[0].EntityId.Should().Be(t0);
        (await _kit.TabsAsync(K.M1, K.J10)).Single(t => t.Id == t0).IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task Showing_WritesOneShiftTabShownRow()
    {
        var (_, t1, _) = await ThreeTabsAsync(middleHidden: true);
        var page = _kit.Page(new[] { K.M1 });

        await page.OnPostSetActiveAsync(t1, true);

        var rows = _kit.AuditCalls();
        rows.Should().ContainSingle();
        rows[0].Action.Should().Be("ShiftTabShown");
        rows[0].EntityId.Should().Be(t1);
        (await _kit.TabsAsync(K.M1, K.J10)).Single(t => t.Id == t1).IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task ANoOpMove_WritesNoAuditRow_AndAnnouncesNothing()
    {
        var (t0, _, _) = await ThreeTabsAsync();
        var page = _kit.Page(new[] { K.M1 });

        var result = await page.OnPostMoveAsync(t0, "-1");

        result.Should().BeOfType<RedirectToPageResult>("the page simply returns to the list");
        _kit.AuditCalls().Should().BeEmpty();
        NothingWasAnnounced();
    }

    [Fact]
    public async Task HidingAHiddenTab_WritesNoAuditRow_AndAnnouncesNothing()
    {
        var (_, t1, _) = await ThreeTabsAsync(middleHidden: true);
        var page = _kit.Page(new[] { K.M1 });

        var result = await page.OnPostSetActiveAsync(t1, false);

        result.Should().BeOfType<RedirectToPageResult>();
        _kit.AuditCalls().Should().BeEmpty();
        NothingWasAnnounced();
    }
}
