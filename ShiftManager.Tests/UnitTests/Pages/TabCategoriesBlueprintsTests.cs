using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Pages.Owner;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Blueprints and the calendar tabs that show a category: the delete confirmation names the tabs, a category used only by tabs still
/// needs the confirmation, and the usage answer (which now carries tab names) is no longer readable without the category grant.
/// Real SQLite and the real <see cref="ShiftCategoryService"/>.
/// </summary>
public sealed class TabCategoriesBlueprintsTests : IDisposable
{
    private const int Allowed = 42, Denied = 43;
    private const int MoleculeId = 1, OtherMolecule = 2;

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IGrantService> _grants = new();

    public TabCategoriesBlueprintsTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        _db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        _db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        _db.Molecules.AddRange(
            new Molecule { Id = MoleculeId, AreaId = 1, Name = "M1", DisplayName = "M1" },
            new Molecule { Id = OtherMolecule, AreaId = 1, Name = "M2", DisplayName = "M2" });
        _db.ShiftCategories.AddRange(
            new ShiftCategory { Id = 1, MoleculeId = MoleculeId, Name = "Yekev", DisplayName = "Yekev" },
            new ShiftCategory { Id = 2, MoleculeId = OtherMolecule, Name = "Other", DisplayName = "Other" });
        _db.ShiftTabs.AddRange(
            new ShiftTab { Id = 1, MoleculeId = MoleculeId, JobTypeId = null, NameEn = "Geo", NameHe = "גאו", SortOrder = 0 },
            new ShiftTab { Id = 2, MoleculeId = MoleculeId, JobTypeId = null, NameEn = "Tacti", NameHe = "טקטי", SortOrder = 1 },
            new ShiftTab { Id = 3, MoleculeId = OtherMolecule, JobTypeId = null, NameEn = "Elsewhere", NameHe = "אחר", SortOrder = 0 });
        _db.SaveChanges();
        _db.ShiftTabCategories.AddRange(
            new ShiftTabCategory { ShiftTabId = 2, ShiftCategoryId = 1 },
            new ShiftTabCategory { ShiftTabId = 1, ShiftCategoryId = 1 },
            new ShiftTabCategory { ShiftTabId = 3, ShiftCategoryId = 2 });
        _db.SaveChanges();

        _grants.Setup(g => g.HasGrantWithScopeAsync(Allowed, "ManageShiftCategories", It.IsAny<int?>(), It.IsAny<int?>(),
                MoleculeId, It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(true);
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    private BlueprintsModel BuildModel(int callerId)
    {
        var model = new BlueprintsModel(
            _db,
            Mock.Of<ICompanyLocalizationService>(),
            Mock.Of<IAuditLogService>(),
            NullLogger<BlueprintsModel>.Instance,
            Mock.Of<ITenantResolver>(),
            Mock.Of<IConcurrencyService>(),
            Mock.Of<IJobTypeService>(),
            Mock.Of<IShiftTypeCacheService>(),
            _grants.Object,
            new ShiftCategoryService(_db),
            Mock.Of<IShiftTypeUsageService>(),
            Mock.Of<Microsoft.Extensions.Localization.IStringLocalizer<ShiftManager.Resources.SharedResources>>(),
            Mock.Of<IShiftTypeEditPolicy>());
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, callerId.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test"))
        };
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private static JsonElement Body(IActionResult result) =>
        JsonDocument.Parse(JsonSerializer.Serialize(((JsonResult)result).Value)).RootElement;

    [Fact]
    public async Task Usage_NamesTheTabsThatShowTheCategory_InStripOrder()
    {
        var result = await BuildModel(Allowed).OnGetCheckCategoryUsageAsync(1);

        var body = Body(result);
        body.GetProperty("tabNames").EnumerateArray().Select(e => e.GetString()).Should().Equal("Geo", "Tacti");
    }

    [Fact]
    public async Task Usage_NeedsTheCategoryGrant_AndLeaksNothingToAManagerWithout()
    {
        var result = await BuildModel(Denied).OnGetCheckCategoryUsageAsync(1);

        ((JsonResult)result).StatusCode.Should().Be(403);
        Body(result).ToString().Should().NotContain("Geo").And.NotContain("tabNames");
    }

    [Fact]
    public async Task Usage_ForAnotherMoleculesCategory_IsRefusedEvenWithTheGrantOfThisOne()
    {
        var result = await BuildModel(Allowed).OnGetCheckCategoryUsageAsync(2);

        ((JsonResult)result).StatusCode.Should().Be(403);
        Body(result).ToString().Should().NotContain("Elsewhere");
    }

    [Fact]
    public async Task Delete_ACategoryUsedOnlyByTabs_NeedsTheConfirmation()
    {
        var model = BuildModel(Allowed);

        var unconfirmed = await model.OnPostDeleteCategoryAsync(1, confirmed: false);

        unconfirmed.Should().BeOfType<RedirectToPageResult>();
        model.TempData.Should().ContainKey("ErrorMessage");
        _db.ChangeTracker.Clear();
        (await _db.ShiftCategories.AnyAsync(c => c.Id == 1)).Should().BeTrue("nothing is deleted without the confirmation");

        var confirmed = await BuildModel(Allowed).OnPostDeleteCategoryAsync(1, confirmed: true);

        confirmed.Should().BeOfType<RedirectToPageResult>();
        _db.ChangeTracker.Clear();
        (await _db.ShiftCategories.AnyAsync(c => c.Id == 1)).Should().BeFalse();
    }

    [Fact]
    public void TheDeleteDialog_FillsTheTabNamesWithTextContent_NeverAsHtml()
    {
        var markup = CssTestHelpers.ReadRepoFile("Pages", "Owner", "Blueprints.cshtml");
        markup.Should().Contain("Blueprints_CategoryTabsNote").And.Contain("tabsText.textContent = catTabsNote.replace(");
        markup.Should().NotContain("tabsText.innerHTML", "tab names are user text");
    }
}
