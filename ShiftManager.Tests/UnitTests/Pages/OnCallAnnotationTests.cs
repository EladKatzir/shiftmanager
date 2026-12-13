using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// OD-01 (behind FF_CALENDAR_ANNOTATIONS): what the On-Call page draws as annotations, through the REAL page model
/// (<c>OnGetAsync</c>), the real mode configuration and the real grid component / grid builder over real SQLite
/// (<see cref="OnCallPageKit"/>):
/// <list type="bullet">
/// <item>the calendar is <c>onduty:{AreaId}</c> of the SHOWN area; no area, or an area outside the caller's Project (DEF-OCAREA:
/// the page still lists it for a ViewAllAreas holder), draws no annotation surface at all;</item>
/// <item>the rows of the grid are the page's duty types (built-in 0/1 and the ACTIVE custom ones) as DutySlot anchors, the
/// header an anchor; Free Text writers are the on-call editors of the area (PDR-14: self-scoped excluded), notes any viewer;</item>
/// <item>a slot's text is the slot's, not the assignee's: it stays while the people on the duty change; a duty type that is
/// deactivated later keeps its stored annotation but the row (and so the annotation) is not drawn;</item>
/// <item>the page query-count pin (05 section 14): one render reads the annotation tables exactly twice, as the other calendars.</item>
/// </list>
/// The grid flags equal the endpoints' decisions: <c>OnCallDutyEquivalenceTests</c>.
/// </summary>
public sealed class OnCallAnnotationTests : IDisposable
{
    private const string Preferences = "UserCalendarModePreferences";
    private const string Staged = "DraftAnnotationChanges";
    private const string Sessions = "DraftSessions";

    private static readonly DateOnly D = W.D;
    private static readonly CalendarRef Area1 = CalendarRef.OnDuty(W.Area1);

    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    private async Task SeedAsync()
    {
        await _world.SeedPersonasAsync();
        _world.Db.ChangeTracker.Clear();
    }

    private async Task SaveTextAsync(CellAnchor anchor, string text, int editor)
    {
        await new CalendarAnnotationService(_world.Db, new W.FixedTime(D)).SaveFreeTextAsync(anchor, text, 0, editor);
        _world.Db.ChangeTracker.Clear();
    }

    private static CellAnchor Duty(int typeValue, DateOnly? date = null, CalendarRef? calendar = null) =>
        new(calendar ?? Area1, AnnotationAnchorKind.DutySlot, date ?? D, typeValue);

    private static CellAnchor Header(DateOnly? date = null) => new(Area1, AnnotationAnchorKind.DateHeader, date ?? D, 0);

    private static IEnumerable<string> RowIds(OnCallModel model) => model.CalendarData.Rows.Select(r => r.Id);

    // ---- the calendar of the page ---------------------------------------------------------------------------------------

    [Fact]
    public async Task TheScope_IsTheShownArea_AndTheRowsAreTheActiveDutyTypes()
    {
        await SeedAsync();
        using var page = new OnCallPageKit(_world, W.PEmployee);

        var (model, config) = await page.RenderAsync();

        model.AreaId.Should().Be(W.Area1);
        config.Should().NotBeNull();
        config!.ScopeKey.Should().Be("onduty:1");
        config.Enabled.Should().BeTrue();
        // Hakam, Lead and the ACTIVE custom type (TypeValue 5); the retired type (6) has no row.
        RowIds(model).Should().Equal("dutytype-0", "dutytype-1", "dutytype-5");
        var grid = model.CalendarData.Annotations!;
        grid.Rows.Keys.Should().BeEquivalentTo("dutytype-0", "dutytype-1", "dutytype-5");
        grid.Rows.Values.Should().OnlyContain(r => r.Kind == AnnotationAnchorKind.DutySlot);
        grid.Rows["dutytype-5"].TargetId.Should().Be(5, "the anchor target is the duty TypeValue, not a row index");
    }

    [Fact]
    public async Task ADutyTypeAndTheHeader_CarryTheirStoredText_AndNotesCount()
    {
        await SeedAsync();
        await SaveTextAsync(Duty(0), "Backup if Noa sick", W.POnDutyManager);
        await SaveTextAsync(Header(), "Holiday week", W.POnDutyManager);
        var notes = new CalendarAnnotationService(_world.Db, new W.FixedTime(D));
        await notes.CreateNoteAsync(Duty(1), "call the base first", W.PEmployee);
        _world.Db.ChangeTracker.Clear();
        using var page = new OnCallPageKit(_world, W.PEmployee);

        var (model, _) = await page.RenderAsync();

        var grid = model.CalendarData.Annotations!;
        grid.Cell(AnnotationAnchorKind.DutySlot, D, 0)!.Preview.Should().Be("Backup if Noa sick");
        grid.Cell(AnnotationAnchorKind.DutySlot, D, 1)!.NoteCount.Should().Be(1);
        grid.Cell(AnnotationAnchorKind.DateHeader, D, 0)!.Preview.Should().Be("Holiday week");
        grid.Cell(AnnotationAnchorKind.DutySlot, D, 5).Should().BeNull("nothing stored there");
    }

