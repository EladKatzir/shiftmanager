using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FND-05: <c>POST /Api/Calendar/Annotations/FreeTextRestore</c> with <c>{ scope, kind, date, target, version,
/// baseVersion }</c> (05 §6, §8): the write rule of Free Text, a NEW revision, the same answers as POST FreeText.
/// </summary>
public sealed class FreeTextRestoreEndpointTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static readonly CellAnchor Header = H.Header(H.ShiftsM1);

    private Task<IActionResult> PostAsync(int userId, CellAnchor a, int? version, int? baseVersion, int? switchedDesk = null)
    {
        var body = H.AnchorBody(a);
        body["version"] = version;
        body["baseVersion"] = baseVersion;
        return _h.PostAsync(userId, body, s => new FreeTextRestoreModel(s), p => p.OnPostAsync(), switchedDesk);
    }

    private async Task SeedTwoVersionsAsync(CellAnchor a, int editor)
    {
        await _h.SaveFreeTextAsync(a, "first words", 0, editor);
        await _h.SaveFreeTextAsync(a, "second words", 1, editor);
    }

    [Fact]
    public async Task WhileTheSwitchIsOff_Is404_AndNothingIsWritten()
    {
        await SeedTwoVersionsAsync(Header, W.PMoleculeAdmin);
        _h.SwitchOn = false;

        H.StatusOf(await PostAsync(W.PMoleculeAdmin, Header, 1, 2)).Should().Be(404);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public void TheEndpoint_IsAuthorized_SkipsAntiforgery_AndCapsTheBody()
    {
        typeof(FreeTextRestoreModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(FreeTextRestoreModel).GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
        typeof(FreeTextRestoreModel).GetCustomAttribute<RequestSizeLimitAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task RestoringV1_WritesV3_OneEvent_OneAuditRowWithTheRowId()
    {
        await SeedTwoVersionsAsync(Header, W.PMoleculeAdmin);

        var result = await PostAsync(W.PMoleculeAdmin, Header, 1, 2);

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetProperty("version").GetInt32().Should().Be(3);
        var evt = _h.SingleEvent(H.ShiftsM1, "first words", "second words");
        evt.ChangeType.Should().Be("restored");
        evt.Version.Should().Be(3);
        evt.Kind.Should().Be("freeText");
        _h.World.Db.ChangeTracker.Clear();
        var rowId = await _h.World.Db.CalendarFreeTexts.Select(f => f.Id).SingleAsync();
        var audit = await _h.SingleAuditAsync("CalendarFreeTextRestored", "CalendarFreeText", rowId, "first words", "second words");
        audit.Description.Should().Contain("restoredFrom=1");
    }

    [Fact]
    public async Task AStaleBaseVersion_Is409_WithTheServerState()
    {
        await SeedTwoVersionsAsync(Header, W.PMoleculeAdmin);

        var result = await PostAsync(W.PMoleculeAdmin, Header, 1, 1);

        H.StatusOf(result).Should().Be(409);
        H.JsonOf(result).GetProperty("server").GetProperty("version").GetInt32().Should().Be(2);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AnUnknownVersion_Is400()
    {
        await SeedTwoVersionsAsync(Header, W.PMoleculeAdmin);

        H.ShouldBeBadRequest(await PostAsync(W.PMoleculeAdmin, Header, 9, 2), AnnotationErrorKeys.VersionNotFound);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AnEmployeeRestoringASlot_Is403()
    {
        var slot = H.Slot(H.ShiftsM1, W.AlhutMorning);
        await SeedTwoVersionsAsync(slot, W.PMoleculeAdmin);

        H.StatusOf(await PostAsync(W.PEmployee, slot, 1, 2)).Should().Be(403);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task ATeamVisibleDesk_Is403_AndOutOfScope_Is404()
    {
        var overview = H.Header(H.OverviewDesk1);
        await SeedTwoVersionsAsync(overview, W.PEmployee);
        await SeedTwoVersionsAsync(Header, W.PMoleculeAdmin);

        H.StatusOf(await PostAsync(W.POtherDeskDirector, overview, 1, 2)).Should().Be(403);
        H.StatusOf(await PostAsync(W.POtherMoleculeAdmin, Header, 1, 2)).Should().Be(404);
        H.StatusOf(await PostAsync(W.PP2Manager, Header, 1, 2)).Should().Be(404);
        H.StatusOf(await PostAsync(W.Owner, Header, 1, 2, switchedDesk: W.Desk4)).Should().Be(404);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AMissingVersion_Is400()
    {
        H.ShouldBeBadRequest(await PostAsync(W.PMoleculeAdmin, Header, null, 2), "INVALID_REQUEST");
        H.ShouldBeBadRequest(await PostAsync(W.PMoleculeAdmin, Header, 1, null), "INVALID_REQUEST");
    }
}
