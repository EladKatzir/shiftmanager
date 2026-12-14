using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FX-6 (QA-02b1 D1 / L1-12, NT-35): a WORKFORCE molecule without job types draws its HOME / OFFLINE rows (they belong to the
/// molecule) but has no job-type calendar, so nothing can be annotated there - and the page said nothing about why. The hint
/// "no job types are configured for this molecule" was only in the row-less empty state. QA-02b1's X3 covered the row-less
/// case; this covers the case with rows.
/// <para>The decision is <see cref="ShiftsModel.ShowsNoJobTypesHint"/>, a pure rule next to <c>RendersRowlessGrid</c>. With the
/// annotation switch off the page's mode configuration is null, the rule says no, and the page is today's bytes.</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ShiftsNoJobTypesHintTests : IAsyncLifetime
{
    private const int Home7 = 970, Offline7 = 971;

    private readonly CalendarAnnotationWorld _world = W.Create();

    public ShiftsNoJobTypesHintTests(RazorPartialRenderer renderer) => _ = renderer;

    public async Task InitializeAsync()
    {
        await _world.SeedPersonasAsync();
        // Molecule 7 is a Workforce molecule with no job type; HOME and OFFLINE belong to the molecule (no job type).
        _world.Db.ShiftTypes.AddRange(
            new ShiftType
            {
                Id = Home7, Key = ShiftType.KEY_HOME, NameEn = "HOME-970", Scope = ShiftScope.Molecule, MoleculeId = W.Molecule7NoJobTypes,
                Start = new TimeOnly(0, 0), End = new TimeOnly(8, 0)
            },
            new ShiftType
            {
                Id = Offline7, Key = ShiftType.KEY_OFFLINE, NameEn = "OFFLINE-971", Scope = ShiftScope.Molecule, MoleculeId = W.Molecule7NoJobTypes,
                Start = new TimeOnly(1, 0), End = new TimeOnly(9, 0)
            });
        await _world.Db.SaveChangesAsync();
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    private static AnnotationConfig On => new() { Enabled = true };

    [Theory]
    [InlineData(true, 7, false, 0, true)]     // switch on, a molecule, Workforce, no job type offered: the hint
    [InlineData(false, 7, false, 0, false)]   // switch off (no mode configuration): today's page
    [InlineData(true, 7, false, 2, false)]    // the molecule has job types: the page offers them
    [InlineData(true, 7, true, 0, false)]     // a Tech molecule has no job-type calendar by design (keyed without one)
    [InlineData(true, null, false, 0, false)] // no molecule chosen: the "select a molecule" state, not this one
    public void TheRule_NeedsTheSwitch_AMolecule_NotTech_AndNoJobTypes(bool switchOn, int? moleculeId, bool tech, int jobTypes, bool expected)
    {
        ShiftsModel.ShowsNoJobTypesHint(switchOn ? On : null, moleculeId, tech, jobTypes).Should().Be(expected);
    }

    [Fact]
    public void TheRule_DoesNotDependOnEnabled_TheGridComponentRewritesThatFlagAfterThePageAskedTheRule()
    {
        ShiftsModel.ShowsNoJobTypesHint(new AnnotationConfig { Enabled = false }, 7, false, 0).Should().BeTrue();
    }

    [Fact]
    public async Task AWorkforceMoleculeWithoutJobTypes_ThatStillDrawsItsHomeAndOfflineRows_GetsTheHint()
    {
        using var page = new ShiftsPageKit(_world, W.POwner);

        var (model, config, drawn) = await page.RenderAsync(W.Molecule7NoJobTypes, jobTypeId: null);

        model.IsTechMolecule.Should().BeFalse();
        model.AvailableJobTypes.Should().BeEmpty();
        model.CalendarData.Rows.Should().NotBeEmpty("HOME and OFFLINE are rows of the molecule, so the empty state is not the one the page takes");
        drawn.Should().BeTrue();
        config?.ScopeKey.Should().BeNullOrEmpty("there is no calendar to annotate");
        ShiftsModel.ShowsNoJobTypesHint(config, model.MoleculeId, model.IsTechMolecule, model.AvailableJobTypes.Count)
            .Should().BeTrue("the rows are there and the reason nothing can be annotated is not (config {0}, molecule {1}, tech {2}, job types {3})",
                config is null ? "null" : $"Enabled={config.Enabled}", model.MoleculeId, model.IsTechMolecule, model.AvailableJobTypes.Count);
    }

    [Fact]
    public async Task WithTheSwitchOff_TheSamePage_ShowsNoHint()
    {
        using var page = new ShiftsPageKit(_world, W.POwner, switchOn: false);

        var (model, config, _) = await page.RenderAsync(W.Molecule7NoJobTypes, jobTypeId: null);

        config.Should().BeNull("the mode configuration is null while the switch is off");
        ShiftsModel.ShowsNoJobTypesHint(config, model.MoleculeId, model.IsTechMolecule, model.AvailableJobTypes.Count).Should().BeFalse();
    }

    [Fact]
    public async Task AMoleculeWithJobTypes_ShowsNoHint()
    {
        using var page = new ShiftsPageKit(_world, W.POwner);

        var (model, config, _) = await page.RenderAsync(W.Molecule1, W.Alhut);

        model.AvailableJobTypes.Should().NotBeEmpty();
        ShiftsModel.ShowsNoJobTypesHint(config, model.MoleculeId, model.IsTechMolecule, model.AvailableJobTypes.Count).Should().BeFalse();
    }

    [Fact]
    public void ThePage_CallsTheRule_AsACodeStatement_BeforeTheGrid_OfTheRowsBranch()
    {
        // A C# statement inside the code block writes nothing when the rule says no: the switch-off page is today's bytes.
        var page = CssTestHelpers.ReadRepoFile("Pages", "Calendar", "Shifts.cshtml").Replace("\r\n", "\n");
        var rows = page.IndexOf("@if (Model.CalendarData.Rows.Any())", StringComparison.Ordinal);
        rows.Should().BeGreaterThan(0);
        var call = page.IndexOf("if (ShiftManager.Pages.Calendar.ShiftsModel.ShowsNoJobTypesHint(modeConfig, Model.MoleculeId, Model.IsTechMolecule, Model.AvailableJobTypes.Count))", rows, StringComparison.Ordinal);
        var grid = page.IndexOf("@await Component.InvokeAsync(\"ExcelCalendarTable\", Model.CalendarData)", rows, StringComparison.Ordinal);
        call.Should().BeGreaterThan(rows);
        grid.Should().BeGreaterThan(call, "the hint is above the grid");
        page.Substring(call - 12, 12).Should().NotContain("@", "an `@if` in markup would write whitespace with the switch off");
        page.Substring(call, grid - call).Should().Contain("Localizer[\"Calendar_Empty_NoJobTypes\"]");
    }
}