    [Fact]
    public async Task AnAnnotation_OfAnotherArea_IsNeverDrawnOnThisOne()
    {
        await SeedAsync();
        await SaveTextAsync(Duty(0, calendar: CalendarRef.OnDuty(W.Area2)), "Area 2 only", W.Owner);
        using var page = new OnCallPageKit(_world, W.PEmployee);

        var (model, _) = await page.RenderAsync();

        model.CalendarData.Annotations!.Cells.Should().BeEmpty("annotations of area 2 live in onduty:2");
    }

    [Fact]
    public async Task WhoWrites_FreeTextByOnCallEditorsOfTheArea_NotesByEveryViewer()
    {
        // The Employee template (and every template above it) holds EditOnCallCalendar over the person's own area; the Assigner's
        // is desk-scoped (SameAsRole) and counts for the area it lies in (PDR-14); the Trainee template holds none.
        await SeedAsync();
        await SaveTextAsync(Duty(0), "seed", W.POwner);
        var seen = new Dictionary<int, (bool Rows, bool Header, bool Cell, bool Note)>();
        foreach (var persona in new[] { W.POnDutyManager, W.POwner, W.PEmployee, W.PLead, W.PAssigner, W.PTemplateless, W.PTrainee })
        {
            using var page = new OnCallPageKit(_world, persona);
            var (model, _) = await page.RenderAsync();
            var grid = model.CalendarData.Annotations;
            grid.Should().NotBeNull($"persona {persona} views Area 1");
            var cell = grid!.Cell(AnnotationAnchorKind.DutySlot, D, 0)!;
            seen[persona] = (grid.Rows.Values.All(r => r.Writable), grid.HeaderWritable, cell.CanWrite, cell.CanAddNote);
        }

        foreach (var writer in new[] { W.POnDutyManager, W.POwner, W.PEmployee, W.PLead, W.PAssigner, W.PTemplateless })
            seen[writer].Should().Be((true, true, true, true), $"persona {writer} is an on-call editor of Area 1");
        seen[W.PTrainee].Should().Be((false, false, false, true), "a Trainee: notes yes, Free Text no (not on a row, not on the header)");
    }

    // ---- no calendar: no area, or an area outside the Project --------------------------------------------------------------

    [Fact]
    public async Task WithoutAnArea_NoAnnotationSurfaceIsDrawn()
    {
        await SeedAsync();
        // The employee's desk belongs to no molecule, so the page has no area of its own to show.
        var desk = await _world.Db.Companies.SingleAsync(c => c.Id == W.Desk1);
        desk.MoleculeId = null;
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
        using var page = new OnCallPageKit(_world, W.PEmployee);

        var (model, config) = await page.RenderAsync();

        model.AreaId.Should().BeNull("the fixture really produced the no-area page");
        (config is null || !config.Enabled).Should().BeTrue("ForOnDuty(null) names no calendar");
        model.CalendarData.Annotations.Should().BeNull();
        model.CalendarData.AnnotationConfig?.Enabled.Should().NotBe(true);
    }

    [Fact]
    public async Task AProject2Area_ListedForAViewAllAreasHolder_IsNotAnnotatable_AndLeaksNothing()
    {
        await SeedAsync();
        await SaveTextAsync(Duty(0, calendar: CalendarRef.OnDuty(W.Area3)), "Project 2 secret", W.PP2Manager);
        using var page = new OnCallPageKit(_world, W.POwner);

        var (model, config) = await page.RenderAsync(areaId: W.Area3);

        // DEF-OCAREA: the page still offers the area and shows its duty rows to this caller.
        model.AreaId.Should().Be(W.Area3, "the page lists the area (existing behaviour)");
        (config is null || !config.Enabled).Should().BeTrue("the Project-bounded resolver says 404 for a Project 2 area");
        model.CalendarData.Annotations.Should().BeNull("no layer, no row anchor, no marker - nothing of Project 2");
    }

    // ---- the slot is independent of the assignments --------------------------------------------------------------------------

    private async Task<int> AssignAsync(int typeValue, DateOnly date, int userId)
    {
        var duty = new OnDuty { UserId = userId, Type = (OnDutyType)typeValue, Date = date, CreatedBy = W.Owner };
        _world.Db.OnDuties.Add(duty);
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
        return duty.Id;
    }

