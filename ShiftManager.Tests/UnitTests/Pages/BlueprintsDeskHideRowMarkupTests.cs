using System.Globalization;
using System.Net;
using FluentAssertions;
using ShiftManager.Pages.Owner;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-07: the markup of one Blueprints row (<c>_ShiftTypeRow.cshtml</c>) with "Hide from my calendar": an editable row offers the toggle
/// (hide, or show when the desk hides it) and a hidden row carries the "Hidden on this desk" badge - on a read-only row too, which gets no
/// toggle; with the switch off the row is exactly today's markup, hide rows stored or not. Rendered through the real Razor partial
/// (<see cref="RazorPartialRenderer"/>) over the page's real view model; Hebrew says "desk" (דסק), never "company".
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class BlueprintsDeskHideRowMarkupTests : IDisposable
{
    private const string RowView = "~/Pages/Owner/_ShiftTypeRow.cshtml";
    private const string PagePath = "/Owner/Blueprints";

    private readonly K _kit = K.Create();
    private readonly RazorPartialRenderer _renderer;

    public BlueprintsDeskHideRowMarkupTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public void Dispose() => _kit.Dispose();

    private async Task<BlueprintsModel> LoadedAsync(int userId, bool switchOn = true, bool showAll = false)
    {
        var model = _kit.Model(userId, K.DeskA, p => p.WithDeskHide(switchOn));
        model.ShowAllJobTypes = showAll;
        await model.OnGetAsync();
        return model;
    }

    private async Task<string> RenderRowAsync(BlueprintsModel model, int shiftTypeId, string culture = "en-US")
    {
        var shiftType = model.ShiftTypes.Single(s => s.Id == shiftTypeId);
        return await _renderer.RenderAsync(RowView, model.RowViewModelFor(shiftType), CultureInfo.GetCultureInfo(culture), PagePath);
    }

    [Fact]
    public async Task Row_SwitchOn_Editable_OffersHide_AndAHiddenRowOffersShowAndAnnouncesIt()
    {
        _kit.AddHidden(K.DeskA, K.StHome);
        var model = await LoadedAsync(K.EditorAll);

        var visible = WebUtility.HtmlDecode(await RenderRowAsync(model, K.StOffline));
        visible.Should().Contain("hide-for-desk-btn").And.Contain("Hide from my calendar");
        visible.Should().Contain("data-hidden=\"false\"").And.NotContain("Show on my calendar");
        visible.Should().NotContain("js-hidden-for-desk-badge");

        var hidden = WebUtility.HtmlDecode(await RenderRowAsync(model, K.StHome));
        hidden.Should().Contain("hide-for-desk-btn").And.Contain("Show on my calendar").And.Contain("data-hidden=\"true\"");
        hidden.Should().Contain("js-hidden-for-desk-badge").And.Contain("Hidden on this desk");
        hidden.Should().NotContain("Hide from my calendar");
    }

    [Fact]
    public async Task Row_SwitchOn_ReadOnlyRow_HasNoToggle_ButStillShowsTheBadgeOfAHiddenType()
    {
        _kit.AddHidden(K.DeskA, K.StMorningText);
        var model = await LoadedAsync(K.EditorAlhut, showAll: true);

        var html = WebUtility.HtmlDecode(await RenderRowAsync(model, K.StMorningText));

        html.Should().NotContain("hide-for-desk-btn", "the server would refuse it: the viewer may not edit this type");
        html.Should().Contain("js-hidden-for-desk-badge");
    }

    [Fact]
    public async Task Row_SwitchOff_HasNoToggleAndNoBadge_AndIsIdenticalWithOrWithoutHideRows()
    {
        var plain = await LoadedAsync(K.EditorAll, switchOn: false);
        var withoutRows = await RenderRowAsync(plain, K.StHome);
        _kit.AddHidden(K.DeskA, K.StHome);
        var withRows = await RenderRowAsync(await LoadedAsync(K.EditorAll, switchOn: false), K.StHome);

        withRows.Should().Be(withoutRows, "with the switch off the row is exactly today's markup");
        withRows.Should().NotContain("hide-for-desk").And.NotContain("js-hidden-for-desk-badge").And.NotContain("data-hidden");
    }

    [Fact]
    public async Task Row_InHebrew_UsesTheDeskWord_NotCompany()
    {
        _kit.AddHidden(K.DeskA, K.StHome);
        var model = await LoadedAsync(K.EditorAll);

        var html = WebUtility.HtmlDecode(await RenderRowAsync(model, K.StHome, "he-IL"));

        html.Should().Contain("הצג בלוח שלי").And.Contain("מוסתר בדסק זה");
        html.Should().NotContain("חברה");
        var visible = WebUtility.HtmlDecode(await RenderRowAsync(model, K.StOffline, "he-IL"));
        visible.Should().Contain("הסתר מהלוח שלי");
    }
}
