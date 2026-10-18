using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// P0-01 (SEC-09 / DEF-TABCSS): <c>ShiftTab.Color</c> is rendered into <c>style="background:..."</c> on the calendar's
/// tab strip. The Tabs admin page sanitizes before calling the service, but the service itself stored any trimmed
/// string, so a future caller (or a value stored earlier) could reach CSS. <see cref="ShiftTabService"/> now applies
/// the same strict <c>#RRGGBB</c> sanitizer (<see cref="ColorUtilities.SanitizeHexColor"/>) on create and rename:
/// an invalid colour becomes "no colour" (null), exactly what the admin page already did.
/// </summary>
public sealed class ShiftTabColorSanitizeTests
{
    private static async Task SeedHierarchyAsync(SqliteDbContextFixture f)
    {
        f.Db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        f.Db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        f.Db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1" });
        f.Db.JobTypes.Add(new JobType { Id = 10, AreaId = 1, Name = "Alhut" });
        await f.Db.SaveChangesAsync();
    }

    // Sad paths from the brief: ';', '}', 'url(', quotes, Hebrew, and not-strict-hex values.
    public static TheoryData<string> InvalidColors() => new()
    {
        "red;x",
        "red; outline: 4px dashed #ff0000",
        "#112233; outline: 4px dashed red",
        "}",
        "red}body{display:none",
        "url(https://example.invalid/x.png)",
        "\"quoted\"",
        "'quoted'",
        "אדום; צבע",
        "#12345",
        "#1234567",
        "#fff",
        "red",
    };

    // ---- CreateAsync ---------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task Create_InvalidColor_IsStoredAsNull(string badColor)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);

        var created = await svc.CreateAsync(1, 10, "Geo", "גאו", badColor);

        created.Should().NotBeNull("an invalid colour must not reject the tab, only drop the colour");
        created!.Color.Should().BeNull();
        f.Db.ChangeTracker.Clear();
        (await svc.GetTabAsync(created.Id))!.Color.Should().BeNull("nothing but a strict #RRGGBB may reach the database");
    }

    [Fact]
    public async Task Create_ValidHex_IsStored()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);

        var created = await svc.CreateAsync(1, 10, "Geo", "גאו", "#A1B2C3");

        created!.Color.Should().Be("#A1B2C3");
        f.Db.ChangeTracker.Clear();
        (await svc.GetTabAsync(created.Id))!.Color.Should().Be("#A1B2C3");
    }

    [Fact]
    public async Task Create_ValidHexWithSurroundingWhitespace_IsStoredTrimmed()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);

        var created = await svc.CreateAsync(1, 10, "Geo", "גאו", "  #a1b2c3 ");

        created!.Color.Should().Be("#a1b2c3");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Create_NoColor_IsStoredAsNull(string? color)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);

        var created = await svc.CreateAsync(1, 10, "Geo", "גאו", color);

        created!.Color.Should().BeNull();
    }

    // ---- RenameAsync ---------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task Rename_InvalidColor_IsStoredAsNull_AndClearsAnEarlierValidColor(string badColor)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);
        var tab = (await svc.CreateAsync(1, 10, "Geo", "גאו", "#112233"))!;

        var ok = await svc.RenameAsync(tab.Id, "Geo2", "גאו2", badColor, prioritizeCompanyUsers: true);

        ok.Should().BeTrue("an invalid colour must not reject the rename, only drop the colour");
        f.Db.ChangeTracker.Clear();
        (await svc.GetTabAsync(tab.Id))!.Color.Should().BeNull();
    }

    [Fact]
    public async Task Rename_ValidHex_IsStored()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);
        var tab = (await svc.CreateAsync(1, 10, "Geo", "גאו"))!;

        (await svc.RenameAsync(tab.Id, "Geo", "גאו", "#A1B2C3", true)).Should().BeTrue();

        f.Db.ChangeTracker.Clear();
        (await svc.GetTabAsync(tab.Id))!.Color.Should().Be("#A1B2C3");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Rename_NoColor_ClearsTheColor(string? color)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);
        var tab = (await svc.CreateAsync(1, 10, "Geo", "גאו", "#112233"))!;

        (await svc.RenameAsync(tab.Id, "Geo", "גאו", color, true)).Should().BeTrue();

        f.Db.ChangeTracker.Clear();
        (await svc.GetTabAsync(tab.Id))!.Color.Should().BeNull();
    }

    [Fact]
    public async Task Rename_LegacyNonHexColorAlreadyStored_RendersWithoutColor_AndRenameStillSucceeds()
    {
        // A value stored before the sanitizer existed (or by a direct DB write) is read back as-is; renaming the tab
        // with the legacy value echoed back (as the admin form's hidden/prefilled field would) must not re-store it.
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);
        var tab = (await svc.CreateAsync(1, 10, "Geo", "גאו"))!;
        tab.Color = "red;outline:4px dashed";   // legacy / injected value written behind the service's back
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();

        var legacy = await svc.GetTabAsync(tab.Id);
        (await svc.RenameAsync(tab.Id, "Geo2", "גאו2", legacy!.Color, true)).Should().BeTrue();

        f.Db.ChangeTracker.Clear();
        (await svc.GetTabAsync(tab.Id))!.Color.Should().BeNull();
    }
}
