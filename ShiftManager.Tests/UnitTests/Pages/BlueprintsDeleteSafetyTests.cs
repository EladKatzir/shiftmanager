using System.Globalization;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Owner;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-06 (sweep N2, Q8 = A): the Blueprints delete counted instances and programs under the viewer's tenant filter, so a shift type
/// that other desks use looked unused, and deleting it cascaded every desk's instances and assignments away. Now the delete counts
/// every desk, refuses a type that has an assignment or a program, never deletes the built-in HOME / OFFLINE types, names a capacity
/// override in its own message, and asks for confirmation (with the all-desk count) before it removes empty instances.
/// Real SQLite with foreign keys on, real grants, the page on desk A.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class BlueprintsDeleteSafetyTests : IDisposable
{
    private readonly K _kit = K.Create();
    private readonly RazorPartialRenderer _renderer;

    public BlueprintsDeleteSafetyTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public void Dispose() => _kit.Dispose();

    private static string Msg(string key, params object[] args) => K.RealLocalizer()[key, args].Value;

    private static string? Error(BlueprintsModel model) => model.TempData["ErrorMessage"] as string;

    private static string? Success(BlueprintsModel model) => model.TempData["SuccessMessage"] as string;

    private static JsonElement Body(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(json.Value));
        return doc.RootElement.Clone();
    }

    // ---- refusals ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Delete_TypeWithOtherDesksAssignment_Refused_NothingDeleted()
    {
        _kit.AddInstance(K.StMorningAlhut, K.DeskA, (K.Assignee, K.DeskB));
        _kit.AddInstance(K.StMorningAlhut, K.DeskB, (K.Assignee, K.DeskB));
        var before = await _kit.CountsAsync();
        var model = _kit.Model(K.EditorAll, K.DeskA);

        var result = await model.OnPostDeleteShiftTypeAsync(K.StMorningAlhut, confirmed: true);

        result.Should().BeOfType<RedirectToPageResult>();
        Error(model).Should().Be(Msg("Blueprints_DeleteRefused_InUse", "Morning", 2, 2, 0),
            "the message names the counts of every desk: assignments, desks, programs");
        Success(model).Should().BeNull();
        (await _kit.CountsAsync()).Should().Be(before, "no shift type, instance or assignment of any desk is removed");
    }

    [Fact]
    public async Task Delete_TypeWithAProgramOfAnotherDesk_Refused_NothingDeleted()
    {
        _kit.AddProgram(K.StCustomAlhut, K.DeskB);
        var before = await _kit.CountsAsync();
        var model = _kit.Model(K.EditorAll, K.DeskA);

        await model.OnPostDeleteShiftTypeAsync(K.StCustomAlhut, confirmed: true);

        Error(model).Should().Be(Msg("Blueprints_DeleteRefused_InUse", "Extra", 0, 1, 1));
        (await _kit.CountsAsync()).Should().Be(before);
    }

    [Theory]
    [InlineData(K.StHome, "Home")]
    [InlineData(K.StOffline, "Offline")]
    [InlineData(K.StHomeAm, "Home (morning)")]
    [InlineData(K.StHomePm, "Home (evening)")]
    public async Task Delete_SystemType_Refused_EvenConfirmed_AndEvenUnused(int shiftTypeId, string name)
    {
        var before = await _kit.CountsAsync();
        var model = _kit.Model(K.EditorAll, K.DeskA);

        await model.OnPostDeleteShiftTypeAsync(shiftTypeId, confirmed: true);

        Error(model).Should().Be(Msg("Blueprints_DeleteRefused_System", name));
        (await _kit.CountsAsync()).Should().Be(before);
    }

    [Fact]
    public async Task Delete_SystemTypeWithInstances_Refused_InstancesKept()
    {
        _kit.AddInstance(K.StHome, K.DeskB, (null, K.DeskB));
        var before = await _kit.CountsAsync();
        var model = _kit.Model(K.EditorAll, K.DeskA);

        await model.OnPostDeleteShiftTypeAsync(K.StHome, confirmed: true);

        Error(model).Should().Be(Msg("Blueprints_DeleteRefused_System", "Home"));
        (await _kit.CountsAsync()).Should().Be(before);
    }

    [Fact]
    public async Task Delete_WithCapacityOverride_SpecificMessage_NothingDeleted()
    {
        _kit.AddCapacityOverride(K.StCustomAlhut);
        var before = await _kit.CountsAsync();
        var model = _kit.Model(K.EditorAll, K.DeskA);

        await model.OnPostDeleteShiftTypeAsync(K.StCustomAlhut, confirmed: true);

        Error(model).Should().Be(Msg("Blueprints_DeleteRefused_CapacityOverride", "Extra", 1));
        (await _kit.CountsAsync()).Should().Be(before);
    }

    [Fact]
    public async Task Delete_ByAnEditorOfAnotherJobType_IsStillRefusedForPermission_NothingDeleted()
    {
        var before = await _kit.CountsAsync();
        var model = _kit.Model(K.EditorAlhut, K.DeskA);

        await model.OnPostDeleteShiftTypeAsync(K.StMorningText, confirmed: true);

        Error(model).Should().Contain("Text");
        (await _kit.CountsAsync()).Should().Be(before);
    }

    // ---- what may be deleted -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Delete_UnusedType_Deleted_AndAudited()
    {
        var model = _kit.Model(K.EditorAll, K.DeskA);

        await model.OnPostDeleteShiftTypeAsync(K.StCustomAlhut, confirmed: false);

        Success(model).Should().NotBeNull();
        Error(model).Should().BeNull();
        (await _kit.CountsAsync()).ShiftTypes.Should().Be(6);
        (await _kit.AuditRowsAsync()).Should().ContainSingle(a => a.Action == "ShiftTypeDeleted" && a.EntityId == K.StCustomAlhut);
    }

    [Fact]
    public async Task Delete_TypeWithEmptyInstancesOnly_RequiresConfirmation_CountsAllDesks()
    {
        _kit.AddInstance(K.StCustomAlhut, K.DeskA, (null, K.DeskA));
        _kit.AddInstance(K.StCustomAlhut, K.DeskB);
        var before = await _kit.CountsAsync();

        var unconfirmed = _kit.Model(K.EditorAll, K.DeskA);
        await unconfirmed.OnPostDeleteShiftTypeAsync(K.StCustomAlhut, confirmed: false);

        Error(unconfirmed).Should().Be(Msg("Blueprints_DeleteWarn_EmptyInstances", "Extra", 2, 2),
            "the viewer is on desk A, but the confirmation counts the instances of desk B too");
        (await _kit.CountsAsync()).Should().Be(before);

        var confirmed = _kit.Model(K.EditorAll, K.DeskA);
        await confirmed.OnPostDeleteShiftTypeAsync(K.StCustomAlhut, confirmed: true);

        Success(confirmed).Should().NotBeNull();
        var after = await _kit.CountsAsync();
        after.ShiftTypes.Should().Be(before.ShiftTypes - 1);
        after.Instances.Should().Be(0, "both empty instances went with the type");
        after.Assignments.Should().Be(0);
    }

    // ---- the dialog's usage check --------------------------------------------------------------------------------------

    [Fact]
    public async Task CheckUsage_OfAnInUseType_ReportsEveryDesk_AndCannotDelete()
    {
        _kit.AddInstance(K.StMorningAlhut, K.DeskA, (K.Assignee, K.DeskB));
        var model = _kit.Model(K.EditorAll, K.DeskA);

        var body = Body(await model.OnGetCheckShiftTypeUsageAsync(K.StMorningAlhut));

        body.GetProperty("canDelete").GetBoolean().Should().BeFalse();
        body.GetProperty("instanceCount").GetInt32().Should().Be(1);
        body.GetProperty("assignmentCount").GetInt32().Should().Be(1);
        body.GetProperty("deskCount").GetInt32().Should().Be(2);
        body.GetProperty("refusal").GetString().Should().Be(Msg("Blueprints_DeleteRefused_InUse", "Morning", 1, 2, 0));
        body.GetProperty("isSystem").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task CheckUsage_OfASystemType_IsRefused()
    {
        var body = Body(await _kit.Model(K.EditorAll, K.DeskA).OnGetCheckShiftTypeUsageAsync(K.StHome));

        body.GetProperty("canDelete").GetBoolean().Should().BeFalse();
        body.GetProperty("isSystem").GetBoolean().Should().BeTrue();
        body.GetProperty("refusal").GetString().Should().Be(Msg("Blueprints_DeleteRefused_System", "Home"));
    }

    [Fact]
    public async Task CheckUsage_OfAnUnusedType_CanDelete_WithNoWarning()
    {
        var body = Body(await _kit.Model(K.EditorAll, K.DeskA).OnGetCheckShiftTypeUsageAsync(K.StCustomAlhut));

        body.GetProperty("canDelete").GetBoolean().Should().BeTrue();
        body.GetProperty("refusal").ValueKind.Should().Be(JsonValueKind.Null);
        body.GetProperty("warning").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task CheckUsage_OfATypeWithEmptyInstances_CanDelete_WithTheAllDeskWarning()
    {
        _kit.AddInstance(K.StCustomAlhut, K.DeskB);
        var body = Body(await _kit.Model(K.EditorAll, K.DeskA).OnGetCheckShiftTypeUsageAsync(K.StCustomAlhut));

        body.GetProperty("canDelete").GetBoolean().Should().BeTrue();
        body.GetProperty("instanceCount").GetInt32().Should().Be(1, "the instance of desk B counts although the viewer is on desk A");
        body.GetProperty("warning").GetString().Should().Be(Msg("Blueprints_DeleteWarn_EmptyInstances", "Extra", 1, 1));
    }

    [Fact]
    public async Task CheckUsage_ByAViewerWhoMayNotEditTheType_IsRefused_AndLeaksNoCounts()
    {
        _kit.AddInstance(K.StMorningText, K.DeskB, (K.Assignee, K.DeskB));

        var result = await _kit.Model(K.EditorAlhut, K.DeskA).OnGetCheckShiftTypeUsageAsync(K.StMorningText);

        var json = result.Should().BeOfType<JsonResult>().Subject;
        json.StatusCode.Should().Be(403);
        Body(result).TryGetProperty("assignmentCount", out _).Should().BeFalse("no all-desk count leaves for a viewer who may not delete the type");
    }

    // ---- the row ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASystemRow_OffersNoDeleteButton_ButTheOtherEditActions()
    {
        var model = _kit.Model(K.EditorAll, K.DeskA);
        await model.OnGetAsync();

        var system = await RenderAsync(model, K.StHome);
        var custom = await RenderAsync(model, K.StCustomAlhut);

        system.Should().NotContain("confirmDeleteShiftType").And.NotContain("btn-danger");
        system.Should().Contain("edit-time-btn");
        custom.Should().Contain("confirmDeleteShiftType");
    }

    private async Task<string> RenderAsync(BlueprintsModel model, int shiftTypeId)
        => await _renderer.RenderAsync("~/Pages/Owner/_ShiftTypeRow.cshtml",
            model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == shiftTypeId)), CultureInfo.GetCultureInfo("en-US"), "/Owner/Blueprints");

    [Theory]
    [InlineData("Blueprints_DeleteRefused_InUse")]
    [InlineData("Blueprints_DeleteRefused_System")]
    [InlineData("Blueprints_DeleteRefused_CapacityOverride")]
    [InlineData("Blueprints_DeleteWarn_EmptyInstances")]
    public void NewKeys_ExistInBothLanguages_AndTheHebrewDiffersFromTheEnglish(string key)
    {
        K.UseCulture("en-US");
        var english = K.RealLocalizer()[key];
        K.UseCulture("he-IL");
        var hebrew = K.RealLocalizer()[key];

        english.ResourceNotFound.Should().BeFalse($"{key} is in SharedResources.resx");
        hebrew.ResourceNotFound.Should().BeFalse($"{key} is in SharedResources.he-IL.resx");
        hebrew.Value.Should().NotBe(english.Value);
        WebUtility.HtmlDecode(hebrew.Value).Should().NotContain("חברה", "the Hebrew for Company is דסק");
    }
}
