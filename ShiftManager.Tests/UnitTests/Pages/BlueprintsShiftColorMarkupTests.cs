using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Pages.Owner;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11, batch A1 (A.3.2 / A.3.3), the markup half: the swatch and the "Edit color" button of a Blueprints row (the real Razor
/// partial), the colour block of the create form (its own partial, so the real tag helpers run), the live-preview partial, and, by
/// source (the page cannot be rendered without its layout), the edit dialog and the order of the page scripts. A stored colour reaches
/// the page only through the strict <c>#RRGGBB</c> guard (<see cref="ShiftManager.Services.ShiftTypeColors"/>): anything else shows
/// no swatch and no <c>data-color</c> value.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class BlueprintsShiftColorMarkupTests : IDisposable
{
    private const string RowView = "~/Pages/Owner/_ShiftTypeRow.cshtml";
    private const string CreateFieldsView = "~/Pages/Owner/_ShiftColorCreateFields.cshtml";
    private const string PagePath = "/Owner/Blueprints";

    private readonly K _kit = K.Create();
    private readonly RazorPartialRenderer _renderer;

    public BlueprintsShiftColorMarkupTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public void Dispose() => _kit.Dispose();

    private async Task<string> RenderRowAsync(int shiftTypeId, int userId = K.EditorAll, bool showAll = false)
    {
        var model = _kit.Model(userId);
        model.ShowAllJobTypes = showAll;
        await model.OnGetAsync();
        return await _renderer.RenderAsync(RowView, model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == shiftTypeId)),
            CultureInfo.GetCultureInfo("en-US"), PagePath);
    }

    private void Paint(int id, string? rowColor)
    {
        _kit.Db.ChangeTracker.Clear();
        _kit.Db.ShiftTypes.Single(s => s.Id == id).RowColor = rowColor;
        _kit.Db.SaveChanges();
        _kit.Db.ChangeTracker.Clear();
    }

    private static string Page()
        => File.ReadAllText(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages", "Owner", "Blueprints.cshtml")).Replace("\r\n", "\n");

    /// <summary>The opening tag of the first element whose tag text matches <paramref name="marker"/>.</summary>
    private static string Tag(string html, string marker)
    {
        var m = Regex.Match(html, "<[a-z]+[^>]*" + Regex.Escape(marker) + "[^>]*>");
        m.Success.Should().BeTrue("the markup must hold {0}", marker);
        return m.Value;
    }

    private static string Attribute(string tag, string name)
    {
        var m = Regex.Match(tag, "\\b" + Regex.Escape(name) + "=\"([^\"]*)\"");
        m.Success.Should().BeTrue("{0} must carry {1}", tag, name);
        return WebUtility.HtmlDecode(m.Groups[1].Value);
    }

    // ---- the row ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ACustomType_ThatTheViewerMayEdit_ShowsItsSwatch_AndAnEditColorButton_WithTheSanitisedColour()
    {
        Paint(K.StCustomAlhut, "#3b82f6");

        var html = await RenderRowAsync(K.StCustomAlhut);

        Attribute(Tag(html, "shift-type-swatch"), "style").Should().Be("--type-fill: #3B82F6");
        var button = Tag(html, "edit-color-btn");
        Attribute(button, "data-shift-id").Should().Be(K.StCustomAlhut.ToString(CultureInfo.InvariantCulture));
        Attribute(button, "data-color").Should().Be("#3B82F6");
        Attribute(button, "data-display-name").Should().Be("Extra");
        Attribute(button, "data-preview-time").Should().Be("08:00–16:00");
        button.Should().Contain("btn btn-sm btn-secondary edit-color-btn", "the sibling Edit Name / Edit Time buttons' class: .btn-secondary sets its own text colour, .btn-ghost sets none (black on the dark row)");
        button.Should().NotContain("edit-name-btn").And.NotContain("btn-danger").And.NotContain("data-name-", "no other action's hooks");
    }

    [Fact]
    public async Task ACustomType_TheViewerMayNotEdit_ShowsNoButton_ButStillItsColour()
    {
        _kit.AddShiftType(61, "CUSTOM_TEXT_X", K.Molecule1, K.Text, "Text extra");
        Paint(61, "#2E7D32");

        var html = await RenderRowAsync(61, K.EditorAlhut, showAll: true);

        html.Should().NotContain("edit-color-btn", "the server would refuse it");
        html.Should().Contain("shift-type-swatch", "the colour is information, not an action");
    }

    [Fact]
    public async Task ABuiltInType_ShowsNeitherASwatchNorAButton_WhateverRowColorItCarries()
    {
        Paint(K.StMorningAlhut, "#112233");
        Paint(K.StHome, "#F8E7B1");

        (await RenderRowAsync(K.StMorningAlhut)).Should().NotContain("shift-type-swatch").And.NotContain("edit-color-btn");
        (await RenderRowAsync(K.StHome)).Should().NotContain("shift-type-swatch").And.NotContain("edit-color-btn");
    }

    public static TheoryData<string> InvalidColours() => StoredColorPayloads.InvalidData();

    [Theory]
    [MemberData(nameof(InvalidColours))]
    public async Task AnInvalidStoredColour_ShowsNoSwatch_NoDataColourValue_AndNothingOfThePayload(string payload)
    {
        Paint(K.StCustomAlhut, payload);

        var html = await RenderRowAsync(K.StCustomAlhut);

        html.Should().NotContain("shift-type-swatch");
        Attribute(Tag(html, "edit-color-btn"), "data-color").Should().BeEmpty("only a strict #RRGGBB is ever written to the page");
        html.Should().NotContain(StoredColorPayloads.Marker);
        html.Should().NotContain("outline: 4px");
    }

    // ---- the create form ------------------------------------------------------------------------------------------

    private async Task<string> RenderCreateFieldsAsync()
    {
        var model = _kit.Model(K.EditorAll);
        await model.OnGetAsync();
        return await _renderer.RenderAsync(CreateFieldsView, model, CultureInfo.GetCultureInfo("en-US"), PagePath);
    }

    [Fact]
    public async Task TheCreateForm_HasTheColourInput_TheNoColourBoxChecked_AndThePreviewWithBothPanes()
    {
        var html = await RenderCreateFieldsAsync();

        var picker = Tag(html, "name=\"NewShiftColor\"");
        Attribute(picker, "type").Should().Be("color");
        Attribute(picker, "value").Should().MatchRegex("^#[0-9A-Fa-f]{6}$", "a picker needs a valid starting value");
        var box = Regex.Matches(html, "<input[^>]*name=\"NewShiftNoColor\"[^>]*>").Select(m => m.Value).Single(t => t.Contains("type=\"checkbox\""));
        box.Should().Contain("checked", "a new shift type is uncoloured unless the user opts in");

        html.Should().Contain("data-shift-color-preview");
        html.Should().Contain("shift-color-preview__pane--light").And.Contain("shift-color-preview__pane--dark");
        html.Should().Contain(">Light<").And.Contain(">Dark<", "the two panes are headed by the theme names");
        html.Should().Contain("shift-color-preview__label").And.Contain("shift-color-preview__chip");
        var root = Tag(html, "data-shift-color-preview");
        Attribute(root, "data-pv-color-input").Should().Be("NewShiftColor");
        Attribute(root, "data-pv-none-input").Should().Be("NewShiftNoColor");
        Attribute(root, "data-pv-name-en-input").Should().Be("NewShiftNameEn");
        Attribute(root, "data-pv-name-he-input").Should().Be("NewShiftNameHe");
        Attribute(root, "data-pv-start-input").Should().Be("NewShiftStart");
        Attribute(root, "data-pv-end-input").Should().Be("NewShiftEnd");
        Attribute(root, "data-ui-hebrew").Should().Be("false");
        html.Should().Contain("data-role=\"readout\"").And.Contain("aria-live=\"polite\"");
        html.Should().Contain("data-role=\"warn-light\"").And.Contain("data-role=\"warn-dark\"").And.Contain("role=\"status\"");
        html.Should().NotContain("<script", "every wording reaches the script through data attributes");
    }

    [Fact]
    public async Task TheCreateForm_AlsoPostsNoColourAsFalse_WhenTheBoxIsUnticked()
    {
        var html = await RenderCreateFieldsAsync();

        // an unticked checkbox posts nothing, so without this hidden input the default (true) would win and "colour on" could never be saved
        var hidden = Regex.Matches(html, "<input[^>]*name=\"NewShiftNoColor\"[^>]*>").Select(m => m.Value)
            .Where(t => t.Contains("type=\"hidden\"")).ToList();
        hidden.Should().ContainSingle();
        Attribute(hidden[0], "value").Should().Be("false");
    }

    // ---- the page: the edit dialog and the scripts (by source) -----------------------------------------------------------

    [Fact]
    public void TheEditColorDialog_HoldsThePickerTheNoColourBox_AndThePreview_WithSaveAndCancel()
    {
        var page = Page();
        var start = page.IndexOf("id=\"editColorModal\"", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the page holds the dialog");
        var modal = page[start..page.IndexOf("@* ✅ P1-4: Delete Confirmation Modal", start, StringComparison.Ordinal)];

        modal.Should().Contain("id=\"editColorValue\"").And.Contain("type=\"color\"");
        modal.Should().Contain("id=\"editColorNone\"").And.Contain("Blueprints_NoColor");
        modal.Should().Contain("_ShiftColorPreview").And.Contain("IdPrefix = \"edit\"");
        modal.Should().Contain("ColorInputId = \"editColorValue\"").And.Contain("NoneInputId = \"editColorNone\"");
        modal.Should().Contain("saveShiftColor()").And.Contain("closeEditColorModal()").And.Contain("Modal_EditShiftTypeColor");
        modal.Should().Contain("Button_Save").And.Contain("Button_Cancel");
        page.Should().Contain("handler=UpdateShiftColor").And.Contain("RequestVerificationToken");
        page.Should().Contain("edit-color-btn", "the script opens the dialog from the row's button");
    }

    [Fact]
    public void ThePageLoadsTheColourScript_BeforeItsOwnInlineScript_AndTheCreateFormUsesTheColourBlock()
    {
        var page = Page();
        var scripts = page[page.IndexOf("@section Scripts {", StringComparison.Ordinal)..];
        var external = scripts.IndexOf("<script src=\"~/js/shift-type-colors.js\" asp-append-version=\"true\"></script>", StringComparison.Ordinal);
        var inline = scripts.IndexOf("<script>", StringComparison.Ordinal);

        external.Should().BeGreaterThanOrEqualTo(0, "the page loads the colour script");
        inline.Should().BeGreaterThan(external, "the inline script uses window.ShiftTypeColors, so the file comes first");
        page.Should().Contain("<partial name=\"_ShiftColorCreateFields\"", "the create form holds the colour block");
        page.IndexOf("_ShiftColorCreateFields", StringComparison.Ordinal).Should().BeGreaterThan(page.IndexOf("asp-page-handler=\"CreateShiftType\"", StringComparison.Ordinal),
            "inside the create form");
    }

    [Fact]
    public async Task ANameWithMarkup_StaysEncoded_InTheButtonAndInTheNameCell()
    {
        const string nasty = "<img src=x onerror=alert(1)>";
        _kit.AddShiftType(62, "CUSTOM_NASTY", K.Molecule1, K.Alhut, nasty);
        Paint(62, "#3B82F6");

        var html = await RenderRowAsync(62);

        html.Should().NotContain("<img src=x", "the name never becomes markup");
        Attribute(Tag(html, "edit-color-btn"), "data-display-name").Should().Be(nasty, "attribute-encoded, and the script takes it as text");
        html.Should().Contain("&lt;img src=x onerror=alert(1)&gt;");
    }


    // Review of A1 (round 1): the log message of the colour handler must not sit in the band reserved for Griffin (17000-17099). The id is
    // unique among the product sources and the block is in the conventions table (the next free 100-ID block).
    [Fact]
    public void TheColourFailureLogMessage_HasAnEventId_OutsideTheGriffinBand_AndUniqueInTheProductSources()
    {
        var root = CssTestHelpers.LocateRepoRoot();
        var source = File.ReadAllText(Path.Combine(root, "Pages", "Owner", "Blueprints.cshtml.cs"));
        var match = Regex.Match(source, @"new EventId\((?<id>\d+), nameof\(LogShiftColorFailed\)\)");
        match.Success.Should().BeTrue("the colour handler logs through LoggerMessage.Define");
        var id = int.Parse(match.Groups["id"].Value, CultureInfo.InvariantCulture);

        id.Should().NotBeInRange(17000, 17099, "17000-17099 is reserved for Services/GriffinService.cs (docs/reference/LOGGING-CONVENTIONS.md)");
        id.Should().Be(19800, "the next free 100-ID block after 19700-19799 (Housekeeping)");

        var users = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)
                        && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                        && !f.Contains(Path.DirectorySeparatorChar + "ShiftManager.Tests" + Path.DirectorySeparatorChar)
                        && !f.Contains(Path.DirectorySeparatorChar + "node_modules" + Path.DirectorySeparatorChar))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"EventId(\s*=\s*|\()\s*" + id + @"\b"))
            .ToList();
        users.Should().ContainSingle("no other log message may use the same EventId");

        var conventions = File.ReadAllText(Path.Combine(root, "docs", "reference", "LOGGING-CONVENTIONS.md"));
        conventions.Should().Contain("19800\u201319899").And.Contain("Pages/Owner/Blueprints.cshtml.cs");
    }
}
