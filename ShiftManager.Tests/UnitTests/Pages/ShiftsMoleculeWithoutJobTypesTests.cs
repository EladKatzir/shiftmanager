using System.Xml.Linq;
using FluentAssertions;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// QA-02b1 gap X3 (NT-35): a WORKFORCE molecule without job types has no Shifts calendar, and the page says so. The server
/// decision is the whole of it: the page offers no job type (so <c>Shifts.cshtml</c> takes its "no job types are configured"
/// branch, <c>Calendar_Empty_NoJobTypes</c>, in both languages), builds no annotation scope (the page-level switch decision is
/// "unavailable": no scope key, no Free Text mode, no tech key — a Workforce molecule has no tech calendar), draws no grid
/// and reads no annotation. The browser case L1-12 proves the same on the rendered page.
/// Real SQLite, the real page model, mode configuration and grid component (<see cref="ShiftsPageKit"/>); Molecule 7 of the
/// <see cref="CalendarAnnotationWorld"/> is a Workforce molecule in an area (Area 2) that holds no job type.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ShiftsMoleculeWithoutJobTypesTests : IAsyncLifetime
{
    private readonly CalendarAnnotationWorld _world = W.Create();

    public ShiftsMoleculeWithoutJobTypesTests(RazorPartialRenderer renderer) => _ = renderer;

    public Task InitializeAsync() => _world.SeedPersonasAsync();

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task TheOwner_OnAWorkforceMoleculeWithoutJobTypes_GetsNoJobType_NoScope_NoGrid()
    {
        using var page = new ShiftsPageKit(_world, W.POwner);

        var (model, config, drawn) = await page.RenderAsync(W.Molecule7NoJobTypes, jobTypeId: null);

        model.MoleculeId.Should().Be(W.Molecule7NoJobTypes);
        model.IsTechMolecule.Should().BeFalse("Molecule 7 is a Workforce molecule");
        model.AvailableJobTypes.Should().BeEmpty("the page's hint branch is taken when no job type is offered");
        model.JobTypeId.Should().BeNull();
        model.SelectedJobType.Should().BeNull();
        model.CalendarData.Rows.Should().BeEmpty();
        config?.ScopeKey.Should().BeNullOrEmpty("there is no calendar to annotate: no 'shifts:7:tech' either");
        (config?.FreeTextModeAvailable ?? false).Should().BeFalse();
        ShiftsModel.RendersRowlessGrid(model.CalendarData, config).Should().BeFalse("no scope, so no header grid");
        drawn.Should().BeFalse();
        model.CalendarData.Annotations.Should().BeNull("nothing is read for a calendar that does not exist");
    }

    [Fact]
    public async Task ThePageWithoutJobTypes_ReadsNoAnnotation()
    {
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(_world, W.POwner, interceptor: counter);

        await page.RenderAsync(W.Molecule7NoJobTypes, jobTypeId: null);

        counter.AnnotationContentCommands.Should().BeEmpty("no scope is resolved for a molecule without job types");
    }

    [Fact]
    public void TheHintText_ExistsInBothLanguages()
    {
        var root = CssTestHelpers.LocateRepoRoot();
        foreach (var file in new[] { "SharedResources.resx", "SharedResources.he-IL.resx" })
        {
            var doc = XDocument.Load(Path.Combine(root, "Resources", file));
            var value = doc.Descendants("data")
                .Where(d => (string?)d.Attribute("name") == "Calendar_Empty_NoJobTypes")
                .Select(d => d.Element("value")?.Value)
                .SingleOrDefault();
            value.Should().NotBeNullOrWhiteSpace("{0} carries the hint the page shows", file);
        }
    }
}
