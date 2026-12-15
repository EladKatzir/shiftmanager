using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-12b / Q19 (b): the two partial-day "after" presence types, HOME_AM (00:00-13:00) and HOME_PM (16:00-23:59), were both
/// seeded NameEn "After" / NameHe "אפטר", so a Hebrew calendar showed the same word for both. The owner's wording:
/// "אפטר (בוקר)" / "אפטר (ערב)" and "After (AM)" / "After (PM)". The names are resx entries <c>ShiftType_HOME_AM</c> and
/// <c>ShiftType_HOME_PM</c>, which the resolver reads before a row's own NameEn/NameHe, so the rows already in a database
/// show them with no data repair. HOME (the full rotation day) keeps its own names. Real SQLite, the real resolver.
/// </summary>
public sealed class ShiftTypeAfterNamesTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        await _connection.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    /// <summary>The row exactly as HomeTypeService / HomeMaterialiserService have always seeded it.</summary>
    private static ShiftType Seeded(string key, string nameEn, string nameHe) => new()
    {
        Key = key, NameEn = nameEn, NameHe = nameHe, Scope = ShiftScope.Molecule, MoleculeId = 1,
        Start = new TimeOnly(0, 0), End = new TimeOnly(23, 59)
    };

    private async Task<string> NameAsync(ShiftType type, string culture)
    {
        using var _ = UiCulture.Set(culture);
        return await ResxStringLocalizer.RealResolver(_db).ResolveShiftTypeNameAsync(type, companyId: 1, culture);
    }

    [Fact]
    public async Task HomeAm_AndHomePm_AreToldApart_InHebrew()
    {
        var am = Seeded(ShiftType.KEY_HOME_AM, "After", "אפטר");
        var pm = Seeded(ShiftType.KEY_HOME_PM, "After", "אפטר");

        (await NameAsync(am, "he-IL")).Should().Be("אפטר (בוקר)");
        (await NameAsync(pm, "he-IL")).Should().Be("אפטר (ערב)");
    }

    [Fact]
    public async Task HomeAm_AndHomePm_AreToldApart_InEnglish()
    {
        var am = Seeded(ShiftType.KEY_HOME_AM, "After", "אפטר");
        var pm = Seeded(ShiftType.KEY_HOME_PM, "After", "אפטר");

        (await NameAsync(am, "en-US")).Should().Be("After (AM)");
        (await NameAsync(pm, "en-US")).Should().Be("After (PM)");
    }

    [Fact]
    public async Task FullDayHome_KeepsItsOwnNames()
    {
        var home = Seeded(ShiftType.KEY_HOME, "Home", "בית");

        (await NameAsync(home, "he-IL")).Should().Be("בית");
        (await NameAsync(home, "en-US")).Should().Be("Home");
    }

    [Fact]
    public async Task ADeskOverride_StillWinsOverTheResx()
    {
        _db.CompanyLocalizationOverrides.Add(new CompanyLocalizationOverride
        {
            CompanyId = 1, Culture = "he-IL", ResourceKey = ShiftType.KEY_HOME_AM, OverrideValue = "בוקר חופשי"
        });
        await _db.SaveChangesAsync();

        (await NameAsync(Seeded(ShiftType.KEY_HOME_AM, "After", "אפטר"), "he-IL")).Should().Be("בוקר חופשי");
    }

    [Theory]
    [InlineData("ShiftType_HOME_AM")]
    [InlineData("ShiftType_HOME_PM")]
    public void TheKeys_AreInBothResxFiles_WithTheOwnersWording(string key)
    {
        var (en, he) = key.EndsWith("AM", StringComparison.Ordinal) ? ("After (AM)", "אפטר (בוקר)") : ("After (PM)", "אפטר (ערב)");

        ResxStringLocalizer.Raw(key, "en-US").Should().Be(en);
        ResxStringLocalizer.Raw(key, "he-IL").Should().Be(he);
    }
}
