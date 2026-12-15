using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Extensions;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Extensions;

/// <summary>
/// PT-12b follow-up (browser finding): <c>/Owner/Programs</c> and <c>/Owner/MasterPrograms</c> name shift types with
/// <see cref="ShiftTypeExtensions.GetDisplayNameAsync"/>, whose chain skipped the <c>ShiftType_{Key}</c> and raw-key resx
/// lookups of the PT-12b resolver, so the owner's "After (AM)" / "After (PM)" (Q19 b) never reached those pages: they showed the
/// row's seeded NameEn "After" (HOME_AM and HOME_PM alike). The extension now uses the SAME chain as
/// <c>ICompanyLocalizationService.ResolveShiftTypeNameAsync</c> (with the desk resolver) or, without a resolver, its
/// resource-only part (<c>ShiftTypeNames.FromResources</c>). Real SQLite, real resx files, the real resolver.
/// </summary>
public sealed class ShiftTypeDisplayNameChainTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private AppDbContext _db = null!;
    private readonly ResxStringLocalizer _localizer = new();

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
    private static ShiftType Seeded(string key, string nameEn, string nameHe, string? nameKey = null) => new()
    {
        Key = key, NameEn = nameEn, NameHe = nameHe, NameKey = nameKey, Scope = ShiftScope.Molecule, MoleculeId = 1,
        Start = new TimeOnly(0, 0), End = new TimeOnly(13, 0)
    };

    /// <summary>What the Programs pages call: the localizer, the desk resolver and the viewed desk id.</summary>
    private async Task<string> PageNameAsync(ShiftType type, string culture)
    {
        using var _ = UiCulture.Set(culture);
        return await type.GetDisplayNameAsync(_localizer, ResxStringLocalizer.RealResolver(_db), companyId: 1);
    }

    /// <summary>The same call without a resolver (the helper's own optional parameter).</summary>
    private async Task<string> ResourceOnlyNameAsync(ShiftType type, string culture)
    {
        using var _ = UiCulture.Set(culture);
        return await type.GetDisplayNameAsync(_localizer);
    }

    [Fact]
    public async Task HomeAm_AndHomePm_AreToldApart_InHebrew_OnThePage()
    {
        (await PageNameAsync(Seeded(ShiftType.KEY_HOME_AM, "After", "אפטר"), "he-IL")).Should().Be("אפטר (בוקר)");
        (await PageNameAsync(Seeded(ShiftType.KEY_HOME_PM, "After", "אפטר"), "he-IL")).Should().Be("אפטר (ערב)");
    }

    [Fact]
    public async Task HomeAm_AndHomePm_AreToldApart_InEnglish_OnThePage()
    {
        (await PageNameAsync(Seeded(ShiftType.KEY_HOME_AM, "After", "אפטר"), "en-US")).Should().Be("After (AM)");
        (await PageNameAsync(Seeded(ShiftType.KEY_HOME_PM, "After", "אפטר"), "en-US")).Should().Be("After (PM)");
    }

    [Fact]
    public async Task HomeAm_AndHomePm_AreToldApart_WithoutAResolver_Too()
    {
        (await ResourceOnlyNameAsync(Seeded(ShiftType.KEY_HOME_AM, "After", "אפטר"), "en-US")).Should().Be("After (AM)");
        (await ResourceOnlyNameAsync(Seeded(ShiftType.KEY_HOME_PM, "After", "אפטר"), "he-IL")).Should().Be("אפטר (ערב)");
    }

    [Fact]
    public async Task ADeskOverrideOfTheRawKey_Wins_AsInTheResolver()
    {
        _db.CompanyLocalizationOverrides.Add(new CompanyLocalizationOverride
        {
            CompanyId = 1, Culture = "he-IL", ResourceKey = ShiftType.KEY_HOME_AM, OverrideValue = "בוקר חופשי"
        });
        await _db.SaveChangesAsync();

        (await PageNameAsync(Seeded(ShiftType.KEY_HOME_AM, "After", "אפטר"), "he-IL")).Should().Be("בוקר חופשי");
    }

    [Fact]
    public async Task ADeskOverrideOfTheNameKey_StillWins()
    {
        _db.CompanyLocalizationOverrides.Add(new CompanyLocalizationOverride
        {
            CompanyId = 1, Culture = "en-US", ResourceKey = "ShiftType_CUSTOM_X_Name", OverrideValue = "Desk wording"
        });
        await _db.SaveChangesAsync();

        (await PageNameAsync(Seeded("CUSTOM_X", "Custom X", "מותאם", nameKey: "ShiftType_CUSTOM_X_Name"), "en-US")).Should().Be("Desk wording");
    }

    [Fact]
    public async Task ABuiltInTypeWithANameKey_KeepsItsNameKeyResx()
    {
        var morning = Seeded("MORNING", "Morning Shift", "משמרת בוקר", nameKey: "ShiftType_MORNING_Name");

        (await PageNameAsync(morning, "he-IL")).Should().Be(ResxStringLocalizer.Raw("ShiftType_MORNING_Name", "he-IL"));
        (await PageNameAsync(morning, "en-US")).Should().Be(ResxStringLocalizer.Raw("ShiftType_MORNING_Name", "en-US"));
    }

    [Fact]
    public async Task ACustomType_WithNoResx_UsesItsOwnNameForTheUiLanguage()
    {
        var custom = Seeded("CUSTOM_NORTH", "North Watch", "משמר צפון");

        (await PageNameAsync(custom, "he-IL")).Should().Be("משמר צפון");
        (await PageNameAsync(custom, "en-US")).Should().Be("North Watch");
        (await ResourceOnlyNameAsync(custom, "he-IL")).Should().Be("משמר צפון");
    }

    [Fact]
    public async Task FullDayHome_KeepsItsOwnNames()
    {
        var home = Seeded(ShiftType.KEY_HOME, "Home", "בית");

        (await PageNameAsync(home, "he-IL")).Should().Be("בית");
        (await PageNameAsync(home, "en-US")).Should().Be("Home");
    }
}
