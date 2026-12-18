using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.TabsEditorKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11, C1 gap 6 (the owner confirmed: keep). Whoever works in a desk of molecule Y can manage Y's tabs even when the
/// ManageCalendarTabs grant covers only molecule X (<c>Index.cshtml.cs</c> adds the own molecule to the accessible set, "mirrors
/// ChoreTypes"). This guard pins that CURRENT behaviour so a later change cannot drop it unnoticed; it passes before any C1 code.
/// </summary>
public sealed class ShiftTabOwnMoleculeGuardTests : IAsyncLifetime
{
    private K _kit = null!;

    public async Task InitializeAsync() => _kit = await K.CreateAsync();

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    [Fact]
    public async Task AGrantForMoleculeXOnly_StillListsTheOwnMoleculeY_AndSelectsItByDefault()
    {
        // The grant covers M3 (X); the signed-in user works in desk D1, a desk of M1 (Y).
        var page = _kit.Page(new[] { K.M3 }, ownDesk: K.D1);

        await page.OnGetAsync();

        page.AvailableMolecules.Select(m => m.Id).Should().BeEquivalentTo(new[] { K.M1, K.M3 }, "X from the grant, Y from the own desk");
        page.MoleculeId.Should().Be(K.M1, "with two to pick from, the page opens on the own molecule");
    }

    [Fact]
    public async Task AGrantForMoleculeXOnly_StillAllowsAPostForTheOwnMoleculeY()
    {
        var page = _kit.Page(new[] { K.M3 }, ownDesk: K.D1);
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;
        page.NameEn = "Own";
        page.NameHe = "שלי";

        await page.OnPostCreateAsync();

        page.TempData.ContainsKey("ErrorMessage").Should().BeFalse("the own molecule is always manageable");
        (await _kit.TabsAsync(K.M1, K.J10)).Should().ContainSingle();
    }
}
