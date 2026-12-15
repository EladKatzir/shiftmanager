using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Owner;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-07 (O1 part 2, R164, PD-4): the Blueprints "Hide from my calendar" handler and the row markup. An editor of the shift type
/// (the very check the other handlers apply) hides or shows it for the viewer's CURRENT desk - the stored desk is the tenant, not the
/// user's home desk; a non-editor is refused and nothing is stored; with FF_CALENDAR_ANNOTATIONS off the handler does not exist (404)
/// and the row view model carries no toggle and no badge. Every change writes one audit row. Real SQLite, real grants, real audit
/// service. (The row MARKUP is pinned by <see cref="BlueprintsDeskHideRowMarkupTests"/>.)
/// </summary>
public sealed class BlueprintsDeskHideHandlerTests : IDisposable
{
    private readonly K _kit = K.Create();
    public void Dispose() => _kit.Dispose();

    private BlueprintsModel On(int userId, int desk = K.DeskA, bool switchOn = true)
        => _kit.Model(userId, desk, p => p.WithDeskHide(switchOn));

    private static JsonElement Body(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(json.Value));
        return doc.RootElement.Clone();
    }

    // ---- who may hide, and for which desk ----------------------------------------------------------------------------

    [Fact]
    public async Task AnEditor_Hides_TheRowIsStoredForTheCurrentDesk()
    {
        var result = await On(K.EditorAll).OnPostSetDeskHiddenAsync(K.StMorningAlhut, hidden: true);

        var json = result.Should().BeOfType<JsonResult>().Subject;
        json.StatusCode.Should().BeNull();
        Body(result).GetProperty("success").GetBoolean().Should().BeTrue();
        Body(result).GetProperty("hidden").GetBoolean().Should().BeTrue();
        var row = (await _kit.HiddenRowsAsync()).Should().ContainSingle().Subject;
        row.CompanyId.Should().Be(K.DeskA);
        row.ShiftTypeId.Should().Be(K.StMorningAlhut);
        row.HiddenByUserId.Should().Be(K.EditorAll);
    }

    [Fact]
    public async Task ASwitchedMultiDeskUser_HidesForTheViewedDesk_NotTheHomeDesk()
    {
        // EditorAll's home desk is DeskA; this request views DeskB (the desk switcher): the row is DeskB's.
        await On(K.EditorAll, desk: K.DeskB).OnPostSetDeskHiddenAsync(K.StMorningAlhut, hidden: true);

        (await _kit.HiddenRowsAsync()).Should().ContainSingle().Which.CompanyId.Should().Be(K.DeskB);
    }

    [Fact]
    public async Task ABuiltInStatusType_CanBeHidden()
    {
        var result = await On(K.EditorAll).OnPostSetDeskHiddenAsync(K.StHomeAm, hidden: true);

        Body(result).GetProperty("success").GetBoolean().Should().BeTrue();
        (await _kit.HiddenRowsAsync()).Should().ContainSingle().Which.ShiftTypeId.Should().Be(K.StHomeAm);
    }

    [Fact]
    public async Task ANonEditor_IsRefused403_NothingStored_NoAuditRow()
    {
        var result = await On(K.NoEdit).OnPostSetDeskHiddenAsync(K.StMorningAlhut, hidden: true);

        result.Should().BeOfType<JsonResult>().Which.StatusCode.Should().Be(403);
        Body(result).GetProperty("success").GetBoolean().Should().BeFalse();
        (await _kit.HiddenRowsAsync()).Should().BeEmpty();
        (await _kit.AuditRowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task AnEditorOfAnotherJobType_IsRefused403_NothingStored()
    {
        // EditorAlhut holds EditShiftTypes for the Alhut job type only; the Text MORNING is not theirs.
        var result = await On(K.EditorAlhut).OnPostSetDeskHiddenAsync(K.StMorningText, hidden: true);

        result.Should().BeOfType<JsonResult>().Which.StatusCode.Should().Be(403);
        (await _kit.HiddenRowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ANonEditor_CannotShowAHiddenRow_EitherWay()
    {
        _kit.AddHidden(K.DeskA, K.StMorningAlhut);

        var result = await On(K.NoEdit).OnPostSetDeskHiddenAsync(K.StMorningAlhut, hidden: false);

        result.Should().BeOfType<JsonResult>().Which.StatusCode.Should().Be(403);
        (await _kit.HiddenRowsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task AnUnknownShiftType_Is404_NothingStored()
    {
        var result = await On(K.EditorAll).OnPostSetDeskHiddenAsync(9999, hidden: true);

        result.Should().BeOfType<JsonResult>().Which.StatusCode.Should().Be(404);
        (await _kit.HiddenRowsAsync()).Should().BeEmpty();
    }

    // ---- the switch --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOff_TheHandlerDoesNotExist_404_NothingStored()
    {
        var result = await On(K.EditorAll, switchOn: false).OnPostSetDeskHiddenAsync(K.StMorningAlhut, hidden: true);

        result.Should().BeOfType<NotFoundResult>();
        (await _kit.HiddenRowsAsync()).Should().BeEmpty();
        (await _kit.AuditRowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task NotWired_IsTreatedAsOff_404()
    {
        var result = await _kit.Model(K.EditorAll).OnPostSetDeskHiddenAsync(K.StMorningAlhut, hidden: true);

        result.Should().BeOfType<NotFoundResult>();
        (await _kit.HiddenRowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task SwitchOff_AnExistingHideRow_IsNotRemovedByAShowRequest()
    {
        _kit.AddHidden(K.DeskA, K.StMorningAlhut);

        var result = await On(K.EditorAll, switchOn: false).OnPostSetDeskHiddenAsync(K.StMorningAlhut, hidden: false);

        result.Should().BeOfType<NotFoundResult>();
        (await _kit.HiddenRowsAsync()).Should().ContainSingle();
    }

    // ---- show, idempotence, audit --------------------------------------------------------------------------------------

    [Fact]
    public async Task Show_RemovesTheRow_OnlyForTheCurrentDesk()
    {
        _kit.AddHidden(K.DeskA, K.StMorningAlhut);
        _kit.AddHidden(K.DeskB, K.StMorningAlhut);

        var result = await On(K.EditorAll).OnPostSetDeskHiddenAsync(K.StMorningAlhut, hidden: false);

        Body(result).GetProperty("hidden").GetBoolean().Should().BeFalse();
        (await _kit.HiddenRowsAsync()).Should().ContainSingle().Which.CompanyId.Should().Be(K.DeskB);
    }

    [Fact]
    public async Task Hide_WritesOneAuditRow_NamingTheDeskAndTheType()
    {
        await On(K.EditorAll).OnPostSetDeskHiddenAsync(K.StMorningAlhut, hidden: true);

        var row = (await _kit.AuditRowsAsync()).Should().ContainSingle().Subject;
        row.Action.Should().Be("ShiftTypeHiddenForDesk");
        row.EntityType.Should().Be("ShiftType");
        row.EntityId.Should().Be(K.StMorningAlhut);
        row.UserId.Should().Be(K.EditorAll);
        row.CompanyId.Should().Be(K.DeskA, "the audit row is stamped with the server-resolved viewed desk (no desk is posted)");
        row.Description.Should().Contain("Morning (10)").And.Contain("DeskA");
    }

    [Fact]
    public async Task Show_WritesOneShiftTypeShownForDeskRow()
    {
        _kit.AddHidden(K.DeskB, K.StMorningAlhut);

        await On(K.EditorAll, desk: K.DeskB).OnPostSetDeskHiddenAsync(K.StMorningAlhut, hidden: false);

        var row = (await _kit.AuditRowsAsync()).Should().ContainSingle().Subject;
        row.Action.Should().Be("ShiftTypeShownForDesk");
        row.EntityId.Should().Be(K.StMorningAlhut);
        row.CompanyId.Should().Be(K.DeskB, "a switched viewer's row is stamped with the desk being viewed, not the home desk");
        row.Description.Should().Contain("Morning (10)").And.Contain("DeskB");
    }

    [Fact]
    public async Task HidingTwice_StoresOneRow_AndWritesOneAuditRow()
    {
        await On(K.EditorAll).OnPostSetDeskHiddenAsync(K.StMorningAlhut, hidden: true);
        var second = await On(K.EditorAll).OnPostSetDeskHiddenAsync(K.StMorningAlhut, hidden: true);

        Body(second).GetProperty("success").GetBoolean().Should().BeTrue("asking for the state the desk is already in is not an error");
        (await _kit.HiddenRowsAsync()).Should().ContainSingle();
        (await _kit.AuditRowsAsync()).Should().ContainSingle("only a real change is audited");
    }

    [Fact]
    public async Task ShowingAVisibleType_ChangesNothing_AndWritesNoAuditRow()
    {
        var result = await On(K.EditorAll).OnPostSetDeskHiddenAsync(K.StMorningAlhut, hidden: false);

        Body(result).GetProperty("success").GetBoolean().Should().BeTrue();
        (await _kit.HiddenRowsAsync()).Should().BeEmpty();
        (await _kit.AuditRowsAsync()).Should().BeEmpty();
    }

    // ---- the page and the row ----------------------------------------------------------------------------------------

    private async Task<BlueprintsModel> LoadedAsync(int userId, int desk = K.DeskA, bool switchOn = true, bool showAll = false)
    {
        var model = On(userId, desk, switchOn);
        model.ShowAllJobTypes = showAll;
        await model.OnGetAsync();
        return model;
    }

    [Fact]
    public async Task OnGet_SwitchOn_MarksTheRowsTheCurrentDeskHides()
    {
        _kit.AddHidden(K.DeskA, K.StHome);
        _kit.AddHidden(K.DeskB, K.StOffline);
        var model = await LoadedAsync(K.EditorAll);

        model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == K.StHome)).IsHiddenForDesk.Should().BeTrue();
        model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == K.StOffline)).IsHiddenForDesk.Should().BeFalse("another desk hid it");
        model.ShiftTypes.Select(s => model.RowViewModelFor(s)).Should().OnlyContain(r => r.DeskHideEnabled);
    }

    [Fact]
    public async Task OnGet_SwitchOff_NoRowIsMarked_EvenWithHideRowsStored()
    {
        _kit.AddHidden(K.DeskA, K.StHome);
        var model = await LoadedAsync(K.EditorAll, switchOn: false);

        model.ShiftTypes.Select(s => model.RowViewModelFor(s)).Should().OnlyContain(r => !r.DeskHideEnabled && !r.IsHiddenForDesk);
    }
}
