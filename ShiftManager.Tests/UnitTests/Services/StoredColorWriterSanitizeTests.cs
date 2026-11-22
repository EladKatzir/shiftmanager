using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// P0-01b: the shift-category, chore-category and chore-type colors reach the calendar (row/group colors, legends) as
/// an inline <c>style</c>. The ChoreTypes admin page already sanitized before calling its services, but the services
/// stored any trimmed string (and the Blueprints shift-category handlers pass the raw request value straight through),
/// so a future caller, or the Blueprints page, could store CSS. <see cref="ShiftCategoryService"/>,
/// <see cref="ChoreCategoryService"/> and <see cref="ChoreTypeService"/> now apply the strict <c>#RRGGBB</c> sanitizer
/// (<see cref="ColorUtilities.SanitizeHexColor"/>) on create and on rename/update: an invalid color becomes "no color"
/// (null), exactly what the already-sanitizing ChoreTypes page and <see cref="ShiftTabService"/> do. Real SQLite, so
/// what is asserted is what a re-read from the database returns.
/// </summary>
public sealed class StoredColorWriterSanitizeTests
{
    private static async Task SeedHierarchyAsync(SqliteDbContextFixture f)
    {
        f.Db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        f.Db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        f.Db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1" });
        f.Db.Companies.Add(new Company { Id = 1, Name = "Co1", Slug = "co1", MoleculeId = 1 });
        // ChoreType.CreatedByUserId is a foreign key to AppUser.
        f.Db.Users.Add(new AppUser { Id = 1, Email = "admin@test.com", DisplayName = "Admin", CompanyId = 1, IsActive = true, Role = UserRole.Manager });
        await f.Db.SaveChangesAsync();
    }

    public static TheoryData<string> InvalidColors() => StoredColorPayloads.InvalidData();

    // ---- ShiftCategoryService (the Blueprints page's writer) ----------------------------------------------

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task ShiftCategory_Create_InvalidColor_IsStoredAsNull(string badColor)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftCategoryService(f.Db);

        var created = await svc.CreateAsync(1, "Yekev", "Yekev", badColor);

