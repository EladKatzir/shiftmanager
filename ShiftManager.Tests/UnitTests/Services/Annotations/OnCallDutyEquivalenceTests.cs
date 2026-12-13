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
/// OD-01, the On-Duty part of 05 section 7's equivalence rule: every persona x every area x every anchor an On-Call grid draws
/// (the date header and the duty rows of the page: built-in Hakam 0 and Lead 1, the active custom type 5). The view is the
/// real <see cref="CalendarAnnotationGridBuilder"/> (row <c>data-anchor-writable</c>, the cell's pencil and Add note); the
/// endpoint is the real <c>GET Cell</c> / <c>POST FreeText</c> / <c>POST Note</c>. Three areas: Area 1 (the fixture's own area
/// for most personas), Area 2 (sibling area of the same Project) and Area 3 (Project 2: 404 for every Project 1 persona,
/// NT-34 / NT-55, whatever the page lists - DEF-OCAREA).
/// </summary>
public sealed class OnCallDutyEquivalenceTests : IAsyncLifetime
{
    private static readonly string[] Rows = { "dutytype-0", "dutytype-1", "dutytype-5" };

    private H _h = null!;
    private W World => _h.World;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static bool Allowed(IActionResult result, string what)
    {
        var status = H.StatusOf(result);
        // 409 = authorized, then lost the version check (authorize first, compare after).
        if (status is 200 or 201 or 409)
            return true;
        if (status is 403 or 404)
            return false;
        throw new Xunit.Sdk.XunitException($"{what}: unexpected HTTP {status}");
    }

    [Theory]
    [InlineData(W.Area1)]
    [InlineData(W.Area2)]
    [InlineData(W.Area3)]
    public async Task TheGridsFlags_AreTheEndpointsDecisions_ForEveryPersonaAndAnchor(int areaId)
    {
        var calendar = CalendarRef.OnDuty(areaId);
        var anchors = new List<(string? RowId, CellAnchor Anchor)> { (null, H.Header(calendar)) };
        anchors.AddRange(Rows.Select(id => (RowId: (string?)id,
            Anchor: new CellAnchor(calendar, AnnotationAnchorKind.DutySlot, W.D, int.Parse(id.AsSpan("dutytype-".Length))))));
        foreach (var (_, anchor) in anchors)
            await _h.SaveFreeTextAsync(anchor, "seeded", 0, areaId == W.Area3 ? W.PP2Manager : W.POwner);

        var mismatches = new List<string>();
        int writers = 0, noteWriters = 0, readers = 0, hidden = 0;
        foreach (var persona in W.PersonaIds)
        {
            CalendarAnnotationGrid? grid;
            using (var caller = World.As(persona))
            {
                grid = await new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
                        new CalendarAnnotationService(caller.Db, new W.FixedTime(W.D)), new W.FixedTime(W.D))
                    .BuildAsync(AnnotationConfig.ForOnDuty(areaId)!, persona, W.D, W.D.AddDays(6), Rows);
            }

            foreach (var (rowId, anchor) in anchors)
            {
                var cell = grid?.Cell(anchor.Kind, anchor.Date, anchor.TargetId);
                var viewRead = cell is not null;
                var viewWrite = rowId is null ? grid?.HeaderWritable == true : grid?.Row(rowId)?.Writable == true;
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
                if (rowId is not null || endpointRead) // a header that is not drawn has no flag to compare when nothing is readable
                    Compare("Free Text (row/header flag / POST FreeText)", viewWrite, endpointWrite);
                Compare("Free Text (the cell's pencil / POST FreeText)", viewCellWrite, endpointWrite);
                Compare("Free Text (GET Cell canWriteFreeText / POST FreeText)", panelWrite, endpointWrite);
                Compare("Add note (the cell's flag / POST Note)", viewAddNote, endpointAddNote);
                Compare("Add note (GET Cell canAddNote / POST Note)", panelAddNote, endpointAddNote);

                if (endpointRead) readers++; else hidden++;
                if (endpointWrite) writers++;
                if (endpointAddNote) noteWriters++;
            }
        }

        mismatches.Should().BeEmpty();
        noteWriters.Should().BeGreaterThanOrEqualTo(writers);
        if (areaId == W.Area3)
        {
            // NT-34 / NT-55: Project 2's calendar answers 404 to every Project 1 persona, whatever their grants.
            readers.Should().BeLessThan(anchors.Count * 2, "only Project 2 personas read Area 3");
            hidden.Should().BeGreaterThan(readers);
        }
        else
        {
            readers.Should().BeGreaterThan(0);
            writers.Should().BeGreaterThan(0);
        }
    }
}
