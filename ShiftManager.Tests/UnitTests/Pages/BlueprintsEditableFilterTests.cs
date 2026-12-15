using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Owner;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-05 (O1 part 1, R164): the Blueprints page lists by default only the shift types the viewer may edit - the same
/// per-row answer the Edit name / Edit time / flags / Delete handlers give (<c>CheckEditGrantForShiftTypeAsync</c>) - a toggle
/// shows the rest read-only, each row is titled by its name in the viewer's language (the key is secondary), the job type has its
/// own cell, and a row the viewer cannot edit renders no action that the server would refuse. Real SQLite, real grants.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class BlueprintsEditableFilterTests : IDisposable
{
    private const string RowView = "~/Pages/Owner/_ShiftTypeRow.cshtml";
    private const string PagePath = "/Owner/Blueprints";

    private static readonly int[] AllIds =
        { K.StMorningAlhut, K.StMorningText, K.StHome, K.StOffline, K.StHomeAm, K.StHomePm, K.StCustomAlhut };

    private readonly K _kit = K.Create();
    private readonly RazorPartialRenderer _renderer;

    public BlueprintsEditableFilterTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public void Dispose() => _kit.Dispose();

    private async Task<BlueprintsModel> LoadedAsync(int userId, bool showAll = false)
    {
        var model = _kit.Model(userId);
        model.ShowAllJobTypes = showAll;
        await model.OnGetAsync();
        return model;
    }

    private async Task<string> RenderRowAsync(BlueprintsModel model, int shiftTypeId, string culture = "en-US")
    {
        var shiftType = model.ShiftTypes.Single(s => s.Id == shiftTypeId);
        return await _renderer.RenderAsync(RowView, model.RowViewModelFor(shiftType), CultureInfo.GetCultureInfo(culture), PagePath);
    }

    // ---- the list --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Default_ListsOnlyEditableRows()
    {
        var model = await LoadedAsync(K.EditorAlhut);

        model.ShiftTypes.Select(s => s.Id).Should().BeEquivalentTo(
            new[] { K.StMorningAlhut, K.StHome, K.StOffline, K.StHomeAm, K.StHomePm, K.StCustomAlhut },
            "the Alhut editor sees the Alhut rows and the shared (no job type) rows");
        model.ShiftTypes.Select(s => s.Id).Should().NotContain(K.StMorningText, "a Text row is not editable by an Alhut editor");
    }

    [Fact]
    public async Task ShowAll_ListsEveryRow_OtherJobTypesReadOnly()
    {
        var model = await LoadedAsync(K.EditorAlhut, showAll: true);

        model.ShiftTypes.Select(s => s.Id).Should().BeEquivalentTo(AllIds);
        model.CanEditShiftType[K.StMorningText].Should().BeFalse();
        model.CanEditShiftType[K.StMorningAlhut].Should().BeTrue();
        model.CanEditShiftType[K.StHome].Should().BeTrue("a shared row is editable by any holder of the scope grant");
    }

    [Fact]
    public async Task Default_AnEditorOfEveryJobType_ListsEveryRow()
    {
        var model = await LoadedAsync(K.EditorAll);

        model.ShiftTypes.Select(s => s.Id).Should().BeEquivalentTo(AllIds);
        model.CanEditShiftType.Values.Should().OnlyContain(v => v);
    }

    [Fact]
    public async Task Default_AViewerWithoutTheEditGrant_ListsNothing_AndShowAllListsThemAllReadOnly()
    {
        (await LoadedAsync(K.NoEdit)).ShiftTypes.Should().BeEmpty();

        var all = await LoadedAsync(K.NoEdit, showAll: true);
        all.ShiftTypes.Select(s => s.Id).Should().BeEquivalentTo(AllIds);
        all.CanEditShiftType.Values.Should().OnlyContain(v => !v);
    }

    [Fact]
    public async Task EveryRowThePageOffersAnAction_OnTheServerSucceeds_AndEveryReadOnlyRow_IsRefused()
    {
        var page = await LoadedAsync(K.EditorAlhut, showAll: true);

        foreach (var id in AllIds)
        {
            var result = await _kit.Model(K.EditorAlhut).OnPostUpdateShiftTimesAsync(
                new BlueprintsModel.UpdateShiftTimesRequest { ShiftTypeId = id, StartTime = "09:00", EndTime = "17:00" });

            var status = result.Should().BeOfType<JsonResult>().Subject.StatusCode;
            if (page.CanEditShiftType[id])
                status.Should().BeNull($"row {id} offers Edit time, so the server must accept it");
            else
                status.Should().Be(403, $"row {id} is read-only, so the server refuses it");
        }
    }

    [Fact]
    public async Task CanEditShiftType_CoversEveryListedRow_AndTheLocalizedNamesToo()
    {
        var model = await LoadedAsync(K.EditorAll);

        model.CanEditShiftType.Keys.Should().BeEquivalentTo(AllIds);
        model.LocalizedShiftNames.Keys.Should().BeEquivalentTo(AllIds);
        model.LocalizedShiftNames[K.StMorningAlhut].Should().Be("Morning");
    }

    // ---- the row ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task RowTitle_IsLocalizedName_KeyIsSecondary()
    {
        K.UseCulture("he-IL");
        var model = await LoadedAsync(K.EditorAll);

        var html = WebUtility.HtmlDecode(await RenderRowAsync(model, K.StMorningAlhut, "he-IL"));

        var titleCell = Regex.Match(html, @"<td\b[^>]*>(.*?)</td>", RegexOptions.Singleline).Groups[1].Value;
        titleCell.Should().MatchRegex(@"<strong>\s*בוקר\s*</strong>", "the title is the name in the viewer's language");
        titleCell.Should().MatchRegex(@"<small\b[^>]*>[^<]*MORNING[^<]*</small>", "the key stays visible but small");
        titleCell.Should().NotMatchRegex(@"<strong>\s*MORNING\s*</strong>");
    }

    [Fact]
    public async Task JobTypeColumn_NamesTheJobType_AndASharedRowShowsADash()
    {
        var model = await LoadedAsync(K.EditorAll);

        var morning = await RenderRowAsync(model, K.StMorningText);
        var home = await RenderRowAsync(model, K.StHome);

        JobTypeCell(morning).Should().Contain("Text");
        JobTypeCell(home).Should().Contain("—").And.NotContain("Alhut").And.NotContain("Text");
    }

    private static string JobTypeCell(string html)
    {
        var m = Regex.Match(html, @"<td\b[^>]*js-job-type[^>]*>(.*?)</td>", RegexOptions.Singleline);
        m.Success.Should().BeTrue("the row has its own job-type cell (class js-job-type)");
        return WebUtility.HtmlDecode(m.Groups[1].Value);
    }

    [Fact]
    public async Task ReadOnlyRow_RendersNoEditOrDeleteButton()
    {
        var model = await LoadedAsync(K.EditorAlhut, showAll: true);

        var html = await RenderRowAsync(model, K.StMorningText);

        html.Should().NotContain("edit-name-btn").And.NotContain("edit-time-btn")
            .And.NotContain("btn-danger").And.NotContain("confirmDeleteShiftType");
        var readOnly = K.RealLocalizer()["Blueprints_ReadOnlyRow"];
        readOnly.ResourceNotFound.Should().BeFalse("Blueprints_ReadOnlyRow is a new resx key");
        WebUtility.HtmlDecode(html).Should().Contain(readOnly.Value, "the row says why it has no buttons");
        foreach (Match flag in Regex.Matches(html, @"<input\b[^>]*js-shift-flag[^>]*>"))
            flag.Value.Should().Contain("disabled", "the rule checkboxes would be refused by the server too");
    }

    [Fact]
    public async Task EditableRow_RendersEditAndDeleteButtons()
    {
        var model = await LoadedAsync(K.EditorAlhut, showAll: true);

        var html = await RenderRowAsync(model, K.StMorningAlhut);

        html.Should().Contain("edit-name-btn").And.Contain("edit-time-btn").And.Contain("btn-danger");
        html.Should().NotContain("shift-row--readonly");
        foreach (Match flag in Regex.Matches(html, @"<input\b[^>]*js-shift-flag[^>]*>"))
            flag.Value.Should().NotContain("disabled");
    }

    [Fact]
    public async Task DeleteDialog_UsesLocalizedName()
    {
        K.UseCulture("he-IL");
        var model = await LoadedAsync(K.EditorAll);

        var html = WebUtility.HtmlDecode(await RenderRowAsync(model, K.StMorningAlhut, "he-IL"));

        html.Should().Contain("data-shift-name=\"בוקר\"", "the confirmation names the shift the way the row does, not by its English computed name");
        html.Should().NotContain("data-shift-name=\"Morning\"");
    }

    // ---- wiring / localization --------------------------------------------------------------------------------------

    [Fact]
    public void TheBlueprintsPageFindsItsRowPartial()
        => _renderer.CanFindPartialFrom(PagePath, "_ShiftTypeRow").Should().BeTrue();

    [Theory]
    [InlineData("Blueprints_JobTypeColumn")]
    [InlineData("Blueprints_ShowAllJobTypes")]
    [InlineData("Blueprints_ShowEditableOnly")]
    [InlineData("Blueprints_ReadOnlyRow")]
    public void NewKeys_ExistInBothLanguages_AndTheHebrewDiffersFromTheEnglish(string key)
    {
        K.UseCulture("en-US");
        var english = K.RealLocalizer()[key];
        K.UseCulture("he-IL");
        var hebrew = K.RealLocalizer()[key];

        english.ResourceNotFound.Should().BeFalse($"{key} is in SharedResources.resx");
        hebrew.ResourceNotFound.Should().BeFalse($"{key} is in SharedResources.he-IL.resx");
        hebrew.Value.Should().NotBe(english.Value);
    }
}
