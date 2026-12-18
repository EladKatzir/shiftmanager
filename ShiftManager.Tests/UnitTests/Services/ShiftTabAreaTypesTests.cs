using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.TabsEditorKit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// Plan 11, C1 gap 1: an area-wide shift type created in ANOTHER molecule of the molecule's own area can be put on a tab. The
/// editor lists the calendar's own universe (<c>ShiftCalendarQueries.ShiftTypesForCalendar</c>) and the save guard counts the same
/// universe, so what the grid draws as a row is what a tab can pick. Another area's type, another job type's type and a desk type
/// that merely carries the area id are still refused. World: <see cref="TabsEditorKit"/> (Area 1 = M1 + M2, Area 2 = M3).
/// </summary>
public sealed class ShiftTabAreaTypesTests : IAsyncLifetime
{
    private K _kit = null!;

    public async Task InitializeAsync() => _kit = await K.CreateAsync();

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    private async Task<int> NewTabAsync()
    {
        var tab = await _kit.Service().CreateAsync(K.M1, K.J10, "Alpha", "אלפא");
        _kit.Db.ChangeTracker.Clear();
        return tab!.Id;
    }

    [Fact]
    public async Task ASiblingMoleculesAreaType_IsListedInTheEditor_AndAnotherAreasIsNot()
    {
        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;

        await page.OnGetAsync();

        var listed = page.ScopeShiftTypes.Select(s => s.Id).ToList();
        listed.Should().Contain(K.AreaT1, "an area-wide type of the molecule's own area is a row of its calendar");
        listed.Should().NotContain(K.AreaT2OtherArea, "another area's type is not on this calendar");
        listed.Should().Contain(new[] { K.Morning, K.Evening }, "the molecule's own types are unchanged");
        listed.Should().NotContain(K.M2Own, "another molecule's molecule-scoped type is not on this calendar");
    }

    [Fact]
    public async Task ASiblingMoleculesAreaType_CanBeSavedOnTheTab()
    {
        var tabId = await NewTabAsync();

        (await _kit.Service().SetShiftTypesForTabAsync(tabId, new[] { K.AreaT1, K.Morning })).Should().BeTrue();

        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEquivalentTo(new[] { K.AreaT1, K.Morning });
    }

    [Fact]
    public async Task AnotherAreasType_IsRefused_AndTheWholeCreateRollsBack()
    {
        var service = _kit.Service();
        var tabId = await NewTabAsync();
        (await service.SetShiftTypesForTabAsync(tabId, new[] { K.AreaT2OtherArea })).Should().BeFalse("Area 2's type is not on an Area 1 calendar");
        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEmpty();

        // The page's create is one transaction: the refused set leaves no tab behind.
        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;
        page.NameEn = "Beta";
        page.NameHe = "בטא";
        page.SelectedShiftTypeIds = new List<int> { K.AreaT1, K.AreaT2OtherArea };

        await page.OnPostCreateAsync();

        page.TempData.ContainsKey("ErrorMessage").Should().BeTrue();
        (await _kit.TabsAsync(K.M1, K.J10)).Select(t => t.Id).Should().Equal(new[] { tabId }, "only the earlier tab exists: the failed create rolled back");
    }

    [Fact]
    public async Task TheCoverageWarning_NamesAnUncoveredAreaType()
    {
        using var _ = UiCulture.Set("en-US");
        var tabId = await NewTabAsync();
        (await _kit.Service().SetShiftTypesForTabAsync(tabId, new[] { K.Morning })).Should().BeTrue();
        var page = _kit.Page(new[] { K.M1 }, localizer: new ResxStringLocalizer());
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;

        await page.OnGetAsync();

        // an area-wide type created in ANOTHER molecule carries the word Area (gap 9), the same name the checklist shows
        page.UncoveredShiftTypeNames.Should().Contain("Area T1 \u2014 Area", "the area type is in no tab, so it shows only on All");
        page.UncoveredShiftTypeNames.Should().Contain("Evening");
        page.UncoveredShiftTypeNames.Should().NotContain("Morning");
    }

    [Fact]
    public async Task AnAreaTypeOfTheRightArea_ButAnotherJobType_IsRefused()
    {
        var tabId = await NewTabAsync();

        (await _kit.Service().SetShiftTypesForTabAsync(tabId, new[] { K.AreaT1OtherJobType })).Should().BeFalse("it belongs to job type 11's calendar");

        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEmpty();
    }

    [Fact]
    public async Task ADeskTypeOfAnotherMolecule_ThatCarriesTheSameAreaId_IsRefused()
    {
        var tabId = await NewTabAsync();
        (await _kit.Db.ShiftTypes.AsNoTracking().SingleAsync(s => s.Id == K.DeskTypeOfM2)).AreaId.Should().Be(K.Area1, "the fixture carries the area id on purpose");

        (await _kit.Service().SetShiftTypesForTabAsync(tabId, new[] { K.DeskTypeOfM2 })).Should().BeFalse("only Scope == Area types of the area are overlaid");

        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEmpty();
    }
}
