using System.Security.Claims;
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
/// P0-01b: the Blueprints "create category" form and "rename category" call are the only writers of
/// <c>ShiftCategory.Color</c>, which the shift calendar pastes into inline styles (group colors) and the Blueprints
/// page into the category dot. Both handed the raw string to the service, which stored it trimmed. The service now
/// applies the strict <c>#RRGGBB</c> sanitizer, and these page-level tests prove it end to end through the real
/// handlers: an invalid color on CREATE is stored as no color (what the sibling ChoreTypes page does: no message, the
/// category is still created), a valid color is stored unchanged. R56 / M2: on RENAME an invalid, blank or null color
/// keeps the color the category already has (like the DutyTypes page); only a valid <c>#RRGGBB</c> changes it. Real
/// SQLite and the real <see cref="ShiftCategoryService"/>.
/// </summary>
public sealed class BlueprintsCategoryColorHandlerTests : IDisposable
{
    private const int CallerId = 42;
    private const int MoleculeId = 1;

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly ShiftCategoryService _categories;
    private readonly Mock<IGrantService> _grants = new();

    public BlueprintsCategoryColorHandlerTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        _db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        _db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        _db.Molecules.Add(new Molecule { Id = MoleculeId, AreaId = 1, Name = "M1", DisplayName = "M1" });
        _db.SaveChanges();

        _categories = new ShiftCategoryService(_db);
        _grants.Setup(g => g.HasGrantWithScopeAsync(CallerId, "ManageShiftCategories", It.IsAny<int?>(), It.IsAny<int?>(),
                MoleculeId, It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(true);
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    public static TheoryData<string> InvalidColors() => StoredColorPayloads.InvalidData();

    private BlueprintsModel BuildModel()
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
            _categories,
            Mock.Of<IShiftTypeUsageService>(),
            Mock.Of<Microsoft.Extensions.Localization.IStringLocalizer<ShiftManager.Resources.SharedResources>>(),
            Mock.Of<IShiftTypeEditPolicy>());

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, CallerId.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test"))
        };
        model.PageContext = new PageContext { HttpContext = httpContext };
        model.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());
        return model;
    }

    private async Task<string?> StoredColorAsync(string name)
    {
        _db.ChangeTracker.Clear();
        return (await _db.ShiftCategories.SingleAsync(c => c.Name == name)).Color;
    }

    // ---- create ----------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task CreateCategory_InvalidColor_StoresNoColor(string badColor)
    {
        var model = BuildModel();
        model.NewCategoryName = "Yekev";
        model.NewCategoryColor = badColor;

        var result = await model.OnPostCreateCategoryAsync(MoleculeId);

        result.Should().BeOfType<RedirectToPageResult>();
        model.TempData.Should().ContainKey("SuccessMessage", "an invalid color does not reject the category");
        (await StoredColorAsync("Yekev")).Should().BeNull("nothing but a strict #RRGGBB may reach the database");
    }

    [Theory]
    [InlineData("#A1B2C3", "#A1B2C3")]
    [InlineData("  #A1B2C3  ", "#A1B2C3")]
    [InlineData(null, null)]
    [InlineData("", null)]
    public async Task CreateCategory_ValidOrBlankColor_IsStoredAsBefore(string? input, string? expected)
    {
        var model = BuildModel();
        model.NewCategoryName = "Yekev";
        model.NewCategoryColor = input;

        await model.OnPostCreateCategoryAsync(MoleculeId);

        (await StoredColorAsync("Yekev")).Should().Be(expected);
    }

    // ---- rename ----------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task RenameCategory_InvalidColor_KeepsTheExistingColor(string badColor)
    {
        var existing = await _categories.CreateAsync(MoleculeId, "Yekev", "Yekev", "#112233");

        var result = await BuildModel().OnPostRenameCategoryAsync(
            new BlueprintsModel.RenameCategoryRequest { CategoryId = existing!.Id, Name = "Yekev", Color = badColor });

        result.Should().BeOfType<JsonResult>().Which.StatusCode.Should().BeNull("the rename itself succeeds (no 4xx)");
        (await StoredColorAsync("Yekev")).Should().Be("#112233", "an invalid color keeps the existing one, as the DutyTypes page does");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RenameCategory_BlankOrNullColor_KeepsTheExistingColor(string? blank)
    {
        var existing = await _categories.CreateAsync(MoleculeId, "Yekev", "Yekev", "#112233");

        await BuildModel().OnPostRenameCategoryAsync(
            new BlueprintsModel.RenameCategoryRequest { CategoryId = existing!.Id, Name = "Yekev", Color = blank });

        (await StoredColorAsync("Yekev")).Should().Be("#112233");
    }

    [Fact]
    public async Task RenameCategory_ValidColor_IsStoredUnchanged()
    {
        var existing = await _categories.CreateAsync(MoleculeId, "Yekev", "Yekev");

        await BuildModel().OnPostRenameCategoryAsync(
            new BlueprintsModel.RenameCategoryRequest { CategoryId = existing!.Id, Name = "Yekev", Color = "#A1B2C3" });

        (await StoredColorAsync("Yekev")).Should().Be("#A1B2C3");
    }

    [Fact]
    public async Task RenameCategory_ValidColor_ReplacesAnExistingDifferentColor()
    {
        var existing = await _categories.CreateAsync(MoleculeId, "Yekev", "Yekev", "#112233");

        await BuildModel().OnPostRenameCategoryAsync(
            new BlueprintsModel.RenameCategoryRequest { CategoryId = existing!.Id, Name = "Yekev", Color = " #A1B2C3 " });

        (await StoredColorAsync("Yekev")).Should().Be("#A1B2C3", "a valid color replaces the one the category already has, trimmed");
    }
}
