using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-01b, render level, for the page sinks that paste a stored color into an inline <c>style</c>: the On-Call legend
/// dot, the Chores legend dot, the Admin/Config custom-type row (icon color and badge background) and the Blueprints
/// category dot. Each sink lives in a small page-local partial (moved verbatim out of its page, which cannot be
/// rendered without <c>_Layout</c>), rendered here through the P0-10 <see cref="RazorPartialRenderer"/>.
///
/// Anything that is not a strict <c>#RRGGBB</c> must produce the sink's existing fallback: the default color where the
/// sink already had one (Chores <c>#6B7280</c>, Blueprints <c>#888</c>), otherwise no inline color at all. A legitimate
/// color keeps the exact pre-change style string, which these tests pin.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class StoredColorSinkRenderTests
{
    private const string OnCallLegendItem = "~/Pages/Calendar/_OnCallLegendItem.cshtml";
    private const string ChoreLegendItem = "~/Pages/Calendar/_ChoreLegendItem.cshtml";
    private const string OnDutyTypeConfigItem = "~/Pages/Admin/_OnDutyTypeConfigItem.cshtml";
    private const string ShiftCategoryRow = "~/Pages/Owner/_ShiftCategoryRow.cshtml";

    private const string BlueprintsDotBase =
        "display:inline-block; width:12px; height:12px; border-radius:50%; margin-inline-end:6px; vertical-align:middle; background:";

    private readonly RazorPartialRenderer _renderer;

    public StoredColorSinkRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public static TheoryData<string> InvalidColors() => StoredColorPayloads.InvalidData();

    // ---- readers ----------------------------------------------------------------------------------------------

    /// <summary>The opening tag of the first element whose class attribute starts with <paramref name="classStart"/>.</summary>
    private static string OpeningTag(string html, string classStart)
    {
        var m = Regex.Match(html, "<[a-z]+\\s[^>]*?class=\"" + Regex.Escape(classStart) + "[^\"]*\"[^>]*>", RegexOptions.Singleline);
        m.Success.Should().BeTrue($"the markup has an element with class \"{classStart}\"");
        return m.Value;
    }

    /// <summary>The decoded <c>style</c> of a tag, whitespace runs collapsed, or null when the tag has no style attribute.</summary>
    private static string? StyleOf(string tag)
    {
        var m = Regex.Match(tag, "\\sstyle=\"([^\"]*)\"", RegexOptions.Singleline);
        return m.Success ? Regex.Replace(DecodeEntities(m.Groups[1].Value), "\\s+", " ").Trim() : null;
    }

    private static string DecodeEntities(string s) => WebUtility.HtmlDecode(s);

    // ---- builders ---------------------------------------------------------------------------------------------

    private static OnCallModel.DutyTypeInfo DutyType(string color) =>
        new() { TypeValue = 3, Name = "Hakam", Icon = "shield", Color = color };

    private static OnDutyTypeConfig CustomType(string color) =>
        new() { Id = 9, TypeValue = 5, NameEn = "Guard", NameHe = "שומר", Icon = "shield", Color = color };

    private static ChoresModel.LegendItem Legend(string? color) => new(color, "chore-pattern-2", "Cleaning");

    private static ShiftCategory Category(string? color) =>
        new() { Id = 4, MoleculeId = 1, Name = "Hazon", DisplayName = "Hazon", Color = color };

    // ---- S3: On-Call legend dot -------------------------------------------------------------------------------

    [Theory]
    [InlineData("#3b82f6")]
    [InlineData("#A1B2C3")]
    public async Task OnCallLegend_ValidHex_KeepsItsPreChangeStyle(string hex)
    {
        var html = await _renderer.RenderAsync(OnCallLegendItem, DutyType(hex));

        StyleOf(OpeningTag(html, "cal-toolbar__legend-color")).Should().Be($"background-color: {hex}");
        html.Should().Contain("Hakam");
        html.Should().Contain("<svg", "the <icon> tag helper still renders inside the page-local partial");
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task OnCallLegend_InvalidColor_RendersNoInlineColor(string payload)
    {
        var html = await _renderer.RenderAsync(OnCallLegendItem, DutyType(payload));

        StyleOf(OpeningTag(html, "cal-toolbar__legend-color")).Should().BeNull("a non-hex color has no fallback here, so no inline style");
        html.Should().NotContain(StoredColorPayloads.Marker);
        html.Should().NotContain("outline");
        html.Should().Contain("Hakam", "the legend entry itself still renders");
    }

    // ---- S4: Admin/Config custom on-duty type row -------------------------------------------------------------

    [Theory]
    [InlineData("#3b82f6")]
    [InlineData("#A1B2C3")]
    public async Task ConfigRow_ValidHex_KeepsItsPreChangeStyles(string hex)
    {
        var html = await _renderer.RenderAsync(OnDutyTypeConfigItem, CustomType(hex), page: "/Admin/Config");

        StyleOf(OpeningTag(html, "type-icon")).Should().Be($"color: {hex};");
        StyleOf(OpeningTag(html, "type-badge type-badge-custom")).Should().Be($"background: {hex}; color: var(--primary-contrast);");
        html.Should().Contain("<svg", "the <icon> tag helper still renders inside the page-local partial");
        html.Should().Contain("handler=DeleteOnDutyType", "the delete form still posts to the page's DeleteOnDutyType handler");
        html.Should().Contain("value=\"9\"", "the delete form still carries the type id");
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task ConfigRow_InvalidColor_RendersNoInlineColor_AndLeavesTheBadgeItsClassPair(string payload)
    {
        var html = await _renderer.RenderAsync(OnDutyTypeConfigItem, CustomType(payload), page: "/Admin/Config");

        StyleOf(OpeningTag(html, "type-icon")).Should().BeNull();
        // The badge's inline style paired the stored background with white text (var(--primary-contrast)). With no valid
        // background the whole style goes, so .type-badge-custom supplies its own background/text pair (never white on
        // the page background).
        StyleOf(OpeningTag(html, "type-badge type-badge-custom")).Should().BeNull();
        html.Should().NotContain(StoredColorPayloads.Marker);
        html.Should().NotContain("outline");
        WebUtility.HtmlDecode(html).Should().Contain("Guard / שומר", "the row itself still renders");
    }

    // ---- S5: Chores legend dot --------------------------------------------------------------------------------

    [Theory]
    [InlineData("#3b82f6")]
    [InlineData("#A1B2C3")]
    public async Task ChoreLegend_ValidHex_KeepsItsPreChangeStyle(string hex)
    {
        var html = await _renderer.RenderAsync(ChoreLegendItem, Legend(hex));

        var tag = OpeningTag(html, "cal-toolbar__legend-color");
        StyleOf(tag).Should().Be($"background-color: {hex}");
        tag.Should().Contain("chore-pattern-2", "the pattern class is untouched");
        html.Should().Contain("Cleaning");
    }

    [Fact]
    public async Task ChoreLegend_NullColor_KeepsTheDefaultGrey()
    {
        var html = await _renderer.RenderAsync(ChoreLegendItem, Legend(null));

        StyleOf(OpeningTag(html, "cal-toolbar__legend-color")).Should().Be("background-color: #6B7280");
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task ChoreLegend_InvalidColor_RendersTheDefaultGrey(string payload)
    {
        var html = await _renderer.RenderAsync(ChoreLegendItem, Legend(payload));

        var tag = OpeningTag(html, "cal-toolbar__legend-color");
        StyleOf(tag).Should().Be("background-color: #6B7280", "the sink already had a default color, and an invalid value falls back to it");
        tag.Should().Contain("chore-pattern-2");
        html.Should().NotContain(StoredColorPayloads.Marker);
        html.Should().Contain("Cleaning");
    }

    // ---- S6: Blueprints category dot --------------------------------------------------------------------------

    [Theory]
    [InlineData("#3b82f6")]
    [InlineData("#A1B2C3")]
    public async Task CategoryRow_ValidHex_KeepsItsPreChangeStyle(string hex)
    {
        var html = await _renderer.RenderAsync(ShiftCategoryRow, Category(hex), page: "/Owner/Blueprints");

        StyleOf(OpeningTag(html, "cat-color-dot")).Should().Be(BlueprintsDotBase + hex + ";");
        html.Should().Contain("Hazon");
        html.Should().Contain("data-category-id=\"4\"", "the row keeps the attribute the page's script keys on");
        html.Should().Contain("js-delete-cat");
        OpeningTag(html, "btn btn-sm btn-secondary js-rename-cat").Should().Contain($"data-color=\"{hex}\"",
            "the rename modal is pre-filled from data-color");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CategoryRow_BlankColor_KeepsTheDefaultGrey(string? blank)
    {
        var html = await _renderer.RenderAsync(ShiftCategoryRow, Category(blank), page: "/Owner/Blueprints");

        StyleOf(OpeningTag(html, "cat-color-dot")).Should().Be(BlueprintsDotBase + "#888;");
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task CategoryRow_InvalidColor_RenameButtonCarriesNoColor_SoTheModalUsesItsOwnDefault(string payload)
    {
        var html = await _renderer.RenderAsync(ShiftCategoryRow, Category(payload), page: "/Owner/Blueprints");

        // data-color pre-fills <input type="color"> in the rename modal (script: this.dataset.color || '#3B82F6'). Not a
        // style sink, but only a strict #RRGGBB is echoed, so a legacy value gives the default blue, not the browser's black.
        // (A tag-helper-processed element such as <button> renders a null attribute value as data-color="", which the
        // script's `||` treats the same as an absent attribute.)
        var button = OpeningTag(html, "btn btn-sm btn-secondary js-rename-cat");
        Regex.Match(button, "data-color=\"([^\"]*)\"").Groups[1].Value.Should().BeEmpty();
        button.Should().NotContain(StoredColorPayloads.Marker);
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task CategoryRow_InvalidColor_RendersTheDefaultGrey_AndNoPartOfTheValueInTheDot(string payload)
    {
        var html = await _renderer.RenderAsync(ShiftCategoryRow, Category(payload), page: "/Owner/Blueprints");

        var dot = OpeningTag(html, "cat-color-dot");
        StyleOf(dot).Should().Be(BlueprintsDotBase + "#888;", "the sink already had a default color, and an invalid value falls back to it");
        dot.Should().NotContain(StoredColorPayloads.Marker);
        html.Should().Contain("Hazon", "the row itself still renders");
    }
}
