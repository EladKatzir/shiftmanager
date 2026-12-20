using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.TabsEditorKit;
using TabsIndexModel = ShiftManager.Pages.Admin.Organization.Tabs.IndexModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// A calendar tab's OWN categories (a category only that tab has) next to the molecule's shared ones, and the choice "only this tab / shared with
/// all tabs" when adding one. An own category is a VIEW grouping of shift types the tab picked: its members stay explicit picks (so what the tab
/// shows is unchanged) and it carries no eligibility. Real SQLite, the real <see cref="ShiftTabService"/> and the real Tabs page model.
/// </summary>
public sealed class TabOwnCategoriesTests : IAsyncLifetime
{
    private K _kit = null!;

    public async Task InitializeAsync()
    {
        _kit = await K.CreateAsync();
        var db = _kit.Db;
        db.ShiftCategories.Add(new ShiftCategory { Id = 1, MoleculeId = K.M1, Name = "Yekev", DisplayName = "Yekev", SortOrder = 0 });
        await db.SaveChangesAsync();
        (await db.ShiftTypes.FindAsync(K.Morning))!.CategoryId = 1;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    private async Task<int> NewTabAsync(string name, params int[] picks)
    {
        var svc = _kit.Service();
        var tab = await svc.CreateAsync(K.M1, K.J10, name, name + "-he");
        if (picks.Length > 0) (await svc.SetShiftTypesForTabAsync(tab!.Id, picks)).Should().BeTrue();
        _kit.Db.ChangeTracker.Clear();
        return tab!.Id;
    }

    private static TabOwnCategoryInput Own(int id, string name, string? color, params int[] members) => new(id, name, color, members);

    private async Task<List<TabOwnCategory>> OwnOfAsync(int tabId)
    {
        _kit.Db.ChangeTracker.Clear();
        return await _kit.Service().GetOwnCategoriesForTabAsync(tabId);
    }

    // ── the service ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Set_CreatesOwnCategories_InOrder_WithTheirMembers_AndASanitizedColour()
    {
        var tabId = await NewTabAsync("A", K.Morning, K.Evening);

        (await _kit.Service().SetOwnCategoriesAsync(tabId, new[]
        {
            Own(0, "Night ops", "#112233", K.Evening),
            Own(0, "Day", "red; background:url(x)", K.Morning)
        })).Should().BeTrue();

        var own = await OwnOfAsync(tabId);
        own.Select(c => c.Name).Should().Equal("Night ops", "Day");
        own[0].Color.Should().Be("#112233");
        own[0].ShiftTypeIds.Should().Equal(K.Evening);
        own[1].Color.Should().BeNull("a colour that is not a strict #RRGGBB is dropped, never stored");
        own[1].ShiftTypeIds.Should().Equal(K.Morning);
    }

    [Fact]
    public async Task Set_ReplacesInPlace_RenamesKeepIds_AndADroppedCategoryLeavesItsShiftTypesOnTheTab()
    {
        var tabId = await NewTabAsync("A", K.Morning, K.Evening);
        var svc = _kit.Service();
        (await svc.SetOwnCategoriesAsync(tabId, new[] { Own(0, "One", null, K.Morning), Own(0, "Two", null, K.Evening) })).Should().BeTrue();
        var first = await OwnOfAsync(tabId);

        (await svc.SetOwnCategoriesAsync(tabId, new[] { Own(first[1].Id, "Two renamed", "#abcdef", K.Evening, K.Morning) })).Should().BeTrue();

        var own = await OwnOfAsync(tabId);
        own.Should().ContainSingle();
        own[0].Id.Should().Be(first[1].Id, "an id that is posted back is the same category");
        own[0].Name.Should().Be("Two renamed");
        own[0].ShiftTypeIds.Should().BeEquivalentTo(new[] { K.Morning, K.Evening });
        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEquivalentTo(new[] { K.Morning, K.Evening }, "the picks are never touched");

        (await svc.SetOwnCategoriesAsync(tabId, Array.Empty<TabOwnCategoryInput>())).Should().BeTrue();
        (await OwnOfAsync(tabId)).Should().BeEmpty();
        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEquivalentTo(new[] { K.Morning, K.Evening }, "removing a category leaves its shift types on the tab, ungrouped");
        _kit.Db.ShiftTabShiftTypes.AsNoTracking().Where(x => x.ShiftTabId == tabId).Should().OnlyContain(x => x.TabGroupId == null);
    }

    public static TheoryData<string> Refusals => new()
    {
        "member-not-a-pick", "member-in-two", "empty-name", "name-too-long", "duplicate-name-other-case", "too-many", "foreign-id"
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Set_RefusesBadInput_AndChangesNothing(string kind)
    {
        var tabId = await NewTabAsync("A", K.Morning, K.Evening);
        var other = await NewTabAsync("B", K.Morning);
        var svc = _kit.Service();
        (await svc.SetOwnCategoriesAsync(tabId, new[] { Own(0, "Keep", "#111111", K.Morning) })).Should().BeTrue();
        (await svc.SetOwnCategoriesAsync(other, new[] { Own(0, "Other tab's", null, K.Morning) })).Should().BeTrue();
        var otherGroupId = (await OwnOfAsync(other)).Single().Id;
        var before = await OwnOfAsync(tabId);

        var bad = kind switch
        {
            "member-not-a-pick" => new[] { Own(0, "X", null, K.AreaT1) },                                   // not picked on this tab
            "member-in-two" => new[] { Own(0, "X", null, K.Morning), Own(0, "Y", null, K.Morning) },
            "empty-name" => new[] { Own(0, "   ", null, K.Morning) },
            "name-too-long" => new[] { Own(0, new string('n', ShiftTabGroup.MaxNameLength + 1), null, K.Morning) },
            "duplicate-name-other-case" => new[] { Own(0, "Night", null, K.Morning), Own(0, "NIGHT", null, K.Evening) },
            "too-many" => Enumerable.Range(0, ShiftTabGroup.MaxPerTab + 1).Select(i => Own(0, "c" + i, null)).ToArray(),
            "foreign-id" => new[] { Own(otherGroupId, "Hijack", null, K.Morning) },                          // another tab's category
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        (await svc.SetOwnCategoriesAsync(tabId, bad)).Should().BeFalse();

        (await OwnOfAsync(tabId)).Should().BeEquivalentTo(before, "a refused set writes nothing");
        (await OwnOfAsync(other)).Single().Name.Should().Be("Other tab's");
        (await svc.SetOwnCategoriesAsync(98765, new[] { Own(0, "X", null) })).Should().BeFalse("an unknown tab");
    }

    [Fact]
    public async Task Members_AreExplicitPicks_SoTheTabShowsThemAndIsRestricted_NothingElseChanges()
    {
        var tabId = await NewTabAsync("A", K.Evening);
        (await _kit.Service().SetOwnCategoriesAsync(tabId, new[] { Own(0, "Night ops", null, K.Evening) })).Should().BeTrue();

        _kit.Db.ChangeTracker.Clear();
        var shown = ShiftCalendarQueries.ShiftTypeIdsOnTab(await _kit.Service().GetShiftTypeTabMapAsync(K.M1, K.J10), tabId);

        shown.Should().Contain(K.Evening).And.NotContain(K.Morning, "an own category is a grouping, not a second way to show a shift type");
    }

    [Fact]
    public async Task DeletingTheTab_DeletesItsOwnCategories()
    {
        var tabId = await NewTabAsync("A", K.Morning);
        (await _kit.Service().SetOwnCategoriesAsync(tabId, new[] { Own(0, "Mine", null, K.Morning) })).Should().BeTrue();

        (await _kit.Service().DeleteAsync(tabId)).Should().BeTrue();

        _kit.Db.ChangeTracker.Clear();
        (await _kit.Db.ShiftTabGroups.AnyAsync(g => g.ShiftTabId == tabId)).Should().BeFalse();
    }

    // ── the page: posting ────────────────────────────────────────────────────

    private const string OneCategory = "[{\"id\":0,\"name\":\"Night ops\",\"color\":\"#112233\",\"shiftTypeIds\":[100]}]";

    private TabsIndexModel Form(int? editTabId, string? json, int[]? ticked = null, string name = "A")
    {
        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;
        page.EditTabId = editTabId ?? 0;
        page.NameEn = name;
        page.NameHe = name + "-he";
        page.SelectedShiftTypeIds = (ticked ?? Array.Empty<int>()).ToList();
        page.OwnCategoriesJson = json;
        return page;
    }

    [Fact]
    public async Task Page_Create_StoresTheOwnCategory_AndItsMembersAsPicks()
    {
        var page = Form(null, OneCategory, ticked: new[] { K.Evening });

        await page.OnPostCreateAsync();

        page.TempData.ContainsKey("ErrorMessage").Should().BeFalse();
        var tab = (await _kit.TabsAsync(K.M1, K.J10)).Single();
        (await _kit.ShiftTypeIdsOfTabAsync(tab.Id)).Should().BeEquivalentTo(new[] { K.Morning, K.Evening });
        var own = await OwnOfAsync(tab.Id);
        own.Single().Name.Should().Be("Night ops");
        own.Single().ShiftTypeIds.Should().Equal(K.Morning);
    }

    [Fact]
    public async Task Page_Update_NoJsonLeavesOwnCategoriesAlone_EmptyJsonRemovesThem()
    {
        var tabId = await NewTabAsync("A", K.Morning, K.Evening);
        (await _kit.Service().SetOwnCategoriesAsync(tabId, new[] { Own(0, "Mine", null, K.Morning) })).Should().BeTrue();

        await Form(tabId, null, ticked: new[] { K.Morning, K.Evening }).OnPostUpdateAsync();
        (await OwnOfAsync(tabId)).Should().ContainSingle("a post that does not know about own categories must not wipe them");

        await Form(tabId, "[]", ticked: new[] { K.Morning, K.Evening }).OnPostUpdateAsync();
        (await OwnOfAsync(tabId)).Should().BeEmpty();
        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEquivalentTo(new[] { K.Morning, K.Evening });
    }

    [Fact]
    public async Task Page_Update_ARenameOnly_KeepsTheCategoriesIdsAndMembers()
    {
        var tabId = await NewTabAsync("A", K.Morning);
        (await _kit.Service().SetOwnCategoriesAsync(tabId, new[] { Own(0, "Mine", null, K.Morning) })).Should().BeTrue();
        var id = (await OwnOfAsync(tabId)).Single().Id;

        await Form(tabId, $"[{{\"id\":{id},\"name\":\"Mine\",\"color\":null,\"shiftTypeIds\":[{K.Morning}]}}]", name: "Renamed").OnPostUpdateAsync();

        var own = await OwnOfAsync(tabId);
        own.Single().Id.Should().Be(id);
        own.Single().ShiftTypeIds.Should().Equal(K.Morning);
    }

    [Theory]
    [InlineData("{not json", "Tabs_Error_CategoryName")]
    [InlineData("[{\"id\":0,\"name\":\"\",\"shiftTypeIds\":[100]}]", "Tabs_Error_CategoryName")]
    [InlineData("[{\"id\":0,\"name\":\"X\",\"shiftTypeIds\":[102]}]", "Tabs_Error_InvalidSelection")]     // HOME: on every tab already
    [InlineData("[{\"id\":0,\"name\":\"X\",\"shiftTypeIds\":[200]}]", "Tabs_Error_InvalidSelection")]     // another molecule's shift type
    [InlineData("[{\"id\":777,\"name\":\"X\",\"shiftTypeIds\":[100]}]", "Tabs_Error_InvalidSelection")]   // a category that is not this tab's
    public async Task Page_Update_RefusesBadOwnCategories_AndRollsTheWholeSaveBack(string json, string errorKey)
    {
        var tabId = await NewTabAsync("A", K.Evening);
        var page = Form(tabId, json, ticked: new[] { K.Evening }, name: "Renamed");

        await page.OnPostUpdateAsync();

        page.TempData["ErrorMessage"].Should().Be(errorKey);
        _kit.Db.ChangeTracker.Clear();
        (await _kit.Db.ShiftTabs.AsNoTracking().SingleAsync(t => t.Id == tabId)).NameEn.Should().Be("A", "the rename is rolled back with it");
        (await OwnOfAsync(tabId)).Should().BeEmpty();
        (await _kit.ShiftTypeIdsOfTabAsync(tabId)).Should().BeEquivalentTo(new[] { K.Evening });
    }

    [Fact]
    public async Task Page_Create_WithABadOwnCategory_LeavesNoTabBehind()
    {
        await Form(null, "[{\"id\":0,\"name\":\"X\",\"shiftTypeIds\":[200]}]").OnPostCreateAsync();

        (await _kit.TabsAsync(K.M1, K.J10)).Should().BeEmpty();
    }

    [Fact]
    public void TryParse_ReadsTheFormsJson_AndRefusesTheRest()
    {
        TabsIndexModel.TryParseOwnCategories(null, out var absent).Should().BeTrue();
        absent.Should().BeNull("absent = leave the tab's own categories alone");

        TabsIndexModel.TryParseOwnCategories("[]", out var none).Should().BeTrue();
        none.Should().BeEmpty();

        TabsIndexModel.TryParseOwnCategories("[{\"ID\":3,\"Name\":\"  Night  \",\"Color\":\"#fff000\",\"ShiftTypeIds\":[5,5,6]}]", out var one).Should().BeTrue();
        one!.Single().Should().BeEquivalentTo(new TabOwnCategoryInput(3, "Night", "#fff000", new[] { 5, 6 }));

        TabsIndexModel.TryParseOwnCategories("nope", out _).Should().BeFalse();
        TabsIndexModel.TryParseOwnCategories("{}", out _).Should().BeFalse("an object is not a list");
        TabsIndexModel.TryParseOwnCategories("null", out _).Should().BeFalse();
        TabsIndexModel.TryParseOwnCategories("[null]", out _).Should().BeFalse("a null element is a bad post, not a crash");
        TabsIndexModel.TryParseOwnCategories("[{\"name\":\"a\"},{\"name\":\"A\"}]", out _).Should().BeFalse("names are unique per tab, case-insensitively");
        TabsIndexModel.TryParseOwnCategories("[{\"name\":\"" + new string('x', 61) + "\"}]", out _).Should().BeFalse();
        TabsIndexModel.TryParseOwnCategories(JsonSerializer.Serialize(Enumerable.Range(0, 13).Select(i => new { name = "c" + i })), out _).Should().BeFalse();
        TabsIndexModel.TryParseOwnCategories("[" + new string(' ', 70_000) + "]", out _).Should().BeFalse("an oversized post is not parsed");
    }

    // ── the page: showing ────────────────────────────────────────────────────

    [Fact]
    public async Task Page_Load_ExposesEachTabsOwnCategories()
    {
        var tabId = await NewTabAsync("A", K.Morning);
        await NewTabAsync("B");
        (await _kit.Service().SetOwnCategoriesAsync(tabId, new[] { Own(0, "Mine", "#123456", K.Morning) })).Should().BeTrue();

        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;
        await page.OnGetAsync();

        page.Tabs.Single(t => t.NameEn == "A").OwnCategories!.Single().Should().BeEquivalentTo(
            new TabOwnCategory((await OwnOfAsync(tabId)).Single().Id, "Mine", "#123456", 0, new[] { K.Morning }));
        page.Tabs.Single(t => t.NameEn == "B").OwnCategories.Should().BeNullOrEmpty();
    }

    // ── "shared with all tabs": creating a shared category from the Tabs page ─

    private TabsIndexModel SharedPage(bool canManageCategories, int[]? managed = null)
    {
        var page = _kit.Page(managed ?? new[] { K.M1 }, canManageCategories: canManageCategories);
        page.MoleculeId = K.M1;
        return page;
    }

    private static (int Status, JsonElement Body) Read(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        return (json.StatusCode ?? 200, JsonDocument.Parse(JsonSerializer.Serialize(json.Value)).RootElement);
    }

    [Fact]
    public async Task Shared_Create_NeedsManageShiftCategories_InAdditionToTheTabsGrant()
    {
        var (status, body) = Read(await SharedPage(canManageCategories: false).OnPostCreateSharedCategoryAsync("Night ops", "#112233"));

        status.Should().Be(403);
        body.GetProperty("ok").GetBoolean().Should().BeFalse();
        _kit.Db.ShiftCategories.AsNoTracking().Should().NotContain(c => c.Name == "Night ops");
    }

    [Fact]
    public async Task Shared_Create_RefusesAMoleculeTheCallerDoesNotManage()
    {
        var (status, _) = Read(await SharedPage(canManageCategories: true, managed: new[] { K.M2 }).OnPostCreateSharedCategoryAsync("Night ops", null));

        status.Should().Be(403);
        _kit.Db.ShiftCategories.AsNoTracking().Should().NotContain(c => c.Name == "Night ops");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task Shared_Create_RefusesAnEmptyName(string? name)
        => Read(await SharedPage(true).OnPostCreateSharedCategoryAsync(name, null)).Status.Should().Be(400);

    [Fact]
    public async Task Shared_Create_RefusesAnOverlongName_AndADuplicate()
    {
        Read(await SharedPage(true).OnPostCreateSharedCategoryAsync(new string('x', ShiftTabGroup.MaxNameLength + 1), null)).Status.Should().Be(400);
        Read(await SharedPage(true).OnPostCreateSharedCategoryAsync("Yekev", null)).Status.Should().Be(409, "the molecule already has one by that name");
    }

    [Fact]
    public async Task Shared_Create_AddsTheMoleculesCategory_EmptyAndWithAStrictColour_AndAudits()
    {
        var page = SharedPage(true);

        var (status, body) = Read(await page.OnPostCreateSharedCategoryAsync("  Night ops ", "javascript:alert(1)"));

        status.Should().Be(200);
        body.GetProperty("ok").GetBoolean().Should().BeTrue();
        var created = _kit.Db.ShiftCategories.AsNoTracking().Single(c => c.Name == "Night ops");
        created.MoleculeId.Should().Be(K.M1);
        created.Color.Should().BeNull();
        body.GetProperty("id").GetInt32().Should().Be(created.Id);
        _kit.Db.ShiftTypes.AsNoTracking().Count(s => s.CategoryId == created.Id).Should().Be(0,
            "creating a shared category here never re-assigns shift types: that changes who may be assigned and stays a Blueprints job");
        _kit.AuditCalls().Should().Contain(a => a.Action == "ShiftCategoryCreated" && a.EntityId == created.Id);
    }

    // ── markup / source ──────────────────────────────────────────────────────

    [Fact]
    public void TheEditorMarkup_OffersTheChoice_AndWritesNamesOnlyAsText()
    {
        var markup = CssTestHelpers.ReadRepoFile("Pages", "Admin", "Organization", "Tabs", "Index.cshtml");
        markup.Should().Contain("name=\"OwnCategoriesJson\"").And.Contain("ownCatTemplate").And.Contain("name=\"addCatScope\"")
            .And.Contain("Tabs_ScopeOwn").And.Contain("Tabs_ScopeShared").And.Contain("handler=CreateSharedCategory")
            .And.Contain("tab-via-own-note").And.Contain("RequestVerificationToken");
        markup.Should().Contain(".tab-via-own-note[hidden] { display: none; }", "display:block would beat the UA [hidden] rule");
        markup.Should().Contain("disabled=\"@(!Model.CanCreateSharedCategory)\"", "the shared choice is off for someone without the category grant");
        markup.Should().NotContain("innerHTML", "category names are user text: they are only ever written with textContent / value");
    }

    [Fact]
    public void TheNewTable_IsReadOnlyByTheTabServiceTheTabsPageAndTheShiftsCalendar()
    {
        var offenders = new List<string>();
        var root = RepoRoot();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                              && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                              && !f.Contains("FinalProductPublish") && !f.Contains("ProjectPublish") && !f.Contains("ShiftManager.Tests")
                              && !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}")))
        {
            var text = File.ReadAllText(file);
            if (!text.Contains("ShiftTabGroups") && !text.Contains("GetOwnCategoriesForTabAsync") && !text.Contains("SetOwnCategoriesAsync")) continue;
            var name = Path.GetFileName(file);
            var allowed = new[] { "AppDbContext.cs", "ShiftTabService.cs", "IShiftTabService.cs", "Index.cshtml.cs", "Shifts.cshtml.cs" };
            if (!allowed.Contains(name)) offenders.Add(name);
        }
        offenders.Should().BeEmpty("an own category is a view grouping: eligibility and the other readers of a tab never look at it");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ShiftManager.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
