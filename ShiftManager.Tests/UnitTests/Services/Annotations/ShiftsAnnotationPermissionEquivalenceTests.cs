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
/// SH-01, the Shifts part of 05 §7's equivalence rule ("one equivalence test per calendar walks every persona × anchor ×
/// action and asserts endpoint and view agree"), now with the REAL two sides that
/// <see cref="AnnotationPermissionEquivalenceTests"/> announced for Phase 3:
/// <list type="bullet">
/// <item><b>the view</b> — what the By Shift grid tells the browser: the rows the real page model draws
/// (<c>BuildShiftBasedCalendarAsync</c>) go through the real <see cref="CalendarAnnotationGridBuilder"/>; the flags are the
/// row's <c>data-anchor-writable</c> (<see cref="AnnotationRowAnchor.Writable"/>), the header's
/// <see cref="CalendarAnnotationGrid.HeaderWritable"/>, and the cell's pencil / Add note
/// (<see cref="CellAnnotationView.CanWrite"/>, <see cref="CellAnnotationView.CanAddNote"/>); plus what the notes panel is
/// told by <c>GET Cell</c> (<c>permissions.canWriteFreeText</c>, <c>canAddNote</c>);</item>
/// <item><b>the endpoint</b> — the decision of the real handlers: <c>GET Cell</c> (200 or 404), <c>POST FreeText</c> and
/// <c>POST Note</c> (accepted, or 403 / 404).</item>
/// </list>
/// Every persona of the fixture × every row of the level (own, shared without a job type, HOME / OFFLINE, area-wide) and
/// the date header × every level (All and each active tab) of every Shifts calendar of the fixture. A flag that shows a
/// pencil the endpoint refuses is a broken button; a hidden one the endpoint would accept is a lie about what the user
/// may do. (The classes are separate files by the rule "new tests go in new files".)
/// </summary>
public sealed class ShiftsAnnotationPermissionEquivalenceTests : IAsyncLifetime
{
    private H _h = null!;
    private W World => _h.World;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Every level of every Shifts calendar of the fixture, with the persona that seeds it and the number of rows
    /// the page draws there (so a lost row cannot make the walk pass vacuously).</summary>
    public static TheoryData<int, int?, int?, int> Levels => new()
    {
        { W.Molecule1, W.Alhut, null, 8 },
        { W.Molecule1, W.Alhut, W.TabGeo, 6 },
        { W.Molecule1, W.Alhut, W.TabTacti, 8 },
        { W.Molecule1, W.Text, null, 5 },
        { W.Molecule1, W.Text, W.TabText, 4 },
        { W.Molecule6Tech, null, null, 5 },
        { W.Molecule6Tech, null, W.TabTech, 3 },
        { W.Molecule2, W.Alhut, null, 3 },
    };

