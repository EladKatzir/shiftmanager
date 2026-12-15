using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.ViewComponents;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// LEG-03: with the annotation switch OFF every surface this task touches renders the BYTES it rendered at BASE
/// (<c>2be7e88</c>). The hashes below were captured from the base tree before any LEG-03 production change, over fixed
/// rich models that draw every kind of person-note chip and badge the six calendars draw:
/// <list type="bullet">
/// <item>the row partial (<c>_CalendarRow.cshtml</c>) for a By Shift row whose cell carries text-entry badges, a By Person
/// row with text-entry chips (removability unknown, true and false), an Overview-type row and a duty row;</item>
/// <item>the whole grid (<c>Default.cshtml</c>) for the shifts and overview calendar types;</item>
/// <item>the <c>/Calendar/Overview</c> and <c>/Calendar/Team</c> pages (body, Styles and Scripts sections), because LEG-03
/// links the details script there (with the switch on only).</item>
/// </list>
/// The SHA-256 is of the output with CRLF folded to LF and the <c>asp-append-version</c> tokens blanked; nothing else is
/// normalised, so a stray space, a <c>title=""</c> or a <c>data-x=""</c> fails a pin. A failing pin is a bug of the
/// change, not a pin to refresh.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class LegacyNoteSwitchOffPinTests
{
    private static readonly DateOnly Start = new(2099, 1, 3);
    private static readonly DateOnly Day2 = Start.AddDays(1);
    private static readonly DateOnly Day3 = Start.AddDays(2);

    private readonly RazorPartialRenderer _host;

    public LegacyNoteSwitchOffPinTests(RazorPartialRenderer host) => _host = host;

    // ---- the pins (captured at BASE 2be7e88) ------------------------------------------------------------------------------

    internal const string PinRowByShiftBadges = "73C3878E37CACAA1CB31C3D60DAFB2880FE961341522CF89EFC075FE048C8F1B";
    internal const string PinRowByPersonChips = "8BFBDF8191B23C5A78B979F8CA421828C026C46240394F1470895589F505B3AB";
    internal const string PinRowOverviewBadges = "C212480BC25F4B181DE768D200007AD1FC72243FBACFBFB701303307ABA3E3F9";
    internal const string PinRowDutyBadges = "590B27565B3374E8749272775880940788BBC1D9F927E485D14AF4528FDEE44C";
    // PT-03 / D13: re-captured at the total-column default width 116 (Q13 = A, then D13: 112 did not hold the Hebrew header at its real size); the only byte difference to the pin before is the total <col>: data-default-width and style width 112 -> 116.
    internal const string PinGridShifts = "616347E09CD1A5B3A0BAAE80F3504E3CC5875B13274EC3233AFBB0F41368103D";
    internal const string PinGridOverview = "4E5BA5416B3FABEC0D953307641C1E2FD11D4B58CF9B372FD4CD97106C4AE1A4";

    internal const string PinOverviewEmptyBody = "73A31B89921AE5856613BCD483F560104616D46B99E64ADD9442242D886F89C7";
    internal const string PinOverviewEmptyScripts = "9B53E345BB71DB032E7370C8BC487777E9FA11D9436083400EBF0A1A108D8B91";
    internal const string PinOverviewRichBody = "12F9AAD8129922E28CE0F951C6EA898A674538DBBF7BB99963B842E53461C383";
    // OV-01 (deliberate re-pin, accepted as ruling R142; BASE was 488135D8…5B4C, OV-01 phase A 5BDCBB68…64CD): the note
    // writer's inline note script (about 110 lines) moved to wwwroot/js/calendar-overview-notes.js (one delegated dblclick
    // handler, C3 delete) with the switch OFF too; fix round 1 guards the inline init (window.CalendarOverviewNotes && …).
    // Only this Scripts section changed: the body, the styles and the reader page (Empty) are the BASE bytes.
    internal const string PinOverviewRichScripts = "C092A92592D896C070C1082B910615FF263CDEAF5E2118CCF5530C32A5825443";
    internal const string PinTeamEmptyBody = "057A4BBA9E4F3F704BBC7BA1C84B0EF792D35904A55F7E9C458438F4ACFA162A";
    internal const string PinTeamEmptyScripts = "D5CEAB522E503D79E8D7260830A0B74CB9FCE290D03845A8E92E3A88C7B90E93";
    internal const string PinTeamRichBody = "E52F991EF8D7364DA1A343AF65A19E009F67F2CA8D074116905BD71F735D4B1A";
    internal const string PinTeamRichScripts = "D5CEAB522E503D79E8D7260830A0B74CB9FCE290D03845A8E92E3A88C7B90E93";
    internal const string PinOverviewStyles = "42DF2C8BA393F8A4C1A0BCB4AF585216FBFEE4AE3FE323AA6CAE0CBB7DAC56AD";
    internal const string PinTeamStyles = "B9086840EA5792401AA8BB9CA3D093F586BA0F5307EA94B4E4D0E8E2C2B8401A";

    // ---- the fixed models -------------------------------------------------------------------------------------------------

    /// <summary>A By Shift row: a cell with two text-entry badges, a vacation badge and an overview-note badge.</summary>
    internal static ExcelCalendarRow ByShiftRow() => new()
    {
        Id = "shift-100", Label = "Morning", SubLabel = "07:00-15:00", Color = "#3b82f6",
        Cells =
        {
            [Start] = new ExcelCalendarCell
            {
                Capacity = 1, DefaultCapacity = 2,
                Assignments = { new ExcelCalendarAssignment { Id = 11, Name = "Bob", UserId = 21, ShiftTypeId = 100 } },
                Overlay = new ExcelCalendarOverlay
                {
                    HasVacation = true, HasTextEntry = true, HasOverviewNote = true, OverviewNoteText = "Desk note",
                    TextEntryTexts = { "Left early", "Doctor <b>x</b> & more" }
                },
            },
            [Day2] = new ExcelCalendarCell
            {
                Overlay = new ExcelCalendarOverlay { HasTextEntry = true, TextEntryTexts = { "Gate code 1234" } },
            },
        },
    };

    /// <summary>A By Person row: text-entry chips of every removability (unknown / true / false) next to a shift chip.</summary>
    internal static ExcelCalendarRow ByPersonRow() => new()
    {
        Id = "user-21", Label = "Bob", ShiftCount = 3,
        Cells =
        {
            [Start] = new ExcelCalendarCell
            {
                Assignments =
                {
                    new ExcelCalendarAssignment { Id = 11, Name = "Morning", UserId = 21, ShiftTypeId = 100, ShiftStart = "07:00", ShiftEnd = "15:00" },
                    new ExcelCalendarAssignment { Id = 5, Name = "Left early", UserId = 21, Role = "text-entry" },
                    new ExcelCalendarAssignment { Id = 6, Name = "Dentist", UserId = 21, Role = "text-entry", IsRemovableByViewer = true },
                    new ExcelCalendarAssignment { Id = 7, Name = "Not mine", UserId = 21, Role = "text-entry", IsRemovableByViewer = false },
                },
            },
            [Day2] = new ExcelCalendarCell
            {
                Assignments = { new ExcelCalendarAssignment { Id = 8, Name = "Gate <i>code</i>", UserId = 21, Role = "text-entry" } },
                Overlay = new ExcelCalendarOverlay { HasOnDuty = true, OtherItems = { "Evening" } },
            },
        },
    };

    /// <summary>An Overview / Team row: text-entry badges next to a time-off badge and an overview note.</summary>
    internal static ExcelCalendarRow OverviewRow() => new()
    {
        Id = "user-21", Label = "Bob",
        Cells =
        {
            [Start] = new ExcelCalendarCell
            {
                Overlay = new ExcelCalendarOverlay { HasTextEntry = true, TextEntryTexts = { "Left early", "Dentist" }, DayAtLabel = "Tuesday" },
            },
            [Day2] = new ExcelCalendarCell
            {
                Note = "legacy <note> & more",
                Overlay = new ExcelCalendarOverlay { HasVacation = true, HasTextEntry = true, TextEntryTexts = { "Home" } },
            },
        },
    };

    /// <summary>A duty row: a cell with a text-entry badge for the person on duty.</summary>
    internal static ExcelCalendarRow DutyRow() => new()
    {
        Id = "dutytype-0", Label = "Hakam", Icon = "shield",
        Cells =
        {
            [Start] = new ExcelCalendarCell
            {
                Assignments = { new ExcelCalendarAssignment { Id = 9, Name = "Bob", UserId = 21, IsRemovableByViewer = true } },
                Overlay = new ExcelCalendarOverlay { HasTextEntry = true, TextEntryTexts = { "On the phone" } },
            },
        },
    };

    private static ExcelCalendarRowViewModel RowOf(ExcelCalendarRow row, string calendarType, bool readOnly = false) => new()
    {
        Row = row,
        Days = Enumerable.Range(0, 7).Select(i => Start.AddDays(i)).ToList(),
        Today = new DateOnly(2098, 1, 1),
        IsReadOnly = readOnly,
        HasShiftCount = row.ShiftCount.HasValue,
        RowIndex = 2,
        CalendarType = calendarType,
    };

    internal static ExcelCalendarTableViewModel Grid(string calendarType, params ExcelCalendarRow[] rows) => new()
    {
        StartDate = Start,
        EndDate = Start.AddDays(6),
        ViewMode = "week",
        CalendarType = calendarType,
        Rows = rows.ToList(),
        TotalRows = rows.Length + 1,
        RowOrderContextKey = calendarType == "overview" ? "overview:5" : "shifts:1:1:user",
        ColumnWidthContextKey = calendarType == "overview" ? "overview:5" : "shifts:1:1",
    };

    // ---- the row partial ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheByShiftRow_WithTextEntryBadges_RendersTheBaseBytes()
    {
        var html = await _host.RenderAsync(CalendarGridSwitchOffPinTests.RowView, RowOf(ByShiftRow(), "shifts"));

        html.Should().Contain("excel-calendar__text-entry", "the model draws text-entry badges");
        Assert(html, PinRowByShiftBadges, "By Shift row");
    }

    [Fact]
    public async Task TheByPersonRow_WithTextEntryChips_RendersTheBaseBytes()
    {
        var html = await _host.RenderAsync(CalendarGridSwitchOffPinTests.RowView, RowOf(ByPersonRow(), "shifts"));

        html.Should().Contain("data-entry-type=\"text\"", "the model draws text-entry chips");
        Assert(html, PinRowByPersonChips, "By Person row");
    }

    [Fact]
    public async Task TheOverviewRow_WithTextEntryBadges_RendersTheBaseBytes()
    {
        var html = await _host.RenderAsync(CalendarGridSwitchOffPinTests.RowView, RowOf(OverviewRow(), "overview", readOnly: true));

        html.Should().Contain("excel-calendar__text-entry");
        Assert(html, PinRowOverviewBadges, "Overview row");
    }

    [Fact]
    public async Task TheDutyRow_WithATextEntryBadge_RendersTheBaseBytes()
    {
        var html = await _host.RenderAsync(CalendarGridSwitchOffPinTests.RowView, RowOf(DutyRow(), "oncall"));

        html.Should().Contain("excel-calendar__text-entry");
        Assert(html, PinRowDutyBadges, "duty row");
    }

    // ---- the grid ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheShiftsGrid_WithPersonNotes_RendersTheBaseBytes()
    {
        var html = await _host.RenderAsync(CalendarGridSwitchOffPinTests.GridView, Grid("shifts", ByShiftRow(), ByPersonRow()));

        Assert(html, PinGridShifts, "Shifts grid");
    }

    [Fact]
    public async Task TheOverviewGrid_WithPersonNotes_RendersTheBaseBytes()
    {
        var html = await _host.RenderAsync(CalendarGridSwitchOffPinTests.GridView, Grid("overview", OverviewRow()));

        Assert(html, PinGridOverview, "Overview grid");
    }

    // ---- the Overview and Team pages ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Overview_Empty_BodyAndScripts_AreTheBaseBytes()
    {
        var output = await RenderPageAsync<OverviewModel>("/Pages/Calendar/Overview.cshtml", "/Calendar/Overview", m => ArrangeOverview(m, rich: false));

        Assert(output.Body, PinOverviewEmptyBody, "Overview empty body");
        output.Scripts.Should().NotBeNull("the page defines a Scripts section");
        Assert(output.Scripts!, PinOverviewEmptyScripts, "Overview empty scripts");
        output.Styles.Should().NotBeNull("the page defines a Styles section");
        Assert(output.Styles!, PinOverviewStyles, "Overview styles section");
    }

    [Fact]
    public async Task Overview_Rich_BodyAndScripts_AreTheBaseBytes()
    {
        var output = await RenderPageAsync<OverviewModel>("/Pages/Calendar/Overview.cshtml", "/Calendar/Overview", m => ArrangeOverview(m, rich: true));

        output.Body.Should().Contain("excel-calendar__text-entry", "the rich model draws text-entry badges through the grid component");
        Assert(output.Body, PinOverviewRichBody, "Overview rich body");
        Assert(output.Scripts!, PinOverviewRichScripts, "Overview rich scripts");
        Assert(output.Styles!, PinOverviewStyles, "Overview rich styles section");
    }

    [Fact]
    public async Task Team_Empty_BodyAndScripts_AreTheBaseBytes()
    {
        var output = await RenderPageAsync<TeamModel>("/Pages/Calendar/Team.cshtml", "/Calendar/Team", m => ArrangeTeam(m, rich: false));

        Assert(output.Body, PinTeamEmptyBody, "Team empty body");
        output.Scripts.Should().NotBeNull("the page defines a Scripts section");
        Assert(output.Scripts!, PinTeamEmptyScripts, "Team empty scripts");
        Assert(output.Styles!, PinTeamStyles, "Team empty styles section");
    }

    [Fact]
    public async Task Team_Rich_BodyAndScripts_AreTheBaseBytes()
    {
        var output = await RenderPageAsync<TeamModel>("/Pages/Calendar/Team.cshtml", "/Calendar/Team", m => ArrangeTeam(m, rich: true));

        output.Body.Should().Contain("excel-calendar__text-entry", "the rich model draws text-entry badges through the grid component");
        Assert(output.Body, PinTeamRichBody, "Team rich body");
        Assert(output.Scripts!, PinTeamRichScripts, "Team rich scripts");
        Assert(output.Styles!, PinTeamStyles, "Team rich styles section");
    }

    [Fact]
    public async Task TheHarness_SeesAChangeToAPage_ANegativeControl()
    {
        var output = await RenderPageAsync<OverviewModel>("/Pages/Calendar/Overview.cshtml", "/Calendar/Overview", m => ArrangeOverview(m, rich: false));
        var body = Normalize(output.Body);
        var firstBlankLine = body.IndexOf("\n\n", 10, StringComparison.Ordinal);
        firstBlankLine.Should().BeGreaterThan(0, "the page body has blank lines");

        Sha(body.Remove(firstBlankLine, 1)).Should().NotBe(Sha(output.Body), "dropping a blank line changes the hash");
    }

    // ---- harness ------------------------------------------------------------------------------------------------------------

    private sealed record PageOutput(string Body, string? Styles, string? Scripts);

    internal static string Normalize(string html)
    {
        var lf = html.Replace("\r\n", "\n", StringComparison.Ordinal);
        return Regex.Replace(lf, @"\?v=[^""'&<>\s]+", "?v=X");
    }

    internal static string Sha(string html) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(html))));

    private static void Assert(string html, string pin, string what)
    {
        var actual = Sha(html);
        (actual == pin).Should().BeTrue("the switch-off {0} must stay byte-identical to BASE; actual SHA-256 = {1}", what, actual);
    }

    private async Task<PageOutput> RenderPageAsync<TModel>(string pagePath, string route, Action<TModel> arrange)
        where TModel : PageModel
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        var culture = RazorPartialRenderer.DefaultCulture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        try
        {
            using var scope = _host.Services.CreateScope();
            var services = scope.ServiceProvider;
            // the pins are SWITCH-OFF bytes: set the switch here instead of relying on the shared host's state (the host seeds
            // it ON, so the class only passed when an earlier test in the collection had left it OFF)
            await services.GetRequiredService<IFeatureFlagService>().SetFlagAsync(FeatureFlagSeed.Flags.CalendarAnnotations, false);

            var http = new DefaultHttpContext { RequestServices = services };
            var routeData = new RouteData();
            routeData.Values["page"] = route;
            http.SetEndpoint(new Endpoint(requestDelegate: null, EndpointMetadataCollection.Empty, displayName: route));
            var descriptor = new CompiledPageActionDescriptor
            {
                RelativePath = pagePath,
                ViewEnginePath = route,
                RouteValues = new Dictionary<string, string?> { ["page"] = route },
            };
            var actionContext = new ActionContext(http, routeData, descriptor);

            var engine = services.GetRequiredService<IRazorViewEngine>();
            var found = engine.GetPage(executingFilePath: null, pagePath: pagePath);
            found.Page.Should().NotBeNull("the compiled page is found by the view engine");
            var page = (Page)found.Page;
            var view = engine.GetView(executingFilePath: null, viewPath: pagePath, isMainPage: true).EnsureSuccessful(originalLocations: null).View!;

            var model = ActivatorUtilities.CreateInstance<TModel>(services);
            arrange(model);

            var viewData = new ViewDataDictionary<TModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model };
            var tempData = new TempDataDictionary(http, services.GetRequiredService<ITempDataProvider>());
            await using var body = new StringWriter(CultureInfo.InvariantCulture);
            var pageContext = new PageContext(actionContext) { ViewData = viewData };
            var viewContext = new ViewContext(pageContext, view, viewData, tempData, body, new HtmlHelperOptions());
            page.PageContext = pageContext;
            page.ViewContext = viewContext;
            model.PageContext = pageContext;
            page.Path = pagePath;
            services.GetRequiredService<IRazorPageActivator>().Activate(page, viewContext);

            await page.ExecuteAsync();
            var bodyHtml = body.ToString();

            string? styles = null;
            string? scripts = null;
            foreach (var (name, writer) in page.SectionWriters)
            {
                await using var sectionOut = new StringWriter(CultureInfo.InvariantCulture);
                viewContext.Writer = sectionOut;
                await writer();
                if (name == "Styles") styles = sectionOut.ToString();
                if (name == "Scripts") scripts = sectionOut.ToString();
            }
            return new PageOutput(bodyHtml, styles, scripts);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    private static void ArrangeOverview(OverviewModel model, bool rich)
    {
        model.Start = "2099-01-03";
        model.StartDate = Start;
        model.EndDate = Start.AddDays(6);
        model.PreviousStart = "2098-12-27";
        model.NextStart = "2099-01-10";
        model.ViewMode = "week";
        model.UsersFilter = "active";
        model.CompanyId = 5;
        model.CompanyName = "Desk 5";
        if (!rich)
            return;

        model.CanEditNotes = true;
        model.CanEnterTimeOff = true;
        model.JustMine = true;
        model.CurrentUserId = 21;
        model.Users = new List<AppUser> { new() { Id = 21, DisplayName = "Bob", CompanyId = 5 } };
        model.CalendarData = Grid("overview", OverviewRow());
        model.CalendarData.IsReadOnly = false;
        model.CalendarData.RenderNoteAttribute = true;
    }

    private static void ArrangeTeam(TeamModel model, bool rich)
    {
        model.Start = "2099-01-03";
        model.StartDate = Start;
        model.EndDate = Start.AddDays(6);
        model.PreviousStart = "2098-12-27";
        model.NextStart = "2099-01-10";
        model.ViewMode = "week";
        model.SelectedCompanyId = 5;
        if (!rich)
            return;

        model.CanEnterTimeOff = true;
        model.CurrentUserId = 21;
        model.AccessibleCompanies = new List<Company> { new() { Id = 5, Name = "D5", DisplayName = "Desk 5", MoleculeId = 1 } };
        model.Users = new List<AppUser> { new() { Id = 21, DisplayName = "Bob", CompanyId = 5 } };
        model.CalendarData = Grid("overview", OverviewRow());
        model.CalendarData.IsReadOnly = true;
    }
}
