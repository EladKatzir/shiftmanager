using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.TabsEditorKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11, C1 gap 3: ticking an always-on row (HOME / OFFLINE / a row of no job type on a job-typed calendar) in the Tabs editor did
/// nothing, because the calendar shows those rows on every tab. The editor now renders them as disabled, checked-as-stored boxes
/// with a note, and the save recomputes them server-side. With R = the ticked regular ids, SR = the stored regular ids, SA = the
/// stored always-on ids: (a) R not empty saves R + SA; (b) R empty and SR not empty saves nothing ("show all"); (c) R empty and SR
/// empty keeps SA. Create saves R. An always-on id in the POST is ignored.
/// </summary>
public sealed class ShiftTabAlwaysOnEditorTests : IAsyncLifetime
{
    private K _kit = null!;

    public async Task InitializeAsync() => _kit = await K.CreateAsync();

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    private async Task<int> TabWithStoredAsync(params int[] stored)
    {
        var tab = await _kit.Service().CreateAsync(K.M1, K.J10, "Alpha", "אלפא");
        (await _kit.Service().SetShiftTypesForTabAsync(tab!.Id, stored)).Should().BeTrue();
        _kit.Db.ChangeTracker.Clear();
        return tab.Id;
    }

    private async Task UpdateAsync(int tabId, params int[] ticked)
    {
        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;
        page.EditTabId = tabId;
        page.NameEn = "Alpha";
        page.NameHe = "אלפא";
        page.SelectedShiftTypeIds = ticked.ToList();

        await page.OnPostUpdateAsync();

        page.TempData.ContainsKey("ErrorMessage").Should().BeFalse("the update is valid");
        _kit.Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task TheEditorFlagsTheAlwaysOnRows_AndTheMarkupDisablesThemWithTheNote()
    {
        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;

        await page.OnGetAsync();

        page.ScopeShiftTypes.Where(s => s.AlwaysOn).Select(s => s.Id).Should().BeEquivalentTo(new[] { K.Home, K.Offline, K.Shared });
        page.ScopeShiftTypes.Where(s => !s.AlwaysOn).Select(s => s.Id).Should().Contain(new[] { K.Morning, K.Evening, K.AreaT1 });

        var markup = CssTestHelpers.ReadRepoFile("Pages", "Admin", "Organization", "Tabs", "Index.cshtml");
        markup.Should().Contain("Tabs_AlwaysOnNote", "the always-on rows carry the note");
        markup.Should().MatchRegex(@"st\.AlwaysOn[^\r\n]*disabled|disabled[^\r\n]*st\.AlwaysOn",
            "an always-on checkbox is rendered disabled");
    }

    [Fact]
    public async Task RuleA_ARegularTickKeepsTheStoredAlwaysOnRows()
    {
        var tabId = await TabWithStoredAsync(K.Morning, K.Home);

        await UpdateAsync(tabId, K.Morning, K.Evening);

        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEquivalentTo(new[] { K.Morning, K.Evening, K.Home });
    }

    [Fact]
    public async Task RuleB_UntickingEveryRegularRow_MeansShowAll()
    {
        var tabId = await TabWithStoredAsync(K.Morning, K.Home);

        await UpdateAsync(tabId);

        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEmpty("nothing ticked and a regular row was stored: the tab shows everything");
    }

    [Fact]
    public async Task RuleC_NothingRegularTickedOrStored_KeepsTheStoredAlwaysOnRows()
    {
        var tabId = await TabWithStoredAsync(K.Home);

        await UpdateAsync(tabId);

        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEquivalentTo(new[] { K.Home });
    }

    [Fact]
    public async Task ACraftedPost_AddingAnAlwaysOnId_OnEdit_ChangesNothing()
    {
        var tabId = await TabWithStoredAsync(K.Morning);

        await UpdateAsync(tabId, K.Morning, K.Offline);

        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEquivalentTo(new[] { K.Morning }, "always-on ids in the POST are ignored and recomputed");
    }

    [Fact]
    public async Task ACraftedPost_AddingAnAlwaysOnId_OnCreate_IsNotSaved()
    {
        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;
        page.NameEn = "Gamma";
        page.NameHe = "גמא";
        page.SelectedShiftTypeIds = new List<int> { K.Morning, K.Offline, K.Shared };

        await page.OnPostCreateAsync();

        page.TempData.ContainsKey("ErrorMessage").Should().BeFalse();
        var tab = (await _kit.TabsAsync(K.M1, K.J10)).Single();
        (await _kit.ShiftTypeIdsOfTabAsync(tab.Id)).Should().BeEquivalentTo(new[] { K.Morning });
    }
}
