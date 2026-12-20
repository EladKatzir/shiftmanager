using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.TabsEditorKit;
using TabsIndexModel = ShiftManager.Pages.Admin.Organization.Tabs.IndexModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Per-tab shift categories: a calendar tab SELECTS categories from the molecule's one shared list and shows every shift type of each
/// (now and later), plus its explicit picks and the rows shown on every tab. One rule (<see cref="ShiftCalendarQueries.TabShowsShiftType"/>):
/// a tab that ticks nothing shows everything; restricted-ness comes from what is TICKED, never from what it resolves to. The new join
/// table is a VIEW setting only: eligibility still reads <c>ShiftType.CategoryId</c> / <c>UserShiftCategory</c>.
/// Real SQLite, the real <see cref="ShiftTabService"/> and the real Tabs page model.
/// </summary>
public sealed class TabCategoriesTests : IAsyncLifetime
{
    private const int Yekev = 1, Hazon = 2, ForeignOfM2 = 3, EmptyCat = 4, InactiveCat = 5, Unused = 6;

    private K _kit = null!;

    public async Task InitializeAsync()
    {
        _kit = await K.CreateAsync();
        var db = _kit.Db;
        db.ShiftCategories.AddRange(
            new ShiftCategory { Id = Yekev, MoleculeId = K.M1, Name = "Yekev", DisplayName = "Yekev", SortOrder = 0 },
            new ShiftCategory { Id = Hazon, MoleculeId = K.M1, Name = "Hazon", DisplayName = "Hazon", SortOrder = 1 },
            new ShiftCategory { Id = ForeignOfM2, MoleculeId = K.M2, Name = "Foreign", DisplayName = "Foreign", SortOrder = 0 },
            new ShiftCategory { Id = EmptyCat, MoleculeId = K.M1, Name = "Empty", DisplayName = "Empty", SortOrder = 2 },
            new ShiftCategory { Id = InactiveCat, MoleculeId = K.M1, Name = "Retired", DisplayName = "Retired", SortOrder = 3, IsActive = false },
            new ShiftCategory { Id = Unused, MoleculeId = K.M1, Name = "Unused", DisplayName = "Unused", SortOrder = 4 });
        await db.SaveChangesAsync();
        (await db.ShiftTypes.FindAsync(K.Morning))!.CategoryId = Yekev;
        (await db.ShiftTypes.FindAsync(K.Evening))!.CategoryId = Hazon;
        // An area-wide type created in M2 that carries M2's category: it is on M1's calendar, but not in any of M1's categories.
        (await db.ShiftTypes.FindAsync(K.AreaT1))!.CategoryId = ForeignOfM2;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    private async Task<int> NewTabAsync(string name, int[]? shiftTypes = null, int[]? categories = null, bool active = true)
    {
        var svc = _kit.Service();
        var tab = await svc.CreateAsync(K.M1, K.J10, name, name + "-he");
        if (shiftTypes is { Length: > 0 }) (await svc.SetShiftTypesForTabAsync(tab!.Id, shiftTypes)).Should().BeTrue();
        if (categories is { Length: > 0 }) (await svc.SetCategoriesForTabAsync(tab!.Id, categories)).Should().BeTrue();
        if (!active) await svc.SetActiveAsync(tab!.Id, false);
        _kit.Db.ChangeTracker.Clear();
        return tab!.Id;
    }

    private async Task<HashSet<int>> ShownOnAsync(int tabId)
    {
        _kit.Db.ChangeTracker.Clear();
        var map = await _kit.Service().GetShiftTypeTabMapAsync(K.M1, K.J10);
        return ShiftCalendarQueries.ShiftTypeIdsOnTab(map, tabId);
    }

    private static readonly int[] AlwaysOn = { K.Home, K.Offline, K.Shared };

    // ── the rule ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, new int[0], new int[0], 5, null, true)]            // on every tab, whatever the tab ticks
    [InlineData(true, new[] { 9 }, new[] { 8 }, 5, null, true)]
    [InlineData(false, new int[0], new int[0], 5, null, true)]           // nothing ticked: everything
    [InlineData(false, new int[0], new int[0], 5, 3, true)]
    [InlineData(false, new[] { 5 }, new int[0], 5, null, true)]          // explicit pick
    [InlineData(false, new[] { 9 }, new int[0], 5, null, false)]         // explicit picks only, not this one
    [InlineData(false, new int[0], new[] { 3 }, 5, 3, true)]             // its category is ticked
    [InlineData(false, new int[0], new[] { 3 }, 5, 4, false)]            // another category
    [InlineData(false, new int[0], new[] { 3 }, 5, null, false)]         // uncategorized never matches a category
    [InlineData(false, new[] { 9 }, new[] { 3 }, 5, 3, true)]            // union of picks and categories
    [InlineData(false, new[] { 5 }, new[] { 3 }, 5, 4, true)]
    public void TheRule_IsTheTruthTableOfThePlan(bool alwaysOn, int[] explicitIds, int[] categoryIds, int typeId, int? typeCategory, bool expected)
        => ShiftCalendarQueries.TabShowsShiftType(alwaysOn, explicitIds.ToHashSet(), categoryIds.ToHashSet(), typeId, typeCategory).Should().Be(expected);

    // ── the service ──────────────────────────────────────────────────────────

    [Fact]
    public async Task SetCategories_ReplacesAndClears()
    {
        var tabId = await NewTabAsync("A");
        var svc = _kit.Service();

        (await svc.SetCategoriesForTabAsync(tabId, new[] { Yekev, Hazon })).Should().BeTrue();
        (await svc.GetCategoryIdsForTabAsync(tabId)).Should().BeEquivalentTo(new[] { Yekev, Hazon });

        (await svc.SetCategoriesForTabAsync(tabId, new[] { Hazon })).Should().BeTrue();
        (await svc.GetCategoryIdsForTabAsync(tabId)).Should().BeEquivalentTo(new[] { Hazon });

        (await svc.SetCategoriesForTabAsync(tabId, Array.Empty<int>())).Should().BeTrue();
        (await svc.GetCategoryIdsForTabAsync(tabId)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(999)]                // unknown
    [InlineData(ForeignOfM2)]        // another molecule's category (IDOR)
    [InlineData(InactiveCat)]        // retired
    public async Task SetCategories_RefusesAnythingButAnActiveCategoryOfTheTabsMolecule_AndChangesNothing(int badId)
    {
        var tabId = await NewTabAsync("A", categories: new[] { Yekev });
        var svc = _kit.Service();

        (await svc.SetCategoriesForTabAsync(tabId, new[] { Hazon, badId })).Should().BeFalse();

        _kit.Db.ChangeTracker.Clear();
        (await svc.GetCategoryIdsForTabAsync(tabId)).Should().BeEquivalentTo(new[] { Yekev }, "a refused set writes nothing");
        (await svc.SetCategoriesForTabAsync(98765, new[] { Yekev })).Should().BeFalse("an unknown tab");
    }

    [Fact]
    public async Task Map_ATabThatTicksNothing_ShowsEveryShiftType()
    {
        var tabId = await NewTabAsync("A");

        var shown = await ShownOnAsync(tabId);

        shown.Should().Contain(new[] { K.Morning, K.Evening, K.AreaT1 }).And.Contain(AlwaysOn);
    }

    [Fact]
    public async Task Map_ACategoryTab_ShowsThatCategorysTypes_AndTheAlwaysOnRows_Only()
    {
        var tabId = await NewTabAsync("A", categories: new[] { Yekev });

        var shown = await ShownOnAsync(tabId);

        shown.Should().Contain(K.Morning).And.Contain(AlwaysOn);
        shown.Should().NotContain(new[] { K.Evening, K.AreaT1 });
    }

    [Fact]
    public async Task Map_CategoriesAndExplicitPicks_Union()
    {
        var tabId = await NewTabAsync("A", shiftTypes: new[] { K.AreaT1 }, categories: new[] { Hazon });

        var shown = await ShownOnAsync(tabId);

        shown.Should().Contain(new[] { K.Evening, K.AreaT1 }).And.Contain(AlwaysOn);
        shown.Should().NotContain(K.Morning);
    }

    [Fact]
    public async Task Map_ATabThatTicksOnlyAnEmptyCategory_IsStillRestricted_ItDoesNotFlipToAll()
    {
        // The restricted-ness trap: "empty" must mean "nothing ticked", not "ticked something that resolves to nothing".
        var tabId = await NewTabAsync("A", categories: new[] { EmptyCat });

        var shown = await ShownOnAsync(tabId);

        shown.Should().BeEquivalentTo(AlwaysOn);
    }

    [Fact]
    public async Task Map_ATypeMovedBetweenCategories_MovesBetweenTheirTabs()
    {
        var tabY = await NewTabAsync("Y", categories: new[] { Yekev });
        var tabH = await NewTabAsync("H", categories: new[] { Hazon });
        (await ShownOnAsync(tabY)).Should().Contain(K.Morning);
        (await ShownOnAsync(tabH)).Should().NotContain(K.Morning);

        (await _kit.Db.ShiftTypes.FindAsync(K.Morning))!.CategoryId = Hazon;
        await _kit.Db.SaveChangesAsync();

        (await ShownOnAsync(tabY)).Should().NotContain(K.Morning, "its category is no longer ticked on this tab");
        (await ShownOnAsync(tabH)).Should().Contain(K.Morning, "a type added to a ticked category appears with no tab edit");
    }

    [Fact]
    public async Task Map_TwoTabsMayShareACategory()
    {
        var a = await NewTabAsync("A", categories: new[] { Yekev });
        var b = await NewTabAsync("B", categories: new[] { Yekev, Hazon });

        (await ShownOnAsync(a)).Should().Contain(K.Morning).And.NotContain(K.Evening);
        (await ShownOnAsync(b)).Should().Contain(new[] { K.Morning, K.Evening });
    }

    [Fact]
    public async Task Map_AnAreaWideTypeCarryingAnotherMoleculesCategory_IsNotMatchedByAnyOfThisMoleculesCategories()
    {
        var tabId = await NewTabAsync("A", categories: new[] { Yekev, Hazon });

        (await ShownOnAsync(tabId)).Should().NotContain(K.AreaT1, "its category belongs to M2: it needs an explicit pick on this calendar");
    }

    [Fact]
    public async Task Map_ATabsCategoryRowsAreDroppedWithTheTab()
    {
        var tabId = await NewTabAsync("A", categories: new[] { Yekev });

        (await _kit.Service().DeleteAsync(tabId)).Should().BeTrue();

        _kit.Db.ChangeTracker.Clear();
        _kit.Db.ShiftTabCategories.Count().Should().Be(0, "the join rows cascade with the tab");
    }

    [Fact]
    public async Task DeletingACategory_DropsItsTabRows_SoTheTabIsNoLongerRestrictedByIt()
    {
        var tabId = await NewTabAsync("A", categories: new[] { Yekev });

        _kit.Db.ShiftCategories.Remove((await _kit.Db.ShiftCategories.FindAsync(Yekev))!);
        // The category's FK is cascade; the shift type's CategoryId is nulled by the service/FK in production. SQLite fixture: enforce here.
        (await _kit.Db.ShiftTypes.FindAsync(K.Morning))!.CategoryId = null;
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();

        (await _kit.Service().GetCategoryIdsForTabAsync(tabId)).Should().BeEmpty();
        (await ShownOnAsync(tabId)).Should().Contain(new[] { K.Morning, K.Evening }, "a tab left with nothing ticked shows everything");
    }

    // ── the Tabs page ────────────────────────────────────────────────────────

    private async Task<TabsIndexModel> LoadPageAsync()
    {
        _kit.Db.ChangeTracker.Clear();
        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;
        await page.OnGetAsync();
        return page;
    }

    [Fact]
    public async Task Page_CreateWithACategory_StoresTheCategory_AndNeverAlsoTheTypesItCovers()
    {
        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;
        page.NameEn = "Yekev tab";
        page.NameHe = "לשונית";
        page.SelectedCategoryIds = new List<int> { Yekev };
        page.SelectedShiftTypeIds = new List<int> { K.Morning, K.AreaT1 };   // Morning is in Yekev; a crafted post may still send it

        await page.OnPostCreateAsync();

        page.TempData.ContainsKey("ErrorMessage").Should().BeFalse();
        var tab = (await _kit.TabsAsync(K.M1, K.J10)).Single();
        (await _kit.Service().GetCategoryIdsForTabAsync(tab.Id)).Should().BeEquivalentTo(new[] { Yekev });
        (await _kit.ShiftTypeIdsOfTabAsync(tab.Id)).Should().BeEquivalentTo(new[] { K.AreaT1 }, "Morning is shown through its category, never stored twice");
    }

    [Fact]
    public async Task Page_CreateWithAnotherMoleculesCategory_RollsTheWholeCreateBack()
    {
        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;
        page.NameEn = "Bad";
        page.NameHe = "רע";
        page.SelectedCategoryIds = new List<int> { ForeignOfM2 };

        await page.OnPostCreateAsync();

        page.TempData.ContainsKey("ErrorMessage").Should().BeTrue();
        (await _kit.TabsAsync(K.M1, K.J10)).Should().BeEmpty("no half-made tab is left behind");
    }

    [Fact]
    public async Task Page_UpdateSwitchesACategoryOnAndOff()
    {
        var tabId = await NewTabAsync("A", shiftTypes: new[] { K.Morning, K.AreaT1 });

        async Task Update(int[] categories, int[] ticked)
        {
            var page = _kit.Page(new[] { K.M1 });
            page.MoleculeId = K.M1;
            page.JobTypeId = K.J10;
            page.EditTabId = tabId;
            page.NameEn = "A";
            page.NameHe = "A-he";
            page.SelectedCategoryIds = categories.ToList();
            page.SelectedShiftTypeIds = ticked.ToList();
            await page.OnPostUpdateAsync();
            page.TempData.ContainsKey("ErrorMessage").Should().BeFalse();
        }

        // Tick Yekev: Morning (a hand pick) is now covered, so it leaves the explicit list; the locked box is not posted.
        await Update(new[] { Yekev }, new[] { K.AreaT1 });
        (await _kit.Service().GetCategoryIdsForTabAsync(tabId)).Should().BeEquivalentTo(new[] { Yekev });
        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEquivalentTo(new[] { K.AreaT1 });

        // Untick it and everything else: nothing ticked, so the tab shows all again.
        await Update(Array.Empty<int>(), Array.Empty<int>());
        (await _kit.Service().GetCategoryIdsForTabAsync(tabId)).Should().BeEmpty();
        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEmpty();
    }

    [Fact]
    public async Task Page_ACategoryTabWithNoExplicitPicks_SurvivesANameOnlyEdit()
    {
        var tabId = await NewTabAsync("A", categories: new[] { Yekev });

        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;
        page.EditTabId = tabId;
        page.NameEn = "Renamed";
        page.NameHe = "שונה";
        page.SelectedCategoryIds = new List<int> { Yekev };   // the category's boxes are locked and not posted
        await page.OnPostUpdateAsync();

        (await _kit.Service().GetCategoryIdsForTabAsync(tabId)).Should().BeEquivalentTo(new[] { Yekev });
        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEmpty();
    }

    [Fact]
    public async Task Page_TheCategoryPicker_ListsACategoryOnlyWithATypeOnThisCalendar_OrWhenATabTicksIt()
    {
        var withoutTicks = await LoadPageAsync();
        withoutTicks.PickerCategories.Select(c => c.Id).Should().Equal(new[] { Yekev, Hazon },
            "Empty / Unused have no shift type here, Retired is inactive, Foreign is another molecule's");

        await NewTabAsync("A", categories: new[] { EmptyCat });
        var withTick = await LoadPageAsync();
        withTick.PickerCategories.Select(c => c.Id).Should().Equal(new[] { Yekev, Hazon, EmptyCat }, "a ticked category can always be unticked");
    }

    [Fact]
    public async Task Page_ShiftTypesCarryTheirCategory_OnlyForThisMoleculesActiveCategories()
    {
        var page = await LoadPageAsync();

        page.ScopeShiftTypes.Single(s => s.Id == K.Morning).CategoryId.Should().Be(Yekev);
        page.ScopeShiftTypes.Single(s => s.Id == K.AreaT1).CategoryId.Should().BeNull("M2's category is not one of M1's: it sits under Uncategorized");
    }

    [Fact]
    public async Task Page_ATabThatShowsNoRegularShiftType_IsFlaggedAndNamed_AndDoesNotCoverAnything()
    {
        await NewTabAsync("Quiet", categories: new[] { EmptyCat });
        await NewTabAsync("Yek", categories: new[] { Yekev });
        await NewTabAsync("Hidden quiet", categories: new[] { EmptyCat }, active: false);

        var page = await LoadPageAsync();

        page.Tabs.Single(t => t.NameEn == "Quiet").ShowsNoShiftTypes.Should().BeTrue();
        page.Tabs.Single(t => t.NameEn == "Yek").ShowsNoShiftTypes.Should().BeFalse();
        page.EmptyTabNames.Should().Equal(new[] { "Quiet" }, "a hidden tab is not on the strip, so it is not warned about");
        // Coverage is computed on what the tabs really show: Yekev's Morning is covered, Evening / AreaT1 are on no tab.
        page.UncoveredShiftTypeNames.Should().NotContain("Morning").And.Contain("Evening").And.Contain(n => n.StartsWith("Area T1"));
    }

    [Fact]
    public async Task Page_ATabThatTicksNothing_CoversEverything_AsBefore()
    {
        await NewTabAsync("All of it");
        await NewTabAsync("Yek", categories: new[] { Yekev });

        var page = await LoadPageAsync();

        page.UncoveredShiftTypeNames.Should().BeEmpty();
        page.EmptyTabNames.Should().BeEmpty();
        page.Tabs.Single(t => t.NameEn == "All of it").ShowsNoShiftTypes.Should().BeFalse();
    }

    [Fact]
    public async Task Page_AMoleculeWithoutCategories_RendersTheFlatListAsBefore()
    {
        _kit.Db.ShiftTypes.Where(s => s.CategoryId != null).ToList().ForEach(s => s.CategoryId = null);
        _kit.Db.ShiftCategories.RemoveRange(_kit.Db.ShiftCategories.ToList());
        await _kit.Db.SaveChangesAsync();

        var page = await LoadPageAsync();

        page.PickerCategories.Should().BeEmpty();
        page.ScopeShiftTypes.Should().OnlyContain(s => s.CategoryId == null);
    }

    [Fact]
    public void TheEditorMarkup_GroupsTheListUnderItsCategories_WithOneRowTemplate()
    {
        var markup = CssTestHelpers.ReadRepoFile("Pages", "Admin", "Organization", "Tabs", "Index.cshtml");
        markup.Should().Contain("name=\"SelectedCategoryIds\"").And.Contain("js-category-chk").And.Contain("Tabs_ViaCategoryNote")
            .And.Contain("Tabs_CategoryEmpty").And.Contain("Tabs_EmptyTabWarning").And.Contain("Tabs_NoShiftTypesChip");
        markup.Should().Contain("[hidden] { display: none; }", "the via-category note has display:block, which would beat the UA [hidden] rule");
        markup.Should().NotContain("data-color=\"@c.Color", "a stored colour is only ever written through the sanitizer");
    }

    [Fact]
    public void TheNewTable_IsReadOnlyByViewCode_NeverByEligibility()
    {
        // Eligibility = who may be assigned. It reads ShiftType.CategoryId / UserShiftCategory; the tab-category table must stay a view setting.
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(RepoRoot(), "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                              && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                              && !f.Contains("FinalProductPublish") && !f.Contains("ShiftManager.Tests") && !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}")))
        {
            var text = File.ReadAllText(file);
            if (!text.Contains("ShiftTabCategories") && !text.Contains("GetCategoryIdsForTabAsync")) continue;
            var name = Path.GetFileName(file);
            var allowed = new[] { "AppDbContext.cs", "ShiftTabService.cs", "IShiftTabService.cs", "Index.cshtml.cs", "Blueprints.cshtml.cs",
                "Shifts.cshtml.cs", "GetShiftsData.cshtml.cs", "ShiftCalendarQueries.cs", "AuditCaptureCatalog.cs" };
            if (!allowed.Contains(name)) offenders.Add(name);
        }
        offenders.Should().BeEmpty("only the tab service, the tabs page, the calendar views and Blueprints' delete confirmation may read the tab-category table");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ShiftManager.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
