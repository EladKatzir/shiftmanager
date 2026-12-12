using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// LEG-03 fix round 1, on the endpoint (<c>LegacyNote?type=B</c>):
/// <list type="bullet">
/// <item><b>M-1, an inactive tab.</b> Type A keeps the notes of a deactivated tab readable (the resolver says "readable,
/// read-only", and <c>LegacyDayNoteScope</c> never asks whether the tab is active). B is made consistent with A: a person
/// note is shown by a deactivated tab's level when the calendar's own level (no tab) shows it. The note stays readable
/// and read-only; nothing is widened beyond what the molecule's calendar level shows the same caller.</item>
/// <item><b>R126b, On-Call "all areas".</b> The page names no area there, so each holder's note opens under the holder's own
/// area: <c>onduty:{area}</c>. The viewer must pass the resolver for THAT area (an area they may not open is a 404), and the
/// holder must hold a live duty on that day in it (the existing read rule — nothing new).</item>
/// <item><b>M-2, Team.</b> The Overview/Team page names the desk without asking the resolver; a viewer the resolver does not
/// offer that desk gets the same answer for a real note as for an id that does not exist — no leak.</item>
/// </list>
/// </summary>
public sealed class LegacyNoteTypeBParityTests : IAsyncLifetime
{
    private AnnotationEndpointHarness _h = null!;
    private W World => _h.World;

    public async Task InitializeAsync() => _h = await AnnotationEndpointHarness.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static readonly DateOnly D = W.D;

    private int Entry(int subject, int author = W.Carol)
    {
        var entry = new CalendarTextEntry
        {
            UserId = subject, Date = D, Text = "Left early", CompanyId = W.HomeDeskOf(subject), CreatedByUserId = author,
            CreatedAt = new DateTime(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc), EntryType = CalendarTextEntryType.QuickEntry
        };
        World.Db.CalendarTextEntries.Add(entry);
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
        return entry.Id;
    }

    private void Duty(int userId)
    {
        World.Db.OnDuties.Add(new OnDuty { UserId = userId, Date = D, Type = OnDutyType.Hakam, CreatedBy = W.Owner });
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
    }

    private Task<IActionResult> GetBAsync(int actor, int id, string scope, int? switchedDesk = null) =>
        _h.GetAsync(actor, "?type=B&id=" + id.ToString(CultureInfo.InvariantCulture) + "&scope=" + Uri.EscapeDataString(scope),
            LegacyNoteTypeBEndpointTests.Make, m => m.OnGetAsync(), switchedDesk);

    private static int StatusOf(IActionResult r) => AnnotationEndpointHarness.StatusOf(r);

    private static JsonElement BodyOf(IActionResult r) => AnnotationEndpointHarness.JsonOf(r);

    // ---- M-1: a deactivated tab ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ANote_OnADeactivatedTabsLevel_IsStillReadable_LikeATypeANote()
    {
        // "Old" (tab 3) is inactive. Bob is on the Alhut By Person roster, so the calendar level shows him.
        var id = Entry(W.Bob);

        var result = await GetBAsync(W.PEmployee, id, "shifts:1:1:tab3");

        StatusOf(result).Should().Be(200, "type A keeps the notes of a deactivated tab readable; B follows");
        BodyOf(result).GetProperty("scope").GetString().Should().Be("shifts:1:1:tab3", "the answer names the level that was asked for");
    }

    [Fact]
    public async Task ANote_OnADeactivatedTabsLevel_IsReadableByTheShiftItWasAssignedOn_TooAndNeverBeyondTheCalendarLevel()
    {
        World.AddAssignment(W.AlhutEvening, D, W.Desk1, W.Carol);   // the Old tab's own shift type
        var assigned = Entry(W.Carol);
        var stranger = Entry(W.Dan);                                // Molecule 2's person: on no level of Molecule 1

        StatusOf(await GetBAsync(W.PEmployee, assigned, "shifts:1:1:tab3")).Should().Be(200);
        StatusOf(await GetBAsync(W.PEmployee, stranger, "shifts:1:1:tab3")).Should().Be(404);
        StatusOf(await GetBAsync(W.PEmployee, stranger, "shifts:1:1")).Should().Be(404, "the calendar level itself says the same");
    }

