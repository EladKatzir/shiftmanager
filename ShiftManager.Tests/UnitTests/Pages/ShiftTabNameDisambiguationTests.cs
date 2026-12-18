using FluentAssertions;
using ShiftManager.Models.Support;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.TabsEditorKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11, C1 gap 9: two shift types with the same name looked identical in the Tabs editor (the checklist and the chips). A desk's
/// own custom type now carries its desk after the name, and an area-wide type of ANOTHER molecule carries the word "Area"; a
/// molecule-scoped type keeps the plain name. World: a desk type "Night" of desk D1, a molecule type "Night" of M1 and an
/// area-wide "Night" created in M2. Real resx strings.
/// </summary>
public sealed class ShiftTabNameDisambiguationTests : IAsyncLifetime
{
    private const int DeskNight = 410, MoleculeNight = 411, AreaNight = 412;

    private K _kit = null!;

    public async Task InitializeAsync()
    {
        _kit = await K.CreateAsync();
        _kit.Db.ShiftTypes.AddRange(
            K.Type(DeskNight, "CUSTOM_NIGHT_D1", K.M1, K.J10, "Night", "לילה", ShiftScope.Company, companyId: K.D1),
            K.Type(MoleculeNight, "CUSTOM_NIGHT_M1", K.M1, K.J10, "Night", "לילה", ShiftScope.Molecule),
            K.Type(AreaNight, "CUSTOM_NIGHT_AREA", K.M2, K.J10, "Night", "לילה", ShiftScope.Area, areaId: K.Area1));
        var desk = _kit.Db.Companies.Single(c => c.Id == K.D1);
        desk.NameHe = "דסק אחד";
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    private async Task<Dictionary<int, string>> NamesAsync()
    {
        var page = _kit.Page(new[] { K.M1 }, localizer: new ResxStringLocalizer());
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;
        await page.OnGetAsync();
        return page.ScopeShiftTypes.ToDictionary(s => s.Id, s => s.Name);
    }

    [Fact]
    public async Task ADeskType_CarriesItsDesk()
    {
        using var _ = UiCulture.Set("en-US");

        (await NamesAsync())[DeskNight].Should().Be("Night — DeskOne");
    }

    [Fact]
    public async Task AnAreaTypeOfAnotherMolecule_CarriesTheWordArea()
    {
        using var _ = UiCulture.Set("en-US");

        (await NamesAsync())[AreaNight].Should().Be("Night — Area");
    }

    [Fact]
    public async Task AMoleculeType_KeepsItsPlainName()
    {
        using var _ = UiCulture.Set("en-US");

        var names = await NamesAsync();

        names[MoleculeNight].Should().Be("Night");
        names[K.Morning].Should().Be("Morning", "every other type is untouched");
    }

    [Fact]
    public async Task InHebrew_TheSuffixesAreHebrew()
    {
        using var _ = UiCulture.Set("he-IL");

        var names = await NamesAsync();

        names[DeskNight].Should().Be("לילה — דסק אחד");
        names[AreaNight].Should().Be("לילה — אזור");
        names[MoleculeNight].Should().Be("לילה");
    }
}