    private async Task CancelAsync(int onDutyId)
    {
        var duty = await _world.Db.OnDuties.SingleAsync(o => o.Id == onDutyId);
        duty.CanceledAt = DateTime.UtcNow;
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task ASlotText_StaysWhileTheAssigneeChanges()
    {
        await SeedAsync();
        await SaveTextAsync(Duty(0), "Backup if Noa sick", W.POnDutyManager);
        var first = await AssignAsync(0, D, W.Alice);
        async Task<string?> PreviewAsync()
        {
            using var page = new OnCallPageKit(_world, W.PEmployee);
            var (model, _) = await page.RenderAsync();
            return model.CalendarData.Annotations!.Cell(AnnotationAnchorKind.DutySlot, D, 0)?.Preview;
        }

        (await PreviewAsync()).Should().Be("Backup if Noa sick", "with Alice on duty");
        await CancelAsync(first);
        (await PreviewAsync()).Should().Be("Backup if Noa sick", "nobody on duty");
        await AssignAsync(0, D, W.Bob);
        (await PreviewAsync()).Should().Be("Backup if Noa sick", "with Bob on duty");
        (await _world.Db.CalendarFreeTexts.CountAsync()).Should().Be(1, "assignments never write or move the text");
    }

    [Fact]
    public async Task ADeactivatedDutyType_KeepsItsAnnotation_ButTheRowIsHidden()
    {
        await SeedAsync();
        await SaveTextAsync(Duty(5), "Katzin: bring the radio", W.POnDutyManager);
        async Task<(IEnumerable<string> Rows, CellAnnotationView? Cell)> RenderAsync()
        {
            using var page = new OnCallPageKit(_world, W.PEmployee);
            var (model, _) = await page.RenderAsync();
            return (RowIds(model).ToList(), model.CalendarData.Annotations!.Cell(AnnotationAnchorKind.DutySlot, D, 5));
        }

        (await RenderAsync()).Cell!.Preview.Should().Be("Katzin: bring the radio");

        var type = await _world.Db.OnDutyTypeConfigs.SingleAsync(t => t.TypeValue == 5);
        type.IsActive = false;
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();

        var hidden = await RenderAsync();
        hidden.Rows.Should().NotContain("dutytype-5");
        hidden.Cell.Should().BeNull("the row is not drawn, so neither is its annotation");
        (await _world.Db.CalendarFreeTexts.CountAsync(t => t.AnchorKind == AnnotationAnchorKind.DutySlot && t.TargetId == 5)).Should().Be(1, "the anchor is kept");

        type = await _world.Db.OnDutyTypeConfigs.SingleAsync(t => t.TypeValue == 5);
        type.IsActive = true;
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
        (await RenderAsync()).Cell!.Preview.Should().Be("Katzin: bring the radio", "reactivated: back as it was");
    }

    // ---- the draft case (UI-06 covers On-Call) ------------------------------------------------------------------------------------

    [Fact]
    public async Task InADraft_AStagedDutyText_IsShownToItsDrafterOnly_WithTheDraftMarker()
    {
        await SeedAsync();
        await SaveTextAsync(Duty(0), "live text", W.POnDutyManager);
        var session = new DraftSession
        {
            OwnerUserId = W.POnDutyManager, Surface = DraftSurface.OnCall, AreaId = W.Area1,
            WeekStart = D, WeekEnd = D.AddDays(6), Status = DraftSessionStatus.Active
        };
        _world.Db.DraftSessions.Add(session);
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();

        async Task<CellAnnotationView?> CellAsync(int persona)
        {
            using var page = new OnCallPageKit(_world, persona);
            var model = page.Model();
            await model.OnGetAsync();
            model.ActiveDraftId = session.Id;                    // what the page's draft overlay sets for the drafter
            var config = await page.ModeConfigAsync(model);
            model.CalendarData.AnnotationConfig = config;
            await page.InvokeGridAsync(model.CalendarData);
            return model.CalendarData.Annotations?.Cell(AnnotationAnchorKind.DutySlot, D, 0);
        }

        // Stage as the drafter (the real staging service, the real authorizer).
        using (var drafter = _world.As(W.POnDutyManager))
        {
            var staging = new DraftAnnotationStaging(drafter.Db, W.Resolver(drafter), W.Authorizer(drafter),
                new CalendarAnnotationService(drafter.Db, new W.FixedTime(D)),
                Moq.Mock.Of<ShiftManager.Hubs.ICalendarNotificationService>(), Moq.Mock.Of<IAuditLogService>(),
                new TeamProjectionRoster(drafter.Db, W.JobTypes(drafter.Db)), new W.FixedTime(D),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<DraftAnnotationStaging>.Instance);
            var result = await staging.StageFreeTextAsync(session.Id, Duty(0), "staged text", W.POnDutyManager, 1);
            result.Should().NotBeNull();
        }
        _world.Db.ChangeTracker.Clear();

        var mine = await CellAsync(W.POnDutyManager);
        mine!.Preview.Should().Be("live text", "the live value stays the value");
        mine.Staged.Should().NotBeNull("the drafter sees their staged value with the draft marker");
        mine.Staged!.Text.Should().Be("staged text");

        var theirs = await CellAsync(W.PEmployee);
        theirs!.Staged.Should().BeNull("a staged value is its owner's alone");
        theirs.Preview.Should().Be("live text");
    }

    // ---- the page query-count pin ---------------------------------------------------------------------------------------------------

    private static void ShouldBeTheBudget(AnnotationQueryCounter counter, string because)
    {
        counter.CountFor("CalendarFreeTexts").Should().Be(1, because);
        counter.CountFor("CalendarCellNotes").Should().Be(1, because);
        counter.CountFor("CalendarFreeTextRevisions").Should().Be(0, "a render never reads history");
        counter.CountFor("CalendarCellNoteRevisions").Should().Be(0, "a render never reads history");
        counter.AnnotationContentCommands.Should().HaveCount(2, because);
        counter.CountFor(Preferences).Should().Be(1, "the stored mode is one read of its own (not an annotation query)");
        counter.CountFor(Staged).Should().Be(0, "no draft is active: nothing staged is read");
        counter.CountFor(Sessions).Should().Be(0, "outside Draft Mode no draft session is looked for");
    }

    private async Task SeedManyAsync()
    {
        await SaveTextAsync(Header(), "Holiday week", W.POnDutyManager);
        foreach (var type in new[] { 0, 1, 5 })
            for (var i = 0; i < 4; i++)
            {
                await SaveTextAsync(Duty(type, D.AddDays(i)), $"text {type}/{i}", W.POnDutyManager);
                var notes = new CalendarAnnotationService(_world.Db, new W.FixedTime(D));
                await notes.CreateNoteAsync(Duty(type, D.AddDays(i)), $"note {type}/{i}", W.PEmployee);
                _world.Db.ChangeTracker.Clear();
            }
    }

    [Theory]
    [InlineData(W.PEmployee)]
    [InlineData(W.POnDutyManager)]
    [InlineData(W.PTrainee)]
    public async Task OneRender_ReadsTheAnnotationTablesExactlyTwice(int persona)
    {
        await SeedAsync();
        await SeedManyAsync();
        var counter = new AnnotationQueryCounter();
        using var page = new OnCallPageKit(_world, persona, interceptor: counter);

        var (model, config) = await page.RenderAsync();

        config.Should().NotBeNull();
        model.CalendarData.Annotations!.Cells.Should().NotBeEmpty("the render really drew stored annotations");
        ShouldBeTheBudget(counter, "one range read per table, whatever the person");
    }

    [Fact]
    public async Task TheCount_DoesNotGrowWithTheData_AndTheRenderAddsNoOtherCommand()
    {
        async Task<(int Content, int Total)> RenderAsync()
        {
            var counter = new AnnotationQueryCounter();
            using var page = new OnCallPageKit(_world, W.PEmployee, interceptor: counter);
            await page.RenderAsync();
            ShouldBeTheBudget(counter, "the budget is a constant");
            return (counter.AnnotationContentCommands.Count, counter.Commands.Count);
        }

        await SeedAsync();
        var empty = await RenderAsync();
        await SeedManyAsync();
        var seeded = await RenderAsync();

        seeded.Content.Should().Be(empty.Content).And.Be(2);
        seeded.Total.Should().Be(empty.Total, "annotations add no command of any kind to the render");
    }

    [Fact]
    public async Task WithTheSwitchOff_TheRenderSendsNoCommandToAnyAnnotationOrDraftTable()
    {
        await SeedAsync();
        await SeedManyAsync();
        var off = new AnnotationQueryCounter();
        using (var page = new OnCallPageKit(_world, W.PEmployee, switchOn: false, interceptor: off))
        {
            var (model, config) = await page.RenderAsync();
            config.Should().BeNull();
            model.CalendarData.Annotations.Should().BeNull();
        }

        foreach (var table in new[] { "CalendarFreeTexts", "CalendarCellNotes", "CalendarFreeTextRevisions",
                     "CalendarCellNoteRevisions", Preferences, Staged, Sessions })
            off.CountFor(table).Should().Be(0, table);
    }
}