    [Fact]
    public async Task AnActiveTab_IsStillJudgedByItsOwnRoster_NotByTheCalendarLevel()
    {
        // Geo (tab 1, active) shows only the morning shift: an evening-assigned person is on the calendar level, not on Geo
        World.AddAssignment(W.AlhutEvening, D, W.Desk1, W.Carol);
        var id = Entry(W.Carol);

        StatusOf(await GetBAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(200);
        StatusOf(await GetBAsync(W.PEmployee, id, "shifts:1:1:tab1")).Should().Be(404, "the fallback is for a DEACTIVATED tab only");
    }

    // ---- R126b: On-Call, one area per holder -----------------------------------------------------------------------------------------

    [Fact]
    public async Task OnCall_AHolderOfAnotherArea_OpensUnderThatAreasScope_ForAViewerWhoMayOpenIt()
    {
        // OnCallEditor's home desk is Desk7 (Area 2)
        Duty(W.OnCallEditor);
        var id = Entry(W.OnCallEditor, author: W.Alice);

        var result = await GetBAsync(W.AreaViewer, id, "onduty:2");

        StatusOf(result).Should().Be(200);
        BodyOf(result).GetProperty("scope").GetString().Should().Be("onduty:2");
        BodyOf(result).GetProperty("subject").GetProperty("id").GetInt32().Should().Be(W.OnCallEditor);
    }

    [Fact]
    public async Task OnCall_AViewerWhoMayNotOpenTheHoldersArea_GetsTheSame404AsForAnIdThatDoesNotExist()
    {
        Duty(W.OnCallEditor);
        var id = Entry(W.OnCallEditor, author: W.Alice);

        var real = await GetBAsync(W.PEmployee, id, "onduty:2");
        var unknown = await GetBAsync(W.PEmployee, 987654, "onduty:2");

        StatusOf(real).Should().Be(404);
        real.GetType().Should().Be(unknown.GetType(), "a real note and a missing one are indistinguishable");
    }

    [Fact]
    public async Task OnCall_TheHoldersOwnAreaDecides_NotTheAreaTheClientNames()
    {
        Duty(W.OnCallEditor);
        var id = Entry(W.OnCallEditor, author: W.Alice);

        StatusOf(await GetBAsync(W.AreaViewer, id, "onduty:1")).Should().Be(404, "the holder's home desk is in Area 2");
    }

    // ---- M-2: Team ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AViewerTheResolverDoesNotOfferTheDesk_GetsNothingForARealNote_AndTheSameAnswerAsForAMissingOne()
    {
        var id = Entry(W.Alice);

        foreach (var viewer in new[] { W.POtherMoleculeAdmin, W.Dan })
        {
            var real = await GetBAsync(viewer, id, "overview:1");
            var unknown = await GetBAsync(viewer, 987654, "overview:1");

            StatusOf(real).Should().Be(404, $"viewer {viewer}: Desk1 is not on their Team");
            real.GetType().Should().Be(unknown.GetType(), $"viewer {viewer}: no difference to tell the note from nothing");
            real.Should().BeOfType<NotFoundResult>("viewer {0}: a bare 404, nothing of the note travels with it", viewer);
        }
    }

    [Fact]
    public async Task ADirectorOfAnotherDesk_ReadsTheirTeamsDesksNote_ButNotADeskOutsideTheirTeam()
    {
        var onAlice = Entry(W.Alice);   // Desk1: the Desk2 director's Team shows it (read-only)
        var onDan = Entry(W.Dan);       // Desk3 (Molecule 2): not on their Team

        StatusOf(await GetBAsync(W.POtherDeskDirector, onAlice, "overview:1")).Should().Be(200);
        StatusOf(await GetBAsync(W.POtherDeskDirector, onDan, "overview:3")).Should().Be(404);
    }
}