        created.Should().NotBeNull("an invalid color must not reject the category, only drop the color");
        f.Db.ChangeTracker.Clear();
        (await svc.GetCategoryAsync(created!.Id))!.Color.Should().BeNull("nothing but a strict #RRGGBB may reach the database");
    }

    [Theory]
    [InlineData("#A1B2C3", "#A1B2C3")]
    [InlineData("#a1b2c3", "#a1b2c3")]
    [InlineData("  #A1B2C3  ", "#A1B2C3")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    public async Task ShiftCategory_Create_ValidOrBlankColor_IsStoredAsBefore(string? input, string? expected)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftCategoryService(f.Db);

        var created = await svc.CreateAsync(1, "Yekev", "Yekev", input);

        f.Db.ChangeTracker.Clear();
        (await svc.GetCategoryAsync(created!.Id))!.Color.Should().Be(expected);
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task ShiftCategory_Rename_InvalidColor_ClearsTheColor(string badColor)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftCategoryService(f.Db);
        var created = await svc.CreateAsync(1, "Yekev", "Yekev", "#112233");

        (await svc.RenameAsync(created!.Id, "Yekev", "Yekev", badColor)).Should().BeTrue("an invalid color must not reject the rename");

        f.Db.ChangeTracker.Clear();
        (await svc.GetCategoryAsync(created.Id))!.Color.Should().BeNull("an invalid color is stored as no color, as the ChoreTypes page does");
    }

    [Fact]
    public async Task ShiftCategory_Rename_ValidColor_IsStoredTrimmed()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftCategoryService(f.Db);
        var created = await svc.CreateAsync(1, "Yekev", "Yekev");

        (await svc.RenameAsync(created!.Id, "Yekev 2", "Yekev 2", " #A1B2C3 ")).Should().BeTrue();

        f.Db.ChangeTracker.Clear();
        (await svc.GetCategoryAsync(created.Id))!.Color.Should().Be("#A1B2C3");
    }

    // ---- ChoreCategoryService ------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task ChoreCategory_Create_InvalidColor_IsStoredAsNull(string badColor)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ChoreCategoryService(f.Db);

        var created = await svc.CreateAsync(1, "Physical", "Physical", badColor);

        created.Should().NotBeNull();
        f.Db.ChangeTracker.Clear();
        (await svc.GetCategoryAsync(created!.Id))!.Color.Should().BeNull();
    }

    [Theory]
    [InlineData("#A1B2C3", "#A1B2C3")]
    [InlineData("  #A1B2C3  ", "#A1B2C3")]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    public async Task ChoreCategory_Create_ValidOrBlankColor_IsStoredAsBefore(string? input, string? expected)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ChoreCategoryService(f.Db);

        var created = await svc.CreateAsync(1, "Physical", "Physical", input);

        f.Db.ChangeTracker.Clear();
        (await svc.GetCategoryAsync(created!.Id))!.Color.Should().Be(expected);
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task ChoreCategory_Rename_InvalidColor_ClearsTheColor(string badColor)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ChoreCategoryService(f.Db);
        var created = await svc.CreateAsync(1, "Physical", "Physical", "#112233");

        (await svc.RenameAsync(created!.Id, "Physical", "Physical", badColor)).Should().BeTrue();

        f.Db.ChangeTracker.Clear();
        (await svc.GetCategoryAsync(created.Id))!.Color.Should().BeNull();
    }

    [Fact]
    public async Task ChoreCategory_Rename_ValidColor_IsStoredTrimmed()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ChoreCategoryService(f.Db);
        var created = await svc.CreateAsync(1, "Physical", "Physical");

        (await svc.RenameAsync(created!.Id, "Manual", "Manual", " #A1B2C3 ")).Should().BeTrue();

        f.Db.ChangeTracker.Clear();
        (await svc.GetCategoryAsync(created.Id))!.Color.Should().Be("#A1B2C3");
    }

    // ---- ChoreTypeService ----------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task ChoreType_Create_InvalidColor_IsStoredAsNull(string badColor)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ChoreTypeService(f.Db);

        var created = await svc.CreateAsync(1, "Cleaning", "Cleaning", badColor, userId: 1);

        f.Db.ChangeTracker.Clear();
        (await svc.GetByIdAsync(created.Id))!.Color.Should().BeNull("nothing but a strict #RRGGBB may reach the database");
    }

    [Theory]
    [InlineData("#A1B2C3", "#A1B2C3")]
    [InlineData("  #A1B2C3  ", "#A1B2C3")]
    [InlineData(null, null)]
    public async Task ChoreType_Create_ValidOrNullColor_IsStoredAsBefore(string? input, string? expected)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ChoreTypeService(f.Db);

        var created = await svc.CreateAsync(1, "Cleaning", "Cleaning", input, userId: 1);

        f.Db.ChangeTracker.Clear();
        (await svc.GetByIdAsync(created.Id))!.Color.Should().Be(expected);
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task ChoreType_Update_InvalidColor_ClearsTheColor(string badColor)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ChoreTypeService(f.Db);
        var created = await svc.CreateAsync(1, "Cleaning", "Cleaning", "#112233", userId: 1);

        await svc.UpdateAsync(created.Id, "Cleaning", badColor, sortOrder: 1);

        f.Db.ChangeTracker.Clear();
        (await svc.GetByIdAsync(created.Id))!.Color.Should().BeNull("an invalid color is stored as no color, as the ChoreTypes page does");
    }

    [Fact]
    public async Task ChoreType_Update_ValidColor_IsStoredTrimmed()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ChoreTypeService(f.Db);
        var created = await svc.CreateAsync(1, "Cleaning", "Cleaning", null, userId: 1);

        await svc.UpdateAsync(created.Id, "Cleaning", " #A1B2C3 ", sortOrder: 1);

        f.Db.ChangeTracker.Clear();
        (await svc.GetByIdAsync(created.Id))!.Color.Should().Be("#A1B2C3");
    }
}
