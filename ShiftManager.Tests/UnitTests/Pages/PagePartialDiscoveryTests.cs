using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-01b: the sinks of <c>OnCall</c>, <c>Chores</c>, <c>Admin/Config</c>, <c>Blueprints</c>, <c>DutyTypes</c> and
/// <c>JobTypes</c> live in page-local partials that those pages call with a bare name
/// (<c>Html.PartialAsync("_X", ...)</c>). The pages cannot be rendered in a unit test (<c>_Layout</c>), and the render
/// tests address each partial by its full path, so nothing else proves the pages can actually FIND them at run time.
/// This asks the app's real view engine, from inside each calling page, and includes three negative controls so the probe
/// cannot pass vacuously (a partial in a sibling folder is not reachable).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class PagePartialDiscoveryTests
{
    private readonly RazorPartialRenderer _renderer;

    public PagePartialDiscoveryTests(RazorPartialRenderer renderer) => _renderer = renderer;

    [Theory]
    [InlineData("/Admin/Organization/DutyTypes/Index", "_ColorSwatch")]   // from the parent folder
    [InlineData("/Admin/Organization/JobTypes/Index", "_ColorSwatch")]    // from the parent folder
    [InlineData("/Calendar/OnCall", "_OnCallLegendItem")]                 // same folder
    [InlineData("/Calendar/Chores", "_ChoreLegendItem")]
    [InlineData("/Admin/Config", "_OnDutyTypeConfigItem")]
    [InlineData("/Owner/Blueprints", "_ShiftCategoryRow")]
    public void ThePageFindsItsPartial(string page, string partial)
        => _renderer.CanFindPartialFrom(page, partial).Should().BeTrue($"{page} calls Html.PartialAsync(\"{partial}\", ...)");

    [Theory]
    [InlineData("/Admin/Config", "_ColorSwatch")]            // /Admin is above /Admin/Organization, not beside it
    [InlineData("/Calendar/OnCall", "_ColorSwatch")]
    [InlineData("/Owner/Blueprints", "_ChoreLegendItem")]    // a partial of another folder
    public void ANegativeControl_IsNotFound(string page, string partial)
        => _renderer.CanFindPartialFrom(page, partial).Should().BeFalse($"{partial} is not reachable from {page}");
}
