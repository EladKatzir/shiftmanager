using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.ViewComponents;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// OV-01 + SEC-1 (binding): what the Overview grid's MARKUP carries for each viewer persona. The person anchors of an Overview
/// grid (the row's <c>data-anchor-*</c>, the previews, the note markers and their counts) are a new surface; for every viewer
/// the markup must hold annotations only for the rows that viewer may read:
/// <list type="bullet">
/// <item>the desk's own viewers (its active desk): every person of the desk, inactive and job-typeless people included;</item>
/// <item>a "Team projection" viewer (<see cref="CalendarReadOnlyReason.TeamProjection"/>, decided by the resolver only): the people
/// the Team page lists (<see cref="ITeamProjectionRoster"/>) and nobody else, all of it read-only;</item>
/// <item>a viewer who cannot view the desk at all: no annotation surface.</item>
/// </list>
/// Each case asks the grid for the WIDEST row set a page could hand it (the whole Overview roster of Desk1, inactive people
/// included) through the real grid component, grid builder, resolver, authorizer and roster gate over real SQLite, and renders
/// the real <c>Default.cshtml</c> / <c>_CalendarRow.cshtml</c>.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class OverviewAnnotationMarkupTests : IAsyncLifetime
{
    private static readonly CalendarRef Desk1 = CalendarRef.Overview(W.Desk1);

    /// <summary>People of Desk1 the Team page lists (active, Standard, a job type of the molecule).</summary>
    private static readonly int[] ListedSamples = { W.Alice, W.Carol };

    /// <summary>People of Desk1's Overview the Team page does NOT list: inactive, and without a job type.</summary>
    private static readonly int[] HiddenSamples = { W.Ina, W.Rina };

    private readonly RazorPartialRenderer _renderer;
    private H _h = null!;
    private W World => _h.World;

    public OverviewAnnotationMarkupTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public async Task InitializeAsync()
    {
        _h = await H.CreateAsync();
        foreach (var person in ListedSamples.Concat(HiddenSamples))
        {
            await _h.SaveFreeTextAsync(H.Person(Desk1, person), "FT-SECRET-" + person, 0, W.PEmployee);
            await _h.CreateNoteAsync(H.Person(Desk1, person), "NOTE-SECRET-" + person, W.PEmployee);
        }
        await _h.SaveFreeTextAsync(H.Header(Desk1), "DESK-HEADER-TEXT", 0, W.PEmployee);
    }

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>The whole Overview roster of Desk1 (the validator's roster: inactive people included).</summary>
    private List<int> Desk1Roster() =>
        // SECURITY-AUDITED: SAFE — test-only read of the Overview roster predicate for one desk.
        CalendarRosterQueries.UsersForOverview(World.Db.Users.IgnoreQueryFilters(), W.Desk1).Select(u => u.Id).OrderBy(id => id).ToList();

    /// <summary>The people the Team page lists for Desk1, by the page's own predicate (not through the gate under test).</summary>
    private async Task<HashSet<int>> TeamListedAsync()
    {
        var jobTypes = (await W.JobTypes(World.Db).GetJobTypesForMoleculeAsync(W.Molecule1)).Select(j => j.Id).ToList();
        // SECURITY-AUDITED: SAFE — test-only read of the Team page's predicate for one desk.
        return CalendarRosterQueries.UsersForTeam(World.Db.Users.IgnoreQueryFilters(), W.Desk1, jobTypes).Select(u => u.Id).ToHashSet();
    }

    private static ExcelCalendarRow PersonRow(int userId) => new() { Id = $"user-{userId}", Label = "PERSON-" + userId };

    private sealed record Rendered(ExcelCalendarTableViewModel Model, string Html, CalendarContext Context);

    /// <summary>Desk1's Overview grid for <paramref name="userId"/> through the real component and builder, rendered.</summary>
    private async Task<Rendered> RenderAsync(int userId, int? switchedDesk = null, bool readOnly = false, bool canEnterTimeOff = false,
        IEnumerable<ExcelCalendarRow>? rows = null, bool switchOn = true)
    {
        using var caller = World.As(userId, switchedDesk);
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(switchOn);
        var context = await W.Resolver(caller).ResolveAsync(Desk1.ScopeKey, userId);

        var rowList = (rows ?? Desk1Roster().Select(PersonRow)).ToList();
        var model = new ExcelCalendarTableViewModel
        {
            StartDate = W.D,
            EndDate = W.D.AddDays(6),
            ViewMode = "week",
            CalendarType = "overview",
            Rows = rowList,
            TotalRows = rowList.Count + 1,
            IsReadOnly = readOnly,
            CanEnterTimeOff = canEnterTimeOff,
            AnnotationConfig = switchOn ? new AnnotationConfig { ScopeKey = Desk1.ScopeKey, CalendarKey = Desk1.CalendarKey } : null
        };
        var builder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(caller.Db, new W.FixedTime(W.D)), new W.FixedTime(W.D),
            teamRoster: new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)), db: caller.Db);
        var component = new ExcelCalendarTableViewComponent(Mock.Of<ICalendarRowOrderService>(),
            Mock.Of<ICalendarColumnWidthService>(), feature.Object, builder)
        {
            ViewEngine = Mock.Of<Microsoft.AspNetCore.Mvc.ViewEngines.ICompositeViewEngine>(),
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext
                {
                    HttpContext = caller.Http,
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
                }
            }
        };
        await component.InvokeAsync(model);
        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, model);
        return new Rendered(model, html, context);
    }

    /// <summary>The markup of one row: its opening tag and everything up to its closing tag.</summary>
    private static (string Tag, string Body) Row(string html, int userId)
    {
        var m = Regex.Match(html, "(<tr data-row-id=\"user-" + userId + "\"[^>]*>)(.*?)</tr>", RegexOptions.Singleline);
        m.Success.Should().BeTrue("the row of user {0} renders", userId);
        return (m.Groups[1].Value, m.Groups[2].Value);
    }

    private static void ShouldCarryNothingOf(string html, int person)
    {
        html.Should().NotContain("FT-SECRET-" + person);
        html.Should().NotContain("NOTE-SECRET-" + person);
        var (tag, body) = Row(html, person);
        tag.Should().NotContain("data-anchor", "a row the viewer may not read is no anchor: no kind, no target, no writable flag");
        body.Should().NotContain("cal-annot", "no preview, no pencil");
        body.Should().NotContain("cal-notes-marker", "no note marker, no count");
    }

    private static void ShouldCarryTheTextOf(string html, int person, bool writable)
    {
        var (tag, body) = Row(html, person);
        tag.Should().Contain("data-anchor-kind=\"person\"").And.Contain($"data-anchor-target=\"{person}\"")
            .And.Contain($"data-anchor-writable=\"{(writable ? "true" : "false")}\"");
        body.Should().Contain("FT-SECRET-" + person);
        body.Should().Contain("cal-notes-marker", "the note count of a readable person is shown");
        body.Should().NotContain("NOTE-SECRET-" + person, "a note's text is never in the grid: only its count");
    }

    // ---- the persona table -----------------------------------------------------------------------------------------------------

    /// <summary>viewer, switched desk (0 = none), expected: "own-writer" | "own-reader" | "projection" | "none".</summary>
    public static IEnumerable<object[]> Personas() => new[]
    {
        new object[] { "desk member, writer (Employee)", W.PEmployee, 0, "own-writer" },
        new object[] { "desk member, Lead", W.PLead, 0, "own-writer" },
        new object[] { "desk member, reader (WriteOverviewNotes revoked)", W.PTemplateless, 0, "own-reader" },
        new object[] { "molecule admin of the desk's molecule, own desk", W.PMoleculeAdmin, 0, "own-writer" },
        new object[] { "Owner, own desk", W.POwner, 0, "own-writer" },
        new object[] { "another desk of the same molecule, with the Team page (Director of Desk2)", W.POtherDeskDirector, 0, "projection" },
        new object[] { "molecule admin, active desk switched to Desk2", W.PMoleculeAdmin, W.Desk2, "projection" },
        new object[] { "another desk of the same molecule, without the Team page (Bob, Desk2)", W.Bob, 0, "none" },
        new object[] { "another molecule (admin of Molecule 2)", W.POtherMoleculeAdmin, 0, "none" },
        new object[] { "another Project", W.PP2Manager, 0, "none" },
    };

    [Theory]
    [MemberData(nameof(Personas))]
    public async Task TheMarkup_HoldsAnnotations_OnlyForTheRowsTheViewerMayRead(string persona, int viewer, int switchedDesk, string expected)
    {
        if (expected == "own-reader")
            World.RevokeAll(viewer, "WriteOverviewNotes");
        var listed = await TeamListedAsync();
        listed.Should().Contain(ListedSamples).And.NotContain(HiddenSamples, "the fixture: who the Team page lists");

        var r = await RenderAsync(viewer, switchedDesk == 0 ? null : switchedDesk);

        switch (expected)
        {
            case "own-writer":
            case "own-reader":
            {
                var writable = expected == "own-writer";
                r.Context.CanView.Should().BeTrue(persona);
                r.Context.ReadOnlyReason.Should().BeNull("{0}: the active desk is no projection", persona);
                foreach (var person in ListedSamples.Concat(HiddenSamples))
                    ShouldCarryTheTextOf(r.Html, person, writable);
                r.Html.Should().Contain("DESK-HEADER-TEXT");
                r.Html.Contains("cal-annot__edit", StringComparison.Ordinal).Should().Be(writable, "{0}: pencils only for a writer", persona);
                r.Html.Contains("data-anchor-writable=\"true\"", StringComparison.Ordinal).Should().Be(writable);
                break;
            }
            case "projection":
            {
                r.Context.ReadOnlyReason.Should().Be(CalendarReadOnlyReason.TeamProjection, persona);
                foreach (var person in ListedSamples)
                    ShouldCarryTheTextOf(r.Html, person, writable: false);
                foreach (var person in HiddenSamples)
                    ShouldCarryNothingOf(r.Html, person);
                // Every row of the desk's roster: an anchor exactly when the Team page lists the person.
                foreach (var person in Desk1Roster())
                    Row(r.Html, person).Tag.Contains("data-anchor-kind", StringComparison.Ordinal).Should().Be(listed.Contains(person),
                        "{0}: user {1} is {2} by the Team page", persona, person, listed.Contains(person) ? "listed" : "not listed");
                r.Model.Annotations!.Cells.Keys.Where(k => k.Kind == AnnotationAnchorKind.PersonDay).Select(k => k.TargetId)
                    .Should().OnlyContain(id => listed.Contains(id), "the model the grid renders from holds listed people only");
                r.Html.Should().NotContain("data-anchor-writable=\"true\"", "a projection is read-only");
                r.Html.Should().NotContain("cal-annot__edit", "no pencil on a projection");
                r.Html.Should().NotContain("data-annotation-write-from");
                break;
            }
            default:
            {
                r.Context.CanView.Should().BeFalse("{0}: the resolver refuses the desk", persona);
                r.Model.Annotations.Should().BeNull();
                r.Model.AnnotationConfig!.Enabled.Should().BeFalse("the surface is off for the render");
                r.Html.Should().NotContain("SECRET").And.NotContain("DESK-HEADER-TEXT");
                r.Html.Should().NotContain("data-anchor").And.NotContain("cal-annot").And.NotContain("cal-notes-marker")
                    .And.NotContain("data-annotation-scope");
                break;
            }
        }
    }

    [Fact]
    public async Task WithoutTheRosterGate_AProjectionGetsNoSurfaceAtAll()
    {
        // The gate is not optional: a builder constructed without it (a test, a forgotten registration) must not fall back to
        // "everybody" on a Team projection.
        using var caller = World.As(W.POtherDeskDirector);
        var builder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(caller.Db, new W.FixedTime(W.D)), new W.FixedTime(W.D));

        var grid = await builder.BuildAsync(new AnnotationConfig { ScopeKey = Desk1.ScopeKey, CalendarKey = Desk1.CalendarKey },
            W.POtherDeskDirector, W.D, W.D.AddDays(6), Desk1Roster().Select(id => $"user-{id}"));

        grid.Should().BeNull();
    }

    [Fact]
    public async Task ARowThatIsNotAPersonOfTheDesk_IsNoAnchor_EvenForTheDesksOwnViewer()
    {
        await _h.SaveFreeTextAsync(H.Person(CalendarRef.Overview(W.Desk2), W.Bob), "FT-SECRET-BOB", 0, W.POtherDeskDirector);

        var r = await RenderAsync(W.PEmployee, rows: new[] { PersonRow(W.Alice), PersonRow(W.Bob), PersonRow(W.Mila) });

        Row(r.Html, W.Alice).Tag.Should().Contain("data-anchor-kind=\"person\"");
        Row(r.Html, W.Bob).Tag.Should().NotContain("data-anchor", "Bob is a person of Desk2");
        Row(r.Html, W.Mila).Tag.Should().NotContain("data-anchor", "a Mil account is on no Overview roster");
        r.Html.Should().NotContain("FT-SECRET-BOB");
    }

    // ---- the cell: text beside chips and beside a legacy note ------------------------------------------------------------------

    [Fact]
    public async Task TheFreeText_IsVisibleBesideAShiftChip_AndBesideALegacyNote_WithDistinctMarkup()
    {
        var row = PersonRow(W.Alice);
        row.Cells[W.D] = new ExcelCalendarCell
        {
            Note = "LEGACY-C-TEXT",
            Assignments = { new ExcelCalendarAssignment { Id = 0, Name = "Morning", Role = "shift", UserId = W.Alice, DetailsType = "shift" } }
        };

        var r = await RenderAsync(W.PEmployee, rows: new[] { row });
        var body = Row(r.Html, W.Alice).Body;

        body.Should().Contain("excel-calendar__assignment").And.Contain("Morning");
        body.Should().Contain("FT-SECRET-" + W.Alice, "Overview Free Text is never hidden by chips");
        body.Should().Contain("<span class=\"excel-calendar__note\" title=\"LEGACY-C-TEXT\">LEGACY-C-TEXT</span>", "the legacy note keeps its own element");
        Regex.IsMatch(body, "class=\"cal-annot[^\"]*\"").Should().BeTrue("the annotation layer is its own element");
        body.IndexOf("excel-calendar__note", StringComparison.Ordinal).Should().BeLessThan(body.IndexOf("cal-annot", StringComparison.Ordinal),
            "the layer is a sibling after the cell content, not inside the chip list");
        body.Should().Contain("data-details-type=\"shift\"", "an Overview chip says what it is with the switch on");
        body.Should().NotContain("data-details-id", "it has no id of its own: it is resolved by its cell");
    }

    // ---- the + button (DEF-OVPLUS) -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, false, false, false)]   // switch on, note writer who may not enter time off: no +
    [InlineData(true, false, true, true)]     // switch on, may enter time off: +
    [InlineData(true, true, false, false)]    // switch on, read-only viewer: no + (as today)
    [InlineData(false, false, false, true)]   // switch off: today's rule (a note writer sees +)
    [InlineData(false, true, false, false)]   // switch off, read-only: none (today's rule)
    [InlineData(false, true, true, true)]     // switch off, read-only with time off: + (today's rule)
    public async Task ThePlusButton_IsOfferedOnOverview_OnlyToAViewerWhoHasAnActionBehindIt(bool switchOn, bool readOnly,
        bool canEnterTimeOff, bool expected)
    {
        var r = await RenderAsync(W.PEmployee, readOnly: readOnly, canEnterTimeOff: canEnterTimeOff,
            rows: new[] { PersonRow(W.Alice) }, switchOn: switchOn);

        r.Html.Contains("excel-calendar__add-btn", StringComparison.Ordinal).Should().Be(expected);
    }

    // ---- the header with no rows -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task WithNoRows_TheGridStillRendersItsDateHeaders_WithTheHeaderText_AndAWritersPencil()
    {
        var r = await RenderAsync(W.PEmployee, rows: Array.Empty<ExcelCalendarRow>());

        r.Html.Should().Contain("excel-calendar__header-day").And.Contain("DESK-HEADER-TEXT");
        r.Html.Should().Contain("cal-annot__edit", "a writer's header carries its pencil even when the grid has no rows");
        r.Html.Should().NotContain("<tr data-row-id");
    }

    [Fact]
    public void ThePage_RendersTheGridWithNoRows_OnlyWithTheSwitchOn()
    {
        var page = CssTestHelpers.ReadRepoFile("Pages", "Calendar", "Overview.cshtml");

        page.Should().Contain("@if (Model.CalendarData.Rows.Any())", "the switch-off page keeps its structure");
        Regex.IsMatch(page, @"else\s*\{\s*(?:@\*.*?\*@\s*)?if \(modeConfig is not null\)\s*\{.*?Component\.InvokeAsync\(""ExcelCalendarTable"", Model\.CalendarData\)",
            RegexOptions.Singleline).Should().BeTrue("with the switch on the header (and its Free Text) renders above the empty state");
        page.Should().Contain("overview-calendar__empty", "the empty state stays");
    }

    // ---- the page's script wiring ------------------------------------------------------------------------------------------------

    [Fact]
    public void ThePage_LoadsTheNotesScriptBeforeItsInit_AndBindsNoHandlerPerCell()
    {
        var page = CssTestHelpers.ReadRepoFile("Pages", "Calendar", "Overview.cshtml");

        var script = page.IndexOf("<script src=\"~/js/calendar-overview-notes.js\" asp-append-version=\"true\"></script>", StringComparison.Ordinal);
        var init = page.IndexOf("window.CalendarOverviewNotes && window.CalendarOverviewNotes.init({", StringComparison.Ordinal);
        var modeAssets = page.IndexOf("<partial name=\"_CalendarModeAssets\" model=\"modeConfig\" />", StringComparison.Ordinal);
        script.Should().BeGreaterThan(0);
        init.Should().BeGreaterThan(script, "the inline init runs after the file that defines it");
        script.Should().BeGreaterThan(modeAssets, "the router (calendar-modes.js) and the editor are loaded before the notes script");
        Regex.Matches(page, @"@if \(Model\.CanEditNotes \|\| modeConfig is not null\)").Count.Should().Be(2,
            "the script and its init render for a note writer, and for everybody once the switch is on (a trainee's own day)");
        page.Should().NotContain("addEventListener('dblclick'", "the double-click is one delegated handler in calendar-overview-notes.js");
        page.Should().NotContain("document.getElementById('noteText').value = ''", "C3: the page no longer empties the note before the delete");
        page.Should().Contain("onclick=\"deleteNote()\"").And.Contain("onclick=\"saveNote()\"").And.Contain("onclick=\"closeNoteModal()\"");

        var js = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-overview-notes.js");
        Regex.Matches(js, @"addEventListener\('dblclick'").Count.Should().Be(1);
        js.Should().Contain("document.addEventListener('dblclick', onDoubleClick)");
        js.Should().NotContain("alert(").And.NotContain("window.confirm(");
        foreach (var name in new[] { "openNoteModal", "closeNoteModal", "saveNote", "deleteNote" })
            js.Should().Contain($"window.{name} = {name};");
    }

    // ---- fix round 1 (merge of UI-06): the drafter's staged overlay goes through the same gate ------------------------------------

    [Fact]
    public async Task AStagedOverlay_OnATeamProjection_IsDrawnOnlyForTheListedPeople()
    {
        // Overview has no Draft Mode; the builder is shared, so the rule is proved here: a staged value of a person the Team
        // page does not list is never drawn, whatever the session stages (also on a cell with no live content).
        using var caller = World.As(W.POtherDeskDirector);
        const int session = 9;
        StagedAnnotationView Staged(int id, int person, DateOnly date, string text) => new(id,
            ShiftManager.Models.Annotations.DraftAnnotationOp.FreeTextSet, H.Person(Desk1, person, date), null, null, text, 0, DateTime.UtcNow);
        var staging = new Mock<IDraftAnnotationStaging>();
        staging.Setup(s => s.CheckSessionAsync(session, W.POtherDeskDirector)).ReturnsAsync(DraftSessionAccess.Active);
        staging.Setup(s => s.GetStagedAsync(session)).ReturnsAsync(new[]
        {
            Staged(1, W.Alice, W.D.AddDays(1), "STAGED-LISTED"),      // no live content on that day
            Staged(2, W.Ina, W.D, "STAGED-HIDDEN-ON-LIVE-CELL"),      // Ina has live content on D
            Staged(3, W.Rina, W.D.AddDays(1), "STAGED-HIDDEN-BLANK")  // nothing live on that day
        });
        var builder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(caller.Db, new W.FixedTime(W.D)), new W.FixedTime(W.D), staging.Object,
            new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)), caller.Db);

        var grid = await builder.BuildAsync(
            new AnnotationConfig { ScopeKey = Desk1.ScopeKey, CalendarKey = Desk1.CalendarKey, DraftSessionId = session },
            W.POtherDeskDirector, W.D, W.D.AddDays(6), Desk1Roster().Select(id => $"user-{id}"));

        staging.Verify(s => s.GetStagedAsync(session), Times.Once, "the overlay was read: the test is not vacuous");
        grid!.Cell(AnnotationAnchorKind.PersonDay, W.D.AddDays(1), W.Alice)!.Staged!.Text.Should().Be("STAGED-LISTED");
        grid.Cells.Keys.Should().NotContain(k => k.TargetId == W.Ina || k.TargetId == W.Rina,
            "no cell, live or staged, of a person the Team page does not list");
        grid.Cells.Values.Where(v => v.Staged is not null).Select(v => v.Staged!.Text).Should().Equal("STAGED-LISTED");
    }
}
