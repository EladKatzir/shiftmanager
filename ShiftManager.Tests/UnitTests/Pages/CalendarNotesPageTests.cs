using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Moq;
using ShiftManager.Models;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-04: <c>/Calendar/Notes</c>, the full-screen Cell Notes page of a narrow screen. The page is a shell (title, the cell's
/// labels, back link, the empty root the script fills), so what the tests pin is its GATE and its SHELL:
/// <list type="bullet">
/// <item>every refusal is the same plain 404 — the switch off, a malformed or repeated query value, an unknown or unviewable
/// calendar (another molecule, another desk, another Project: never a 403, no title, no count);</item>
/// <item>the scope goes through the resolver BEFORE any grant decision or label lookup (strict mocks: nothing else is asked
/// of an unviewable scope);</item>
/// <item>a Team-visible desk reads with a read-only banner and no "Open in Overview"; the viewer's own desk gets the link;</item>
/// <item>hostile names are encoded in the real compiled page (rendered the way the view engine does, minus the layout) and
/// the note text of a deleted note appears nowhere on the page and is withheld by the endpoints the script reads (PDR-15);</item>
/// <item>a GET writes nothing.</item>
/// </list>
/// Real SQLite over <see cref="CalendarAnnotationWorld"/> with the real resolver, authorizer, validator and label service.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarNotesPageTests : IAsyncLifetime
{
    private const string PagePath = "/Pages/Calendar/Notes.cshtml";

    private readonly RazorPartialRenderer _host;
    private H _h = null!;

    public CalendarNotesPageTests(RazorPartialRenderer host) => _host = host;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    // ---- harness ---------------------------------------------------------------------------------------------------

    private sealed record Visit(IActionResult Result, NotesModel Model);

    private ICellLabelService RealLabels(W.Caller caller)
    {
        var names = new Mock<ICompanyLocalizationService>();
        names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return new CellLabelService(caller.Db, W.Validator(caller.Db), W.JobTypes(caller.Db), names.Object, caller.Tenant, localizer.Object);
    }

    private Mock<IAnnotationFeature> Feature()
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(() => _h.SwitchOn);
        return feature;
    }

    private async Task<Visit> VisitAsync(int userId, string query, int? switchedDesk = null, Action<W.Caller>? tweak = null)
    {
        using var caller = _h.World.As(userId, switchedDesk);
        tweak?.Invoke(caller);
        caller.Http.Request.Method = "GET";
        caller.Http.Request.QueryString = new QueryString(query);
        var model = new NotesModel(Feature().Object, W.Resolver(caller), W.Authorizer(caller), RealLabels(caller))
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
        return new Visit(await model.OnGetAsync(), model);
    }

    private Task<Visit> VisitAsync(int userId, CellAnchor anchor, int? switchedDesk = null, string extra = "") =>
        VisitAsync(userId, H.CellQuery(anchor) + extra, switchedDesk);

    private static void Is404(Visit visit) => visit.Result.Should().BeOfType<NotFoundResult>();

    private static void IsPage(Visit visit) => visit.Result.Should().BeOfType<PageResult>();

    // ---- the gate --------------------------------------------------------------------------------------------------

    [Fact]
    public void ThePage_RequiresAuthentication_AndIsNeverCached()
    {
        typeof(NotesModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull("an anonymous visitor is sent to the normal login");
        var cache = typeof(NotesModel).GetCustomAttribute<ResponseCacheAttribute>();
        cache.Should().NotBeNull();
        cache!.NoStore.Should().BeTrue("the page names a cell: it must not be stored");
        cache.Location.Should().Be(ResponseCacheLocation.None);
    }

    [Fact]
    public async Task WhileTheSwitchIsOff_Is404_AndNothingElseIsAsked()
    {
        _h.SwitchOn = false;
        var resolver = new Mock<ICalendarScopeResolver>(MockBehavior.Strict);
        var authorizer = new Mock<ICalendarAnnotationAuthorizer>(MockBehavior.Strict);
        var labels = new Mock<ICellLabelService>(MockBehavior.Strict);
        using var caller = _h.World.As(W.PEmployee);
        caller.Http.Request.QueryString = new QueryString(H.CellQuery(H.Header(H.ShiftsM1)));
        var model = new NotesModel(Feature().Object, resolver.Object, authorizer.Object, labels.Object)
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };

        (await model.OnGetAsync()).Should().BeOfType<NotFoundResult>("a strict mock would throw if the page asked anything of a service");
    }

    [Fact]
    public async Task ACallerWithoutAUserId_Is404()
    {
        var visit = await VisitAsync(W.PEmployee, H.CellQuery(H.Header(H.ShiftsM1)),
            tweak: c => c.Http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("CompanyId", "1") }, "ui04-test")));

        Is404(visit);
    }

    [Theory]
    [InlineData("?kind=header&date=2026-12-13&target=0")]                                                        // no scope
    [InlineData("?scope=SHIFTS:1:1&kind=header&date=2026-12-13&target=0")]                                       // scope spelling
    [InlineData("?scope=shifts:1:1&kind=nonsense&date=2026-12-13&target=0")]                                     // kind
    [InlineData("?scope=shifts:1:1&kind=duty&date=2026-12-13&target=0")]                                         // kind the calendar does not have
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-13-40&target=0")]                                       // date
    [InlineData("?scope=shifts:1:1&kind=header&date=13-12-2026&target=0")]                                       // date shape
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-12-13")]                                                // no target
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-12-13&target=4")]                                       // header has target 0
    [InlineData("?scope=shifts:1:1&kind=person&date=2026-12-13&target=0")]                                       // person needs an id
    [InlineData("?scope=shifts:1:1&kind=person&date=2026-12-13&target=-5")]
    [InlineData("?scope=shifts:1:1&kind=person&date=2026-12-13&target=abc")]
    [InlineData("?scope=shifts:1:1&scope=shifts:1:2&kind=header&date=2026-12-13&target=0")]                      // repeated
    [InlineData("?scope=shifts:1:1&kind=header&kind=person&date=2026-12-13&target=0")]
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-12-13&date=2026-12-14&target=0")]
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-12-13&target=0&target=0")]
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-12-13&target=0&add=2")]                                 // add is exactly 1
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-12-13&target=0&add=1&add=1")]
    [InlineData("")]
    public async Task AMalformedQuery_Is404_WithNoHint(string query)
    {
        var visit = await VisitAsync(W.PEmployee, query);

        Is404(visit);
    }

    [Fact]
    public async Task CrossMolecule_CrossDesk_AndCrossProject_AreTheSame404_EvenForAnOwner()
    {
        await _h.SaveFreeTextAsync(H.Header(H.ShiftsM1), "hidden title", 0, W.PMoleculeAdmin);

        Is404(await VisitAsync(W.POtherMoleculeAdmin, H.Header(H.ShiftsM1)));
        Is404(await VisitAsync(W.POtherMoleculeAdmin, H.Header(H.OverviewDesk1)));
        Is404(await VisitAsync(W.PP2Manager, H.Header(H.ShiftsM1)));
        Is404(await VisitAsync(W.Owner, H.Header(CalendarRef.Shifts(W.Molecule4, W.P2Job))));
        Is404(await VisitAsync(W.Owner, H.Header(H.ShiftsM1), switchedDesk: W.Desk4));
        Is404(await VisitAsync(W.PEmployee, H.Header(CalendarRef.Shifts(9999, null))), "a calendar that does not exist is the same answer");
    }

    private static void Is404(Visit visit, string because) => visit.Result.Should().BeOfType<NotFoundResult>(because);

    [Fact]
    public async Task TheScopeIsResolvedFirst_AnUnviewableOneIsNeverGivenToTheAuthorizerOrTheLabels()
    {
        var resolver = new Mock<ICalendarScopeResolver>(MockBehavior.Strict);
        resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(CalendarContext.NotFound);
        var authorizer = new Mock<ICalendarAnnotationAuthorizer>(MockBehavior.Strict);
        var labels = new Mock<ICellLabelService>(MockBehavior.Strict);
        using var caller = _h.World.As(W.PEmployee);
        caller.Http.Request.QueryString = new QueryString(H.CellQuery(H.Header(H.ShiftsM1)));
        var model = new NotesModel(Feature().Object, resolver.Object, authorizer.Object, labels.Object)
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };

        (await model.OnGetAsync()).Should().BeOfType<NotFoundResult>();

        resolver.Verify(r => r.ResolveAsync("shifts:1:1", W.PEmployee), Times.Once, "the scope was derived from the query, for the caller");
    }

    [Fact]
    public async Task TheLabelsAreNeverRead_WhenTheCallerMayNotReadTheCell()
    {
        // S-M2: resolver (viewable) -> permissions -> CanRead(anchor) -> only then the labels. A caller who can view the calendar but
        // may not read the anchor's kind gets the plain 404 and the label service is never asked (a strict mock throws if it is).
        var resolver = new Mock<ICalendarScopeResolver>(MockBehavior.Strict);
        resolver.Setup(r => r.ResolveAsync("shifts:1:1", W.PEmployee)).ReturnsAsync(CalendarContext.Viewable(H.ShiftsM1, W.Project1));
        var authorizer = new Mock<ICalendarAnnotationAuthorizer>(MockBehavior.Strict);
        authorizer.Setup(a => a.GetPermissionsAsync(It.IsAny<CalendarContext>(), W.PEmployee))
            .ReturnsAsync(CalendarAnnotationPermissions.None(W.PEmployee));
        var labels = new Mock<ICellLabelService>(MockBehavior.Strict);
        using var caller = _h.World.As(W.PEmployee);
        caller.Http.Request.QueryString = new QueryString(H.CellQuery(H.Header(H.ShiftsM1)));
        var model = new NotesModel(Feature().Object, resolver.Object, authorizer.Object, labels.Object)
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };

        (await model.OnGetAsync()).Should().BeOfType<NotFoundResult>();

        authorizer.Verify(a => a.GetPermissionsAsync(It.IsAny<CalendarContext>(), W.PEmployee), Times.Once);
        labels.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ATeamOnlyViewer_IsNotTold_WhoAHiddenPersonIs_OnTheNotesPage()
    {
        // S-I2 at the page: the same row text for a person the Team page would not list as for a person who does not exist.
        var unknown = await VisitAsync(W.POtherDeskDirector, H.Person(H.OverviewDesk1, 9999));
        IsPage(unknown);

        foreach (var hidden in new[] { W.Ina, W.Rina, W.Mila, W.Bob })
        {
            var visit = await VisitAsync(W.POtherDeskDirector, H.Person(H.OverviewDesk1, hidden));

            IsPage(visit);
            visit.Model.Labels.Should().Be(unknown.Model.Labels, "user " + hidden + " is not told apart from nobody");
            visit.Model.Labels.Row.Should().Be("CellNotes_RowUnavailable");
        }

        var listed = await VisitAsync(W.POtherDeskDirector, H.Person(H.OverviewDesk1, W.Alice));
        listed.Model.Labels.Row.Should().Be("User 20", "the Team page lists this person");
    }

    [Fact]
    public async Task AGet_WritesNothing()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "a note", W.PEmployee);
        var before = await _h.NoteCountAsync();
        _h.Events.Clear();

        IsPage(await VisitAsync(W.PEmployee, H.Header(H.ShiftsM1)));
        Is404(await VisitAsync(W.POtherMoleculeAdmin, H.Header(H.ShiftsM1)));

        (await _h.NoteCountAsync()).Should().Be(before);
        note.Should().BeGreaterThan(0);
        _h.Events.Should().BeEmpty();
    }

    // ---- what the page knows --------------------------------------------------------------------------------------

    [Fact]
    public async Task AReader_GetsTheShell_WithTheServerDerivedLabels()
    {
        var visit = await VisitAsync(W.PEmployee, H.Person(H.ShiftsM1, W.PEmployee), extra: "&add=1");

        IsPage(visit);
        var model = visit.Model;
        model.Anchor.Calendar.ScopeKey.Should().Be("shifts:1:1");
        model.KindText.Should().Be("person");
        model.DateText.Should().Be("2026-12-13");
        model.Labels.Calendar.Should().Be("ShiftsCalendar - M1 / Alhut");
        model.Labels.Row.Should().Be("User 50");
        model.AddRequested.Should().BeTrue();
        model.ReadOnly.Should().BeFalse();
        model.BackHref.Should().Be("/Calendar/Shifts");
    }

    [Theory]
    [InlineData("shifts", "/Calendar/Shifts")]
    [InlineData("chores", "/Calendar/Chores")]
    [InlineData("onduty", "/Calendar/OnCall")]
    [InlineData("overview", "/Calendar/Overview")]
    public async Task TheBackLink_GoesToTheOwningCalendarPage(string kind, string href)
    {
        var calendar = kind switch
        {
            "shifts" => H.ShiftsM1,
            "chores" => CalendarRef.Chores(W.Molecule1),
            "onduty" => CalendarRef.OnDuty(W.Area1),
            _ => H.OverviewDesk1
        };
        // The persona with the broadest read on every kind in the world.
        var visit = await VisitAsync(W.Owner, H.Header(calendar));

        IsPage(visit);
        visit.Model.BackHref.Should().Be(href);
    }

    [Fact]
    public async Task ATeamVisibleDesk_IsReadOnly_WithNoOpenInOverviewLink()
    {
        var visit = await VisitAsync(W.POtherDeskDirector, H.Header(H.OverviewDesk1));

        IsPage(visit);
        visit.Model.ReadOnly.Should().BeTrue();
        visit.Model.SourceHref.Should().BeNull("a Team projection has no source the viewer may open");
    }

    [Fact]
    public async Task TheViewersOwnDesk_GetsTheOpenInOverviewLink_AndNoReadOnlyBanner()
    {
        var visit = await VisitAsync(W.PEmployee, H.Header(H.OverviewDesk1));

        IsPage(visit);
        visit.Model.ReadOnly.Should().BeFalse();
        visit.Model.SourceHref.Should().Be("/Calendar/Overview");
    }

    [Fact]
    public async Task AShiftsCalendar_HasNoOpenInOverviewLink()
    {
        var visit = await VisitAsync(W.PEmployee, H.Header(H.ShiftsM1));

        visit.Model.SourceHref.Should().BeNull();
    }

    [Fact]
    public async Task AnInactiveTab_IsReadOnly()
    {
        var visit = await VisitAsync(W.PEmployee, H.Header(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabOldInactive)));

        IsPage(visit);
        visit.Model.ReadOnly.Should().BeTrue();
    }

    // ---- the rendered page -----------------------------------------------------------------------------------------

    [Fact]
    public async Task TheRenderedPage_CarriesTheRootTheScriptNeeds_AndTheRealtimeCoordinates()
    {
        var visit = await VisitAsync(W.PEmployee, H.Header(H.ShiftsM1), extra: "&add=1");

        var html = await RenderAsync(visit.Model);

        html.Body.Should().Contain("id=\"calNotesPage\"").And.Contain("id=\"calNotesPageRoot\"").And.Contain("id=\"calNotesBack\"")
            .And.Contain("data-scope=\"shifts:1:1\"").And.Contain("data-kind=\"header\"").And.Contain("data-date=\"2026-12-13\"")
            .And.Contain("data-target=\"0\"").And.Contain("data-add=\"1\"").And.Contain("data-rt-type=\"shifts\"")
            .And.Contain("data-rt-molecule=\"1\"").And.Contain("data-rt-jobtype=\"1\"")
            .And.Contain("href=\"/Calendar/Shifts\"");
        html.Body.Should().Contain("tabindex=\"-1\"", "the page and its root can take focus");
        html.Body.Should().NotContain("data-read-only", "an ordinary calendar has no read-only flag").And.NotContain("data-source-href");
        html.Body.Should().NotContain("=\"\"", "no attribute is written empty (Razor would write data-x=\"\" for a null)");
        html.Scripts.Should().Contain("calendar-cell-notes.js").And.Contain("calendar-annotations.js").And.Contain("calendar-annotation-expand.js")
            .And.Contain("calendar-realtime.js").And.Contain("signalr");
        html.Styles.Should().Contain("calendar-annotations.css");
    }

    [Fact]
    public async Task TheRenderedPage_IsNotItsOwnMainLandmark_TheLayoutAlreadyHasOne()
    {
        // U-2: _Layout wraps every page in <main id="main-content">; a second <main> inside it is a nested, duplicate landmark
        // (axe: landmark-no-duplicate-main / landmark-main-is-top-level). The page is a named region inside that one.
        var visit = await VisitAsync(W.PEmployee, H.Header(H.ShiftsM1));

        var html = await RenderAsync(visit.Model);

        html.Body.Should().NotContain("<main", "the layout owns the one main landmark").And.NotContain("</main>");
        html.Body.Should().Contain("<section id=\"calNotesPage\"", "a named region inside the layout's main")
            .And.Contain("aria-labelledby=\"calNotesPageTitle\"");
        html.Body.Should().Contain("id=\"calNotesPageTitle\"", "the region's name is the page's one h1");
    }

    [Fact]
    public async Task TheRenderedPage_OfATeamDesk_SaysReadOnly_AndOffersNoSource()
    {
        var visit = await VisitAsync(W.POtherDeskDirector, H.Header(H.OverviewDesk1));

        var html = await RenderAsync(visit.Model);

        html.Body.Should().Contain("data-read-only=\"1\"").And.Contain("cal-notes-banner").And.Contain("data-rt-type=\"overview\"")
            .And.Contain("data-rt-company=\"1\"").And.NotContain("data-source-href");
    }

    [Fact]
    public async Task HostileNames_AreEncodedInTheRenderedPage_NeverMarkup()
    {
        const string hostile = "<script>alert(1)</script><img src=x onerror=alert(2)>\"'";
        _h.World.Db.Users.Single(u => u.Id == W.PEmployee).DisplayName = hostile;
        _h.World.Db.Molecules.Single(m => m.Id == W.Molecule1).DisplayName = hostile;
        await _h.World.Db.SaveChangesAsync();
        _h.World.Db.ChangeTracker.Clear();

        var visit = await VisitAsync(W.PEmployee, H.Person(H.ShiftsM1, W.PEmployee));
        var html = await RenderAsync(visit.Model);

        visit.Model.Labels.Row.Should().Be(hostile, "the model holds plain text; the view encodes it");
        html.Body.Should().NotContain("<script>alert").And.NotContain("<img src=x").And.NotContain("onerror=alert(2)>",
            "no hostile name becomes an element or a live attribute");
        html.Body.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt;");
        html.Body.Should().Contain("data-label-row=\"&lt;script&gt;", "attribute values are encoded too");
    }

    [Fact]
    public async Task ANoteTextNeverAppearsOnThePageShell_AndADeletedNotesTextIsWithheldFromOtherReaders()
    {
        // PDR-15 at the page level: the page ships no note text at all (the script reads Cell / NoteHistory), and the
        // two endpoints the script reads withhold a deleted note's text - in every revision - from anyone who is neither
        // its author nor a moderator.
        var header = H.Header(H.ShiftsM1);
        var secret = await _h.CreateNoteAsync(header, "SECRET-DELETED-TEXT", W.PLead);
        await _h.EditNoteAsync(secret, "SECRET-EDITED-TEXT", 1, W.PLead);
        await _h.DeleteNoteAsync(secret, W.PLead, asModerator: false);
        await _h.CreateNoteAsync(header, "LIVE-VISIBLE-TEXT", W.PLead);

        var visit = await VisitAsync(W.PEmployee, header);
        var html = await RenderAsync(visit.Model);
        html.Body.Should().NotContain("SECRET").And.NotContain("LIVE-VISIBLE-TEXT");

        var cell = await _h.GetAsync(W.PEmployee, H.CellQuery(header), s => new CellModel(s), p => p.OnGetAsync());
        H.StatusOf(cell).Should().Be(200);
        var notes = H.JsonOf(cell).GetProperty("notes").EnumerateArray().ToList();
        notes.Should().HaveCount(2);
        var deleted = notes.Single(n => n.GetProperty("deleted").GetBoolean());
        deleted.GetProperty("text").GetString().Should().BeEmpty("a deleted note's text is withheld from a reader who is neither author nor moderator");
        deleted.GetProperty("canRestore").GetBoolean().Should().BeFalse();
        H.JsonOf(cell).ToString().Should().NotContain("SECRET");

        var history = await _h.GetAsync(W.PEmployee, "?noteId=" + secret, s => new NoteHistoryModel(s), p => p.OnGetAsync());
        H.StatusOf(history).Should().Be(200);
        var revisions = H.JsonOf(history).EnumerateArray().ToList();
        revisions.Should().NotBeEmpty();
        revisions.Should().OnlyContain(r => r.GetProperty("text").ValueKind == JsonValueKind.Null, "no revision of a deleted note speaks to a stranger");
        H.JsonOf(history).ToString().Should().NotContain("SECRET");

        // The author and a moderator do read it (the same two endpoints).
        var asAuthor = await _h.GetAsync(W.PLead, "?noteId=" + secret, s => new NoteHistoryModel(s), p => p.OnGetAsync());
        H.JsonOf(asAuthor).EnumerateArray().Should().Contain(r => r.GetProperty("text").GetString() == "SECRET-EDITED-TEXT");
        var asModerator = await _h.GetAsync(W.PMoleculeAdmin, "?noteId=" + secret, s => new NoteHistoryModel(s), p => p.OnGetAsync());
        H.JsonOf(asModerator).EnumerateArray().Should().Contain(r => r.GetProperty("text").GetString() == "SECRET-EDITED-TEXT");
    }

    // ---- rendering the compiled page the way the view engine does, minus the layout --------------------------------------

    private sealed record Rendered(string Body, string Styles, string Scripts);

    private async Task<Rendered> RenderAsync(NotesModel model)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentCulture = RazorPartialRenderer.DefaultCulture;
        CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;
        try
        {
            using var scope = _host.Services.CreateScope();
            var services = scope.ServiceProvider;
            var http = new DefaultHttpContext { RequestServices = services };
            var routeData = new RouteData();
            routeData.Values["page"] = "/Calendar/Notes";
            http.SetEndpoint(new Endpoint(requestDelegate: null, EndpointMetadataCollection.Empty, displayName: "/Calendar/Notes"));
            var descriptor = new CompiledPageActionDescriptor
            {
                RelativePath = PagePath,
                ViewEnginePath = "/Calendar/Notes",
                RouteValues = new Dictionary<string, string?> { ["page"] = "/Calendar/Notes" },
            };
            var actionContext = new ActionContext(http, routeData, descriptor);

            var engine = services.GetRequiredService<IRazorViewEngine>();
            var found = engine.GetPage(executingFilePath: null, pagePath: PagePath);
            found.Page.Should().NotBeNull("the compiled Notes page is found by the view engine");
            var page = (Page)found.Page;
            var view = engine.GetView(executingFilePath: null, viewPath: PagePath, isMainPage: true).EnsureSuccessful(originalLocations: null).View!;

            var viewData = new ViewDataDictionary<NotesModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model };
            var tempData = new TempDataDictionary(http, services.GetRequiredService<ITempDataProvider>());
            await using var body = new StringWriter(CultureInfo.InvariantCulture);
            var pageContext = new PageContext(actionContext) { ViewData = viewData };
            var viewContext = new ViewContext(pageContext, view, viewData, tempData, body, new HtmlHelperOptions());
            page.PageContext = pageContext;
            page.ViewContext = viewContext;
            model.PageContext = pageContext;
            page.Path = PagePath;
            services.GetRequiredService<IRazorPageActivator>().Activate(page, viewContext);

            await page.ExecuteAsync();
            var bodyHtml = body.ToString();

            var styles = string.Empty;
            var scripts = string.Empty;
            foreach (var (name, writer) in page.SectionWriters)
            {
                await using var sectionOut = new StringWriter(CultureInfo.InvariantCulture);
                viewContext.Writer = sectionOut;
                await writer();
                if (name == "Styles") styles = sectionOut.ToString();
                if (name == "Scripts") scripts = sectionOut.ToString();
            }
            return new Rendered(bodyHtml, styles, scripts);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }
}
