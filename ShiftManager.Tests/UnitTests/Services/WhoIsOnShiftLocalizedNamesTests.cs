using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-12b (O4e): the who-is-on-shift widget named its shift types with <c>NameEn</c> or a private English
/// <c>FormatShiftName</c> (a Hebrew viewer read "Morning Shift"). The names now come from the company-localization chain,
/// once per shift type, in the viewer's language and for the viewer's desk. Real SQLite, real resolver, real resx strings.
/// </summary>
public sealed class WhoIsOnShiftLocalizedNamesTests : IAsyncLifetime
{
    private const int UserId = 1;
    private const int DeskId = 10;
    private const int MoleculeId = 100;
    private const int CustomId = 1;
    private const int StandardId = 2;

    private SqliteConnection _connection = null!;
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        await _connection.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.ShiftTypes.AddRange(
            new ShiftType
            {
                Id = CustomId, Key = "CUSTOM_MGR_MORNING", NameEn = "manager morning", NameHe = "אחמש בוקר",
                MoleculeId = MoleculeId, Scope = ShiftScope.Molecule, Start = new TimeOnly(6, 0), End = new TimeOnly(14, 0)
            },
            new ShiftType
            {
                Id = StandardId, Key = ShiftType.KEY_NIGHT, MoleculeId = MoleculeId, Scope = ShiftScope.Molecule,
                Start = new TimeOnly(22, 0), End = new TimeOnly(6, 0)
            });
        _db.Users.Add(new ShiftManager.Models.AppUser { Id = UserId, CompanyId = DeskId, Email = "a@t.mil", DisplayName = "Alice", IsActive = true });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private WhoIsOnShiftService Service(ICompanyLocalizationService names)
    {
        var grant = new Mock<IGrantService>();
        grant.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(It.IsAny<int>(), "ViewShifts")).ReturnsAsync(new List<int> { MoleculeId });
        return new WhoIsOnShiftService(_db, grant.Object, names, new PersonShiftWorld.PinnedDeskTenant(DeskId));
    }

    private async Task<string> CubeNameAsync(WhoIsOnShiftService svc, int shiftTypeId)
    {
        await svc.SaveSelectedShiftsAsync(UserId, new[] { shiftTypeId });
        return (await svc.BuildWhoIsOnShiftAsync(UserId)).Single().ShiftName;
    }

    [Fact]
    public async Task Cube_InHebrew_ACustomType_IsTheHebrewName()
    {
        using var he = UiCulture.Set("he-IL");

        (await CubeNameAsync(Service(ResxStringLocalizer.RealResolver(_db)), CustomId)).Should().Be("אחמש בוקר");
    }

    [Fact]
    public async Task Cube_InEnglish_ACustomType_IsTheEnglishName()
    {
        using var en = UiCulture.Set("en-US");

        (await CubeNameAsync(Service(ResxStringLocalizer.RealResolver(_db)), CustomId)).Should().Be("manager morning");
    }

    [Fact]
    public async Task Cube_InHebrew_AStandardType_ComesFromTheResx_NotThePrivateEnglishTable()
    {
        using var he = UiCulture.Set("he-IL");

        var name = await CubeNameAsync(Service(ResxStringLocalizer.RealResolver(_db)), StandardId);

        name.Should().Be(ResxStringLocalizer.Raw("ShiftType_NIGHT", "he-IL"));
        name.Should().NotBe("Night Shift");
    }

    [Fact]
    public async Task MonitorableTypes_InHebrew_AreHebrew()
    {
        using var he = UiCulture.Set("he-IL");

        var types = await Service(ResxStringLocalizer.RealResolver(_db)).GetMonitorableShiftTypesAsync(UserId);

        types.Single(t => t.ShiftTypeId == CustomId).Name.Should().Be("אחמש בוקר");
        types.Single(t => t.ShiftTypeId == StandardId).Name.Should().Be(ResxStringLocalizer.Raw("ShiftType_NIGHT", "he-IL"));
    }

    [Fact]
    public async Task EachShiftTypeIsResolvedOncePerRequest_ForTheViewersDesk()
    {
        using var he = UiCulture.Set("he-IL");
        var resolver = new ShiftNameResolverDouble();
        var svc = Service(resolver.Object);
        await svc.SaveSelectedShiftsAsync(UserId, new[] { CustomId, StandardId });

        var cubes = await svc.BuildWhoIsOnShiftAsync(UserId);

        cubes.Should().HaveCount(2);
        resolver.Calls.Should().HaveCount(2, "one resolution per selected shift type");
        resolver.Calls.Should().OnlyContain(c => c.CompanyId == DeskId && c.Culture == "he-IL");
    }
}
