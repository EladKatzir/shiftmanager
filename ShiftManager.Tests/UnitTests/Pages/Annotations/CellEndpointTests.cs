using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FND-05: <c>GET /Api/Calendar/Annotations/Cell?scope&amp;kind&amp;date&amp;target</c> (05 §6): the viewed level's Free
/// Text and notes, the other level read-only, and the caller's permission flags — computed on the server from the
/// resolver's context (never from client data, M-6). Not viewable → 404; a Team-visible desk reads with every write
/// flag false.
/// </summary>
public sealed class CellEndpointTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private Task<IActionResult> GetAsync(int userId, string query, int? switchedDesk = null) =>
        _h.GetAsync(userId, query, s => new CellModel(s), p => p.OnGetAsync(), switchedDesk);

    private Task<IActionResult> GetAsync(int userId, CellAnchor a, int? switchedDesk = null) =>
        GetAsync(userId, H.CellQuery(a), switchedDesk);

    private static JsonElement Permissions(IActionResult result) => H.JsonOf(result).GetProperty("permissions");

    [Fact]
    public async Task WhileTheSwitchIsOff_Is404()
    {
        _h.SwitchOn = false;

        H.StatusOf(await GetAsync(W.PEmployee, H.Header(H.ShiftsM1))).Should().Be(404);
        H.StatusOf(await GetAsync(W.PEmployee, "?scope=nonsense")).Should().Be(404);
    }

    [Fact]
    public void TheEndpoint_IsAuthorized_AndSkipsAntiforgery()
    {
        typeof(CellModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(CellModel).GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task OwnPersonDay_ReturnsTextVersionNotesAndTheServerComputedFlags()
    {
        var own = H.Person(H.ShiftsM1, W.PEmployee);
        await _h.SaveFreeTextAsync(own, "my day", 0, W.PEmployee);
        var mine = await _h.CreateNoteAsync(own, "my note", W.PEmployee);
        var theirs = await _h.CreateNoteAsync(own, "their note", W.PLead);
        var deleted = await _h.CreateNoteAsync(own, "gone note", W.PLead);
        await _h.DeleteNoteAsync(deleted, W.PLead, asModerator: false);

        var result = await GetAsync(W.PEmployee, own);

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result);
        json.GetProperty("anchor").GetProperty("scope").GetString().Should().Be("shifts:1:1");
        json.GetProperty("anchor").GetProperty("kind").GetString().Should().Be("person");
        json.GetProperty("anchor").GetProperty("date").GetString().Should().Be("2026-12-13");
        json.GetProperty("anchor").GetProperty("target").GetInt32().Should().Be(W.PEmployee);
        json.GetProperty("level").GetString().Should().Be("calendar");
        json.GetProperty("freeText").GetProperty("text").GetString().Should().Be("my day");
        json.GetProperty("freeText").GetProperty("version").GetInt32().Should().Be(1);

        var notes = json.GetProperty("notes").EnumerateArray().ToList();
        notes.Should().HaveCount(3);
        var m = notes.Single(n => n.GetProperty("id").GetInt32() == mine);
        m.GetProperty("mine").GetBoolean().Should().BeTrue();
        m.GetProperty("text").GetString().Should().Be("my note");
        m.GetProperty("canEdit").GetBoolean().Should().BeTrue();
        m.GetProperty("canDelete").GetBoolean().Should().BeTrue();
        var t = notes.Single(n => n.GetProperty("id").GetInt32() == theirs);
        t.GetProperty("mine").GetBoolean().Should().BeFalse();
        t.GetProperty("canEdit").GetBoolean().Should().BeFalse();
        t.GetProperty("canDelete").GetBoolean().Should().BeFalse();
        var d = notes.Single(n => n.GetProperty("id").GetInt32() == deleted);
        d.GetProperty("deleted").GetBoolean().Should().BeTrue();
        d.GetProperty("text").GetString().Should().BeEmpty("a deleted note's text is withheld (R106)");

        var permissions = Permissions(result);
        permissions.GetProperty("canWriteFreeText").GetBoolean().Should().BeTrue();
        permissions.GetProperty("canAddNote").GetBoolean().Should().BeTrue();
        permissions.GetProperty("canNotify").GetBoolean().Should().BeTrue();
        permissions.GetProperty("canOpenSource").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task AnEmployeeOnASlot_ReadsIt_ButMayOnlyAddANote()
    {
        var slot = H.Slot(H.ShiftsM1, W.AlhutMorning);
        await _h.SaveFreeTextAsync(slot, "slot text", 0, W.PMoleculeAdmin);

        var result = await GetAsync(W.PEmployee, slot);

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetProperty("freeText").GetProperty("text").GetString().Should().Be("slot text");
        Permissions(result).GetProperty("canWriteFreeText").GetBoolean().Should().BeFalse();
        Permissions(result).GetProperty("canAddNote").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task AnEmptyCell_Is200_WithoutFreeText()
    {
        var result = await GetAsync(W.PEmployee, H.Header(H.ShiftsM1));

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result);
        (json.TryGetProperty("freeText", out var ft) && ft.ValueKind != JsonValueKind.Null).Should().BeFalse();
        json.GetProperty("notes").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task OnATab_TheCalendarLevelIsInherited_ReadOnly()
    {
        await _h.SaveFreeTextAsync(H.Header(H.ShiftsM1), "whole calendar", 0, W.PMoleculeAdmin);
        var tab = H.Header(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo));

        var result = await GetAsync(W.PEmployee, tab);

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result);
        json.GetProperty("level").GetString().Should().Be("tab");
        var inherited = json.GetProperty("inherited").EnumerateArray().Single();
        inherited.GetProperty("level").GetString().Should().Be("calendar");
        inherited.GetProperty("freeText").GetProperty("text").GetString().Should().Be("whole calendar");
    }

    [Fact]
    public async Task ATeamVisibleOverviewDesk_Reads200_WithEveryWriteFlagFalse()
    {
        var header = H.Header(H.OverviewDesk1);
        await _h.SaveFreeTextAsync(header, "desk 1 day", 0, W.PEmployee);
        var note = await _h.CreateNoteAsync(header, "desk 1 note", W.PEmployee);

        var result = await GetAsync(W.POtherDeskDirector, header);

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result);
        json.GetProperty("freeText").GetProperty("text").GetString().Should().Be("desk 1 day");
        var n = json.GetProperty("notes").EnumerateArray().Single();
        n.GetProperty("id").GetInt32().Should().Be(note);
        n.GetProperty("canEdit").GetBoolean().Should().BeFalse();
        n.GetProperty("canDelete").GetBoolean().Should().BeFalse();
        var permissions = Permissions(result);
        permissions.GetProperty("canWriteFreeText").GetBoolean().Should().BeFalse();
        permissions.GetProperty("canAddNote").GetBoolean().Should().BeFalse();
        permissions.GetProperty("canNotify").GetBoolean().Should().BeFalse();
        permissions.GetProperty("canOpenSource").GetBoolean().Should().BeFalse("Desk1 is not the caller's active desk");
    }

    [Fact]
    public async Task CrossMolecule_CrossDesk_AndCrossProject_Are404_EvenForAnOwner()
    {
        await _h.SaveFreeTextAsync(H.Header(H.ShiftsM1), "hidden", 0, W.PMoleculeAdmin);

        H.StatusOf(await GetAsync(W.POtherMoleculeAdmin, H.Header(H.ShiftsM1))).Should().Be(404);
        H.StatusOf(await GetAsync(W.POtherMoleculeAdmin, H.Header(H.OverviewDesk1))).Should().Be(404);
        H.StatusOf(await GetAsync(W.PP2Manager, H.Header(H.ShiftsM1))).Should().Be(404);
        H.StatusOf(await GetAsync(W.Owner, H.Header(CalendarRef.Shifts(W.Molecule4, W.P2Job)))).Should().Be(404);
        H.StatusOf(await GetAsync(W.Owner, H.Header(H.ShiftsM1), switchedDesk: W.Desk4)).Should().Be(404);
    }

    [Theory]
    [InlineData("?scope=shifts:1:1&kind=duty&date=2026-12-13&target=0", AnnotationErrorKeys.InvalidAnchor)]
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-12-13&target=4", AnnotationErrorKeys.InvalidAnchor)]
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-12-13", AnnotationErrorKeys.InvalidAnchor)]
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-12-13&target=-1", AnnotationErrorKeys.InvalidAnchor)]
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-13-40&target=0", "INVALID_DATE")]
    [InlineData("?scope=SHIFTS:1:1&kind=header&date=2026-12-13&target=0", "INVALID_SCOPE")]
    [InlineData("?kind=header&date=2026-12-13&target=0", "INVALID_SCOPE")]
    [InlineData("?scope=shifts:1:1&scope=shifts:1:2&kind=header&date=2026-12-13&target=0", "INVALID_SCOPE")]
    public async Task AMalformedQuery_Is400(string query, string error)
    {
        H.ShouldBeBadRequest(await GetAsync(W.PEmployee, query), error);
    }
}
