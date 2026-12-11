using System.Globalization;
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
/// FND-05: <c>GET /Api/Calendar/Annotations/Range?scope&amp;from&amp;to</c> (05 §6): the previews and live note counts of
/// one calendar level over at most 62 days (counted inclusively — NT-69), with the other level read-only.
/// </summary>
public sealed class RangeEndpointTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private Task<IActionResult> GetAsync(int userId, string scope, DateOnly from, DateOnly to, int? switchedDesk = null) =>
        GetAsync(userId, string.Create(CultureInfo.InvariantCulture,
            $"?scope={Uri.EscapeDataString(scope)}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}"), switchedDesk);

    private Task<IActionResult> GetAsync(int userId, string query, int? switchedDesk = null) =>
        _h.GetAsync(userId, query, s => new RangeModel(s), p => p.OnGetAsync(), switchedDesk);

    [Fact]
    public async Task WhileTheSwitchIsOff_Is404()
    {
        _h.SwitchOn = false;

        H.StatusOf(await GetAsync(W.PEmployee, "shifts:1:1", W.D, W.D.AddDays(6))).Should().Be(404);
        H.StatusOf(await GetAsync(W.PEmployee, "shifts:1:1", W.D, W.D.AddDays(400))).Should().Be(404);
    }

    [Fact]
    public void TheEndpoint_IsAuthorized_AndSkipsAntiforgery()
    {
        typeof(RangeModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(RangeModel).GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task AViewableCalendar_ReturnsItsCells_WithPreviewVersionAndLiveNoteCount()
    {
        var header = H.Header(H.ShiftsM1);
        await _h.SaveFreeTextAsync(header, "week plan", 0, W.PMoleculeAdmin);
        await _h.CreateNoteAsync(header, "n1", W.PEmployee);
        var gone = await _h.CreateNoteAsync(header, "n2", W.PEmployee);
        await _h.DeleteNoteAsync(gone, W.PEmployee, asModerator: false);
        await _h.CreateNoteAsync(H.Person(H.ShiftsM1, W.Alice, W.D.AddDays(2)), "about Alice", W.PEmployee);

        var result = await GetAsync(W.PEmployee, "shifts:1:1", W.D, W.D.AddDays(6));

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result);
        json.GetProperty("scope").GetString().Should().Be("shifts:1:1");
        var cells = json.GetProperty("cells").EnumerateArray().ToList();
        cells.Should().HaveCount(2);
        var h = cells.Single(c => c.GetProperty("kind").GetString() == "header");
        h.GetProperty("date").GetString().Should().Be("2026-12-13");
        h.GetProperty("target").GetInt32().Should().Be(0);
        h.GetProperty("freeText").GetProperty("preview").GetString().Should().Be("week plan");
        h.GetProperty("freeText").GetProperty("hasMore").GetBoolean().Should().BeFalse();
        h.GetProperty("freeText").GetProperty("version").GetInt32().Should().Be(1);
        h.GetProperty("noteCount").GetInt32().Should().Be(1, "deleted notes are not counted");
        var p = cells.Single(c => c.GetProperty("kind").GetString() == "person");
        p.GetProperty("target").GetInt32().Should().Be(W.Alice);
        p.GetProperty("noteCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task OnAll_EachTabLevelIsInherited_WithItsName()
    {
        await _h.SaveFreeTextAsync(H.Header(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo)), "geo text", 0, W.PMoleculeAdmin);

        var result = await GetAsync(W.PEmployee, "shifts:1:1", W.D, W.D);

        var cell = H.JsonOf(result).GetProperty("cells").EnumerateArray().Single();
        var inherited = cell.GetProperty("inherited").EnumerateArray().Single();
        inherited.GetProperty("level").GetString().Should().Be("tab");
        inherited.GetProperty("tabId").GetInt32().Should().Be(W.TabGeo);
        inherited.GetProperty("tabName").GetString().Should().NotBeNullOrEmpty();
        inherited.GetProperty("preview").GetString().Should().Be("geo text");
    }

    [Fact]
    public async Task SixtyTwoDays_Is200_SixtyThree_Is400()
    {
        H.StatusOf(await GetAsync(W.PEmployee, "shifts:1:1", W.D, W.D.AddDays(61))).Should().Be(200);
        H.ShouldBeBadRequest(await GetAsync(W.PEmployee, "shifts:1:1", W.D, W.D.AddDays(62)), "INVALID_RANGE");
    }

    [Fact]
    public async Task AnInvertedRange_Is400_AndAOneDayRange_Is200()
    {
        H.ShouldBeBadRequest(await GetAsync(W.PEmployee, "shifts:1:1", W.D, W.D.AddDays(-1)), "INVALID_RANGE");
        H.StatusOf(await GetAsync(W.PEmployee, "shifts:1:1", W.D, W.D)).Should().Be(200);
    }

    [Fact]
    public async Task ATooWideRangeOfACalendarTheCallerCannotSee_IsStill400_NoOracle()
    {
        H.ShouldBeBadRequest(await GetAsync(W.PP2Manager, "shifts:1:1", W.D, W.D.AddDays(100)), "INVALID_RANGE");
    }

    [Fact]
    public async Task ATeamVisibleOverviewDesk_Reads200()
    {
        await _h.SaveFreeTextAsync(H.Header(H.OverviewDesk1), "desk 1", 0, W.PEmployee);

        var result = await GetAsync(W.POtherDeskDirector, "overview:1", W.D, W.D.AddDays(6));

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetProperty("cells").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task CrossMolecule_CrossDesk_AndCrossProject_Are404_EvenForAnOwner()
    {
        await _h.SaveFreeTextAsync(H.Header(H.ShiftsM1), "hidden", 0, W.PMoleculeAdmin);

        H.StatusOf(await GetAsync(W.POtherMoleculeAdmin, "shifts:1:1", W.D, W.D.AddDays(6))).Should().Be(404);
        H.StatusOf(await GetAsync(W.POtherMoleculeAdmin, "overview:1", W.D, W.D.AddDays(6))).Should().Be(404);
        H.StatusOf(await GetAsync(W.PP2Manager, "shifts:1:1", W.D, W.D.AddDays(6))).Should().Be(404);
        H.StatusOf(await GetAsync(W.Owner, "shifts:4:3", W.D, W.D.AddDays(6))).Should().Be(404);
        H.StatusOf(await GetAsync(W.Owner, "shifts:1:1", W.D, W.D.AddDays(6), switchedDesk: W.Desk4)).Should().Be(404);
    }

    [Theory]
    [InlineData("?scope=shifts:1:01&from=2026-12-13&to=2026-12-14", "INVALID_SCOPE")]
    [InlineData("?from=2026-12-13&to=2026-12-14", "INVALID_SCOPE")]
    [InlineData("?scope=shifts:1:1&from=2026-12-13", "INVALID_DATE")]
    [InlineData("?scope=shifts:1:1&from=12/13/2026&to=2026-12-14", "INVALID_DATE")]
    public async Task AMalformedQuery_Is400(string query, string error)
    {
        H.ShouldBeBadRequest(await GetAsync(W.PEmployee, query), error);
    }
}
