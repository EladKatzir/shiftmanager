using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Owner;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Browser finding F-3, the markup half: the "Edit name" button of a row carries the CURRENT English and Hebrew names
/// (<c>data-name-en</c> / <c>data-name-he</c>), attribute-encoded, and the page script opens the dialog from them - it no longer asks
/// the client localization API for the resource key (that call ignores its culture argument and answered with the key itself). The
/// row is rendered through the real Razor partial; the page script is checked in the page source (the page cannot be rendered without
/// its layout).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class BlueprintsEditNameMarkupTests : IDisposable
{
    private const string RowView = "~/Pages/Owner/_ShiftTypeRow.cshtml";
    private const string PagePath = "/Owner/Blueprints";

    private readonly K _kit = K.Create();
    private readonly RazorPartialRenderer _renderer;

    public BlueprintsEditNameMarkupTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public void Dispose() => _kit.Dispose();

    private async Task<string> RenderRowAsync(int shiftTypeId, int userId = K.EditorAll, bool showAll = false)
    {
        var model = _kit.Model(userId);
        model.ShowAllJobTypes = showAll;
        await model.OnGetAsync();
        return await _renderer.RenderAsync(RowView, model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == shiftTypeId)),
            CultureInfo.GetCultureInfo("en-US"), PagePath);
    }

    private static string Attribute(string html, string name)
    {
        var m = Regex.Match(html, name + "=\"([^\"]*)\"");
        m.Success.Should().BeTrue("the row must carry {0}", name);
        return WebUtility.HtmlDecode(m.Groups[1].Value);
    }

    [Fact]
    public async Task TheEditNameButton_CarriesTheCurrentNames_NotTheKey()
    {
        var html = await RenderRowAsync(K.StMorningAlhut);

        html.Should().Contain("edit-name-btn");
        Attribute(html, "data-name-en").Should().Be("Morning");
        Attribute(html, "data-name-he").Should().Be("בוקר");
        Attribute(html, "data-name-builtin").Should().Be("false", "the kit's resolver reads the columns, so a rename shows");
    }

    [Fact]
    public async Task ABuiltInName_IsMarkedOnTheButton_SoTheDialogCanSayItUpFront()
    {
        // the resolver answers the same text whatever the columns say = the system translation supplies the name
        _kit.Localization.Setup(l => l.ResolveShiftTypeNameAsync(It.Is<ShiftType>(s => s.Id == K.StMorningAlhut), It.IsAny<int>(), "en-US")).ReturnsAsync("Morning Shift");
        _kit.Localization.Setup(l => l.ResolveShiftTypeNameAsync(It.Is<ShiftType>(s => s.Id == K.StMorningAlhut), It.IsAny<int>(), "he-IL")).ReturnsAsync("משמרת בוקר");

        var html = await RenderRowAsync(K.StMorningAlhut);

        Attribute(html, "data-name-builtin").Should().Be("true");
    }

    [Fact]
    public async Task TheNamesAreAttributeEncoded_SoQuotesAndMarkupSurviveTheRoundTrip()
    {
        const string tricky = "Dawn \"1\" & <b>x</b>";
        _kit.Db.ShiftTypes.Add(new ShiftType
        {
            Id = 60, Key = "CUSTOM_TRICKY", Scope = ShiftScope.Molecule, MoleculeId = K.Molecule1, JobTypeId = K.Alhut,
            NameKey = "ShiftType_CUSTOM_TRICKY_Name", NameEn = tricky, NameHe = "שחר \"1\" & <i>",
            Start = new TimeOnly(5, 0), End = new TimeOnly(9, 0)
        });
        _kit.Db.SaveChanges();
        _kit.Db.ChangeTracker.Clear();

        var html = await RenderRowAsync(60);

        html.Should().NotContain("<b>x</b>\"", "the raw markup must not leak out of the attribute");
        Attribute(html, "data-name-en").Should().Be(tricky);
        Attribute(html, "data-name-he").Should().Be("שחר \"1\" & <i>");
    }

    [Fact]
    public async Task ARowWithoutAnEditNameButton_CarriesNoNames()
    {
        (await RenderRowAsync(K.StCustomAlhut)).Should().NotContain("data-name-en").And.NotContain("data-name-he");
        (await RenderRowAsync(K.StMorningText, K.EditorAlhut, showAll: true)).Should().NotContain("data-name-en", "a read-only row offers no action");
    }

    [Fact]
    public void ThePageScript_OpensTheDialogFromTheRowsNames_AndNoLongerAsksTheLocalizationApiForTheKey()
    {
        var page = File.ReadAllText(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages", "Owner", "Blueprints.cshtml")).Replace("\r\n", "\n");
        var start = page.IndexOf("// Edit Name Modal", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);
        var handler = page[start..page.IndexOf("function closeEditNameModal", start, StringComparison.Ordinal)];

        handler.Should().Contain("dataset.nameEn").And.Contain("dataset.nameHe");
        handler.Should().NotContain("Localization.get(", "that API ignores the culture and falls back to the key itself");
        handler.Should().NotContain("nameKey");
    }

    [Fact]
    public void TheDialog_ShowsTheBuiltInNoteUpFront_AndTheScriptTogglesItFromTheButton()
    {
        var page = File.ReadAllText(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages", "Owner", "Blueprints.cshtml")).Replace("\r\n", "\n");
        var modal = page[page.IndexOf("@* Edit Name Modal *@", StringComparison.Ordinal)..];
        modal = modal[..modal.IndexOf("@* Add Name Keys Modal", StringComparison.Ordinal)];
        modal.Should().Contain("id=\"editNameBuiltInNote\"").And.Contain("Blueprints_RenameBuiltIn");

        var start = page.IndexOf("// Edit Name Modal", StringComparison.Ordinal);
        var handler = page[start..page.IndexOf("function closeEditNameModal", start, StringComparison.Ordinal)];
        handler.Should().Contain("dataset.nameBuiltin").And.Contain("editNameBuiltInNote");
    }
}
