using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// SH-02, the By Person half of 05 §7's equivalence rule (SH-01 walked slots and the header): every persona × every person
/// row the REAL page draws (<c>BuildUserBasedCalendarAsync</c>) on every level of every Shifts calendar of the fixture. The
/// view is the real <see cref="CalendarAnnotationGridBuilder"/> (row <c>data-anchor-writable</c>, the cell's pencil and Add
/// note); the endpoint is the real <c>GET Cell</c> / <c>POST FreeText</c> / <c>POST Note</c>. PDR-03: person-day Free Text =
/// Self or an assigner of the person's shifts; notes = every viewer with note permission. PDR-01: a tab's person-day value is
/// the tab's own anchor (editable under the same rule); the calendar-level value of the same person is another anchor.
/// </summary>
public sealed class ShiftsPersonDayEquivalenceTests : IAsyncLifetime
{
    private H _h = null!;
    private W World => _h.World;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Every level, with the number of person rows the page draws there (a lost row cannot make the walk vacuous).</summary>
    public static TheoryData<int, int?, int?, int> Levels => new()
    {
        { W.Molecule1, W.Alhut, null, 19 },
        { W.Molecule1, W.Alhut, W.TabGeo, 14 },
        { W.Molecule1, W.Alhut, W.TabTacti, 19 },
        { W.Molecule1, W.Text, null, 2 },
        { W.Molecule1, W.Text, W.TabText, 1 },
        { W.Molecule6Tech, null, null, 3 },
        { W.Molecule6Tech, null, W.TabTech, 3 },
        { W.Molecule2, W.Alhut, null, 3 },
    };

    private static bool Allowed(IActionResult result, string what)
    {
        var status = H.StatusOf(result);
        // 409 = authorized, then lost the version check (same reasoning as the By Shift walk: authorize first, compare after).
        if (status is 200 or 201 or 409)
            return true;
        if (status is 403 or 404)
            return false;
        throw new Xunit.Sdk.XunitException($"{what}: unexpected HTTP {status}");
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public async Task TheGridsFlags_AreTheEndpointsDecisions_ForEveryPersonaAndPerson(int moleculeId, int? jobTypeId, int? tab,
        int expectedRows)
    {
        var calendar = CalendarRef.Shifts(moleculeId, jobTypeId, tab);

        List<string> rowIds;
        using (var page = new ShiftsPageKit(World, W.POwner))
        {
            var model = page.Model(moleculeId, jobTypeId, tab, "user");
            model.StartDate = W.D;
            model.EndDate = W.D.AddDays(6);
            await model.BuildUserBasedCalendarAsync(moleculeId, jobTypeId);
            rowIds = model.CalendarData.Rows.Select(r => r.Id).ToList();
        }
        rowIds.Should().HaveCount(expectedRows);

        var anchors = rowIds.Select(id => (RowId: id,
            Anchor: H.Person(calendar, int.Parse(id.AsSpan("user-".Length), NumberStyles.None, CultureInfo.InvariantCulture)))).ToList();
        foreach (var (_, anchor) in anchors)
            await _h.SaveFreeTextAsync(anchor, "seeded", 0, W.POwner);

        var mismatches = new List<string>();
        int writers = 0, noteWriters = 0, readers = 0, selfWrites = 0;
        foreach (var persona in W.PersonaIds)
        {
            CalendarAnnotationGrid? grid;
            using (var caller = World.As(persona))
            {
                grid = await new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
                        new CalendarAnnotationService(caller.Db, new W.FixedTime(W.D)), new W.FixedTime(W.D))
                    .BuildAsync(AnnotationConfig.ForShifts(moleculeId, jobTypeId, tab)!, persona, W.D, W.D.AddDays(6), rowIds);
            }

            foreach (var (rowId, anchor) in anchors)
            {
                var cell = grid?.Cell(anchor.Kind, anchor.Date, anchor.TargetId);
                var viewRead = cell is not null;
                var viewRowWrite = grid?.Row(rowId)?.Writable == true;
                var viewCellWrite = cell?.CanWrite == true;
                var viewAddNote = cell?.CanAddNote == true;

                var get = await _h.GetAsync(persona, H.CellQuery(anchor), s => new CellModel(s), p => p.OnGetAsync());
                var endpointRead = Allowed(get, "GET Cell");
                var panelWrite = false;
                var panelAddNote = false;
                if (endpointRead)
                {
                    var permissions = H.JsonOf(get).GetProperty("permissions");
                    panelWrite = permissions.GetProperty("canWriteFreeText").GetBoolean();
                    panelAddNote = permissions.GetProperty("canAddNote").GetBoolean();
                }
                var textBody = H.With(H.With(H.AnchorBody(anchor), "text", "walk"), "baseVersion", 0);
                var endpointWrite = Allowed(await _h.PostAsync(persona, textBody, s => new FreeTextModel(s), p => p.OnPostAsync()),
                    "POST FreeText");
                var noteBody = H.With(H.AnchorBody(anchor), "text", "walk note");
                var endpointAddNote = Allowed(await _h.PostAsync(persona, noteBody, s => new NoteModel(s), p => p.OnPostAsync()),
                    "POST Note");

                void Compare(string flag, bool view, bool endpoint)
                {
                    if (view != endpoint)
                        mismatches.Add($"persona {persona} · {anchor.AnchorKey} · {flag}: view {view}, endpoint {endpoint}");
                }
                Compare("read (the grid draws the layer / GET Cell)", viewRead, endpointRead);
                Compare("Free Text (row data-anchor-writable / POST FreeText)", viewRowWrite, endpointWrite);
                Compare("Free Text (the cell's pencil / POST FreeText)", viewCellWrite, endpointWrite);
                Compare("Free Text (GET Cell canWriteFreeText / POST FreeText)", panelWrite, endpointWrite);
                Compare("Add note (the cell's flag / POST Note)", viewAddNote, endpointAddNote);
                Compare("Add note (GET Cell canAddNote / POST Note)", panelAddNote, endpointAddNote);

                if (endpointRead) readers++;
                if (endpointWrite) writers++;
                if (endpointAddNote) noteWriters++;
                if (endpointWrite && anchor.TargetId == persona) selfWrites++;
            }
        }

        mismatches.Should().BeEmpty();
        readers.Should().BeGreaterThan(0);
        writers.Should().BeGreaterThan(0);
        noteWriters.Should().BeGreaterThanOrEqualTo(writers);
        if (moleculeId == W.Molecule1 && jobTypeId == W.Alhut)
            selfWrites.Should().BeGreaterThan(0, "PDR-03: a person writes their own day (Self), the walk reaches such a row");
    }
}