    private static bool Allowed(IActionResult result, string what)
    {
        var status = H.StatusOf(result);
        // 200 / 201 = accepted. 409 also counts as ALLOWED: the endpoint authorizes first (resolver 404, then authorizer 403) and
        // only then compares versions, so a 409 can only come from a caller who passed every permission gate and lost the
        // optimistic-concurrency check (every anchor of the walk is seeded at version 1 and the walk posts baseVersion 0, so
        // an authorized writer always gets 409 here; the order is FreeText.cshtml.cs: AuthorizeWriteAsync, then SaveFreeTextAsync). 403 / 404 = refused. Anything else
        // is not a permission answer and fails the test.
        if (status is 200 or 201 or 409)
            return true;
        if (status is 403 or 404)
            return false;
        throw new Xunit.Sdk.XunitException($"{what}: unexpected HTTP {status}");
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public async Task TheGridsFlags_AreTheEndpointsDecisions_ForEveryPersonaAndAnchor(int moleculeId, int? jobTypeId, int? tab,
        int expectedRows)
    {
        var calendar = CalendarRef.Shifts(moleculeId, jobTypeId, tab);

        // The rows the page draws on this level (persona-independent: the page shows every row of the calendar).
        List<string> rowIds;
        using (var page = new ShiftsPageKit(World, W.POwner))
        {
            var model = page.Model(moleculeId, jobTypeId, tab);
            model.StartDate = W.D;
            model.EndDate = W.D.AddDays(6);
            await model.BuildShiftBasedCalendarAsync(moleculeId, jobTypeId);
            rowIds = model.CalendarData.Rows.Select(r => r.Id).ToList();
        }
        rowIds.Should().HaveCount(expectedRows);

        var anchors = new List<(string? RowId, CellAnchor Anchor)> { (null, H.Header(calendar)) };
        anchors.AddRange(rowIds.Select(id => ((string?)id,
            H.Slot(calendar, int.Parse(id.AsSpan("shift-".Length), NumberStyles.None, CultureInfo.InvariantCulture)))));

        // Every anchor holds a text, so the grid draws a layer (with its own pencil / Add note flags) on each.
        foreach (var (_, anchor) in anchors)
            await _h.SaveFreeTextAsync(anchor, "seeded", 0, W.POwner);

        var mismatches = new List<string>();
        var writers = 0;
        var noteWriters = 0;
        var readers = 0;
        foreach (var persona in W.PersonaIds)
        {
            // ---- the view: one grid render for this persona ----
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
                var viewRowWrite = grid is not null && (rowId is null ? grid.HeaderWritable : grid.Row(rowId)?.Writable == true);
                var viewCellWrite = cell?.CanWrite == true;
                var viewAddNote = cell?.CanAddNote == true;

                // ---- the endpoints ----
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
                Compare("Free Text (row or header data-anchor-writable / POST FreeText)", viewRowWrite, endpointWrite);
                Compare("Free Text (the cell's pencil / POST FreeText)", viewCellWrite, endpointWrite);
                Compare("Free Text (GET Cell canWriteFreeText / POST FreeText)", panelWrite, endpointWrite);
                Compare("Add note (the cell's flag / POST Note)", viewAddNote, endpointAddNote);
                Compare("Add note (GET Cell canAddNote / POST Note)", panelAddNote, endpointAddNote);

                if (endpointRead) readers++;
                if (endpointWrite) writers++;
                if (endpointAddNote) noteWriters++;
            }
        }

        mismatches.Should().BeEmpty();
        // Not vacuous: on every level somebody reads and somebody writes Free Text; nobody writes text who may not add a note
        // ("slot Free Text by assigners while every viewer with note permission adds notes" - the employee who adds a note
        // without a pencil is the Fact below; Molecule 2 has no such persona in the fixture, there the two counts are equal).
        readers.Should().BeGreaterThan(0);
        writers.Should().BeGreaterThan(0);
        noteWriters.Should().BeGreaterThanOrEqualTo(writers);
        if (moleculeId == W.Molecule1)
            noteWriters.Should().BeGreaterThan(writers);
    }

    [Fact]
    public async Task AnEmployee_ReadsTheSlotText_HasNoPencil_AndAddsANote_WhileAnAssignerWrites()
    {
        var slot = H.Slot(H.ShiftsM1, W.AlhutMorning);
        await _h.SaveFreeTextAsync(slot, "Dana until 12:00; Avi afterward", 0, W.PMoleculeAdmin);
        var rows = new[] { $"shift-{W.AlhutMorning}" };

        async Task<CalendarAnnotationGrid?> GridOf(int persona)
        {
            using var caller = World.As(persona);
            return await new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
                    new CalendarAnnotationService(caller.Db, new W.FixedTime(W.D)), new W.FixedTime(W.D))
                .BuildAsync(AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null)!, persona, W.D, W.D.AddDays(6), rows);
        }

        var employee = (await GridOf(W.PEmployee))!;
        var admin = (await GridOf(W.PMoleculeAdmin))!;
        var otherMolecule = await GridOf(W.POtherMoleculeAdmin);

        var seen = employee.Cell(AnnotationAnchorKind.ShiftSlot, W.D, W.AlhutMorning)!;
        seen.Preview.Should().Be("Dana until 12:00; Avi afterward");
        seen.CanWrite.Should().BeFalse("an employee sees the text with no editor on the slot");
        seen.CanAddNote.Should().BeTrue("and can add a note");
        employee.Row(rows[0])!.Value.Writable.Should().BeFalse();
        employee.HeaderWritable.Should().BeFalse();
        admin.Row(rows[0])!.Value.Writable.Should().BeTrue();
        admin.HeaderWritable.Should().BeTrue();
        otherMolecule.Should().BeNull("another molecule's admin cannot reach the calendar (the resolver's 404)");
    }
}
