using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FND-05: <c>GET /Api/Calendar/Annotations/FreeTextHistory?scope&amp;kind&amp;date&amp;target</c> (05 §6, PDR-15):
/// every reader of the cell sees every revision, newest first; out of scope → 404.
/// </summary>
public sealed class FreeTextHistoryEndpointTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private Task<IActionResult> GetAsync(int userId, CellAnchor a, int? switchedDesk = null) =>
        _h.GetAsync(userId, H.CellQuery(a), s => new FreeTextHistoryModel(s), p => p.OnGetAsync(), switchedDesk);

    [Fact]
    public async Task WhileTheSwitchIsOff_Is404()
    {
        _h.SwitchOn = false;
        H.StatusOf(await GetAsync(W.PEmployee, H.Header(H.ShiftsM1))).Should().Be(404);
    }

    [Fact]
    public void TheEndpoint_IsAuthorized_AndSkipsAntiforgery()
    {
        typeof(FreeTextHistoryModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(FreeTextHistoryModel).GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task AReader_SeesEveryRevision_NewestFirst_WithStringChangeKinds()
    {
        var header = H.Header(H.ShiftsM1);
        await _h.SaveFreeTextAsync(header, "one", 0, W.PMoleculeAdmin);
        await _h.SaveFreeTextAsync(header, "two", 1, W.PMoleculeAdmin);
        await _h.SaveFreeTextAsync(header, "", 2, W.PMoleculeAdmin);

        var result = await GetAsync(W.PEmployee, header);

        H.StatusOf(result).Should().Be(200);
        var revisions = H.JsonOf(result).EnumerateArray().ToList();
        revisions.Select(r => r.GetProperty("version").GetInt32()).Should().Equal(3, 2, 1);
        revisions.Select(r => r.GetProperty("changeKind").GetString()).Should().Equal("cleared", "edited", "created");
        revisions.Select(r => r.GetProperty("text").GetString()).Should().Equal("", "two", "one");
        revisions[0].TryGetProperty("editorName", out _).Should().BeTrue();
        revisions[0].TryGetProperty("editedAt", out _).Should().BeTrue();
        revisions[0].TryGetProperty("restoredFromVersion", out _).Should().BeTrue();
    }

    [Fact]
    public async Task ACellWithoutFreeText_HasAnEmptyHistory()
    {
        var result = await GetAsync(W.PEmployee, H.Header(H.ShiftsM1));

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task ATeamVisibleDesk_Reads200()
    {
        await _h.SaveFreeTextAsync(H.Header(H.OverviewDesk1), "desk", 0, W.PEmployee);

        var result = await GetAsync(W.POtherDeskDirector, H.Header(H.OverviewDesk1));

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task OutOfScope_Is404_EvenForAnOwner()
    {
        await _h.SaveFreeTextAsync(H.Header(H.ShiftsM1), "hidden", 0, W.PMoleculeAdmin);

        H.StatusOf(await GetAsync(W.POtherMoleculeAdmin, H.Header(H.ShiftsM1))).Should().Be(404);
        H.StatusOf(await GetAsync(W.POtherMoleculeAdmin, H.Header(H.OverviewDesk1))).Should().Be(404);
        H.StatusOf(await GetAsync(W.PP2Manager, H.Header(H.ShiftsM1))).Should().Be(404);
        H.StatusOf(await GetAsync(W.Owner, H.Header(H.ShiftsM1), switchedDesk: W.Desk4)).Should().Be(404);
    }

    [Fact]
    public async Task AMalformedQuery_Is400()
    {
        var result = await _h.GetAsync(W.PEmployee, "?scope=shifts:1:1&kind=duty&date=2026-12-13&target=0",
            s => new FreeTextHistoryModel(s), p => p.OnGetAsync());

        H.ShouldBeBadRequest(result, AnnotationErrorKeys.InvalidAnchor);
    }
}
