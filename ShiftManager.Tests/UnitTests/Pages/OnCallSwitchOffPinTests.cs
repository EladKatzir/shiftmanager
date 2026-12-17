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

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-02 fix round 1, review "OnCall switch-off pin". UI-02 changed <c>Pages/Calendar/OnCall.cshtml</c> (a code block that
/// hands the mode configuration to the grid, and a new <c>@section Styles</c> in place of a blank body line). The first
/// version of that edit LOST the blank line: Razor swallows the whitespace after a section's closing brace, so with the
/// switch off the body was two bytes (<c>\r\n</c>) shorter than at base, which the contract "switch OFF = today's bytes"
/// forbids. This pins the page's switch-off output to the BYTES AT BASE <c>f44e733</c>.
/// <para>The page cannot be rendered through the real pipeline here ([Authorize], company context, a database), and
/// <see cref="RazorPartialRenderer"/> renders partials, not pages. So the test runs the real compiled page the way the
/// view engine does, minus the layout: the page class is found through <c>IRazorViewEngine</c>, activated (its
/// <c>@inject</c>s) against a <see cref="PageContext"/> that carries a hand-built <see cref="OnCallModel"/>, and its body
/// and its <c>Styles</c> and <c>Scripts</c> section writers are captured separately. Two models: the empty state, and a rich
/// one (areas, duty types, draft mode, users, a populated grid). The hashes are SHA-256 of the output with line endings
/// normalised to LF (the page source is CRLF in a Windows checkout and LF elsewhere) and the <c>asp-append-version</c>
/// tokens (<c>?v=</c>) blanked: the hash of a script file changes whenever that file does.</para>
/// <para>The layout adds nothing around a section (<c>_Layout.cshtml</c> writes <c>RenderSectionAsync("Styles")</c>
/// bare), so "the Styles section renders as nothing" is what keeps the head byte-identical.</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class OnCallSwitchOffPinTests
{
    private const string PagePath = "/Pages/Calendar/OnCall.cshtml";

    private readonly RazorPartialRenderer _host;

    public OnCallSwitchOffPinTests(RazorPartialRenderer host) => _host = host;

    // ---- the pins (captured at BASE f44e733: that commit's OnCall.cshtml, everything else as on this branch) ------------

    // Justice redesign B5 (plan 4.5 / 5.1): re-captured. The only byte differences to the pins before are the Justice drawer's own (_JusticePanel):
    //   body:    the trigger's data-justice-endpoint is replaced by data-justice-fragment-url and data-justice-helper-url (the server-rendered fragment and
    //            the candidate helper; the OnCall host adds fmol / period / from to the first); the drawer's scope chip (justice-drawer__scope) is gone;
    //            the drawer's content block lost its verdict strip, "Where to focus" list, equity ribbon (and so the ribbon aria label) and footer link,
    //            and is now an empty target for the server-rendered Analytics fragment; the candidate view's Back button is named with the Back key
    //            (review round 1, M10: its aria-label was the drawer's close label), which changes the two BODY pins once more (the scripts pins did not move).
    //   scripts: the <link> of justice-tabs.css and the <script> of justice.js (the shared tabs renderer's styles and delegated code), before
    //            justice-panel.css / justice-panel.js.
    // Nothing else of the page changed (the Razor comments around the drawer were reworded; they render nothing).
    // Final fix wave (M2): re-captured. The only byte differences to the pins before are two attributes of the drawer's shell (_JusticePanel): the loading skeleton
    // is aria-busy="true" and the error block is role="alert"; they change the two BODY pins (the scripts pins did not move).
    internal const string PinEmptyBody = "AAE573E558EFDB022584106B8520D01DF483FC94C3F6578BBE91709A9B4FEDBE";
    // The scripts section is the BASE bytes except one block: the On-Call search filter (C17, always on, OD-01). These two pins
    // hold the base bytes of everything else (the section with the C17 block put back to the base block); the two below them
    // hold the section as it is now.
    internal const string PinEmptyScriptsWithoutC17 = "907EFC3A390E995AC59952781A32D5B655DA65EE547F3190A99239377673080F";
    // PT-03 / D13: re-captured at the total-column default width 116 (Q13 = A, then D13: 112 did not hold the Hebrew header at its real size); the only byte difference to the pin before is the total <col>: data-default-width and style width 112 -> 116.
    // D17 (PT-04 follow-up): the rich model has Just mine on, and the previous / next links now keep it, so the only byte difference to the pin before is
    // two additions in the toolbar: `&amp;JustMine=True` after `DutyTypeFilter=0` in the previous and in the next href (always-on fix; Just mine off renders the base bytes).
    internal const string PinRichBody = "A48BB3FC473C66A7CE70CA489064949078B6850ED4BFEAAE029CF3BA480872A2";
    internal const string PinRichScriptsWithoutC17 = "B2FB53666B711AC47307456A0BF761D1ED7B55792DCB1C08FE410F0920745971";
    internal const string PinEmptyScripts = "77DA9860E592F76AA3EFADEE4CD154BA2F555F6F1907599B6B80D7C3C9B7F2B5";
    internal const string PinRichScripts = "B6189F83EB90700ED8AF30F92389765EC3185317E24ABBFD75C8BCE6A4CC4E38";

    private sealed record Output(string Body, string? Styles, string? Scripts);

    [Fact]
    public async Task EmptyState_SwitchOff_TheBodyIsTheBaseBytes()
    {
        var output = await RenderAsync(rich: false);

        Assert(output.Body, PinEmptyBody, "body");
    }

    [Fact]
    public async Task EmptyState_SwitchOff_TheScriptsSectionIsTheBaseBytes()
    {
        var output = await RenderAsync(rich: false);

        output.Scripts.Should().NotBeNull("the page defines a Scripts section");
        Assert(output.Scripts!, PinEmptyScripts, "scripts section");
        Assert(PutTheBaseFilterBlockBack(output.Scripts!), PinEmptyScriptsWithoutC17, "scripts section without the C17 filter block");
    }

    [Fact]
    public async Task Rich_SwitchOff_TheBodyIsTheBaseBytes()
    {
        var output = await RenderAsync(rich: true);

        output.Body.Should().Contain("cal-toolbar", "the rich model renders the toolbar branches")
            .And.Contain("commitDraftBtn", "draft mode with an active draft")
            .And.Contain("excel-calendar", "a populated grid goes through the ExcelCalendarTable component")
            .And.Contain("quickEntryToggle", "a note writer gets Quick Entry");
        Assert(output.Body, PinRichBody, "body");
    }

    [Fact]
    public async Task Rich_SwitchOff_TheScriptsSectionIsTheBaseBytes()
    {
        var output = await RenderAsync(rich: true);

        Assert(output.Scripts!, PinRichScripts, "scripts section");
        Assert(PutTheBaseFilterBlockBack(output.Scripts!), PinRichScriptsWithoutC17, "scripts section without the C17 filter block");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchOff_TheStylesSection_IfThePageDefinesOne_WritesNothing(bool rich)
    {
        var output = await RenderAsync(rich);

        // BASE has no Styles section (null); this branch defines one for the stylesheet link, which must be empty off.
        (output.Styles ?? string.Empty).Should().BeEmpty("with the switch off the annotation stylesheet is not linked");
    }

    [Fact]
    public async Task TheHarness_SeesAChangeToThePage_ANegativeControl()
    {
        // The pin has teeth: the same body with one blank line gone (what the first version of the Styles edit did)
        // hashes differently.
        var output = await RenderAsync(rich: false);
        var body = Normalize(output.Body);
        var firstBlankLine = body.IndexOf("\n\n", 10, StringComparison.Ordinal);
        firstBlankLine.Should().BeGreaterThan(0, "the page body has blank lines");
        var tampered = body.Remove(firstBlankLine, 1);

        Sha(tampered).Should().NotBe(Sha(output.Body), "dropping a blank line changes the hash");
    }

    // ---- the C17 block ------------------------------------------------------------------------------------------------

    private const string C17BlockStart = "        // The search text goes to the one row-visibility rule";
    private const string DraftBlockStart = "        // --- Draft Mode (sub-project D)";

    /// <summary>The On-Call search filter exactly as it was at BASE (before the C17 fix), as the page writes it.</summary>
    private const string BaseFilterBlock = """
        function applyFilter() {
            var query = (document.getElementById('filterSearchInput').value || '').trim().toLowerCase();
            var rows = document.querySelectorAll('[data-row-id]');
            rows.forEach(function(row) {
                if (row.classList.contains('excel-calendar__group-header')) return;
                var label = (row.querySelector('.excel-calendar__row-label')?.textContent || '').toLowerCase();
                var names = Array.from(row.querySelectorAll('.excel-calendar__assignment-name'))
                    .map(function(el) { return el.textContent.toLowerCase(); }).join(' ');
                var match = !query || label.indexOf(query) !== -1 || names.indexOf(query) !== -1;
                row.style.display = match ? '' : 'none';
            });
            closeFilterModal();
            window.updateGroupCounts && window.updateGroupCounts();
        }

        function clearFilter() {
            document.querySelectorAll('[data-row-id]').forEach(function(row) {
                if (!row.classList.contains('excel-calendar__group-header')) {
                    row.style.display = '';
                }
            });
            closeFilterModal();
            window.updateGroupCounts && window.updateGroupCounts();
        }
""";

    /// <summary>The output with the C17 filter block replaced by the base one: what is left must be the base bytes.</summary>
    private static string PutTheBaseFilterBlockBack(string scripts)
    {
        var lf = Normalize(scripts);
        var start = lf.IndexOf(C17BlockStart, StringComparison.Ordinal);
        var end = lf.IndexOf(DraftBlockStart, StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the page carries the C17 filter block");
        end.Should().BeGreaterThan(start);
        return lf[..start] + BaseFilterBlock.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n\n" + lf[end..];
    }

    // ---- harness ------------------------------------------------------------------------------------------------------

    private static string Normalize(string html)
    {
        var lf = html.Replace("\r\n", "\n", StringComparison.Ordinal);
        return Regex.Replace(lf, @"\?v=[^""'&<>\s]+", "?v=X");
    }

    private static string Sha(string html) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(html))));

    private static void Assert(string html, string pin, string what)
    {
        var actual = Sha(html);
        (actual == pin).Should().BeTrue("the switch-off {0} of /Calendar/OnCall must stay byte-identical to BASE; actual SHA-256 = {1}", what, actual);
    }

    private async Task<Output> RenderAsync(bool rich)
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
            // the pins are SWITCH-OFF bytes: set the switch here (the shared host seeds it ON; order-dependent before, see a5cda6c)
            await services.GetRequiredService<IFeatureFlagService>().SetFlagAsync(FeatureFlagSeed.Flags.CalendarAnnotations, false);

            var http = new DefaultHttpContext { RequestServices = services };
            var routeData = new RouteData();
            routeData.Values["page"] = "/Calendar/OnCall";
            http.SetEndpoint(new Endpoint(requestDelegate: null, EndpointMetadataCollection.Empty, displayName: "/Calendar/OnCall"));
            var descriptor = new CompiledPageActionDescriptor
            {
                RelativePath = PagePath,
                ViewEnginePath = "/Calendar/OnCall",
                RouteValues = new Dictionary<string, string?> { ["page"] = "/Calendar/OnCall" },
            };
            var actionContext = new ActionContext(http, routeData, descriptor);

            var engine = services.GetRequiredService<IRazorViewEngine>();
            var found = engine.GetPage(executingFilePath: null, pagePath: PagePath);
            found.Page.Should().NotBeNull("the compiled OnCall page is found by the view engine");
            var page = (Page)found.Page;
            var view = engine.GetView(executingFilePath: null, viewPath: PagePath, isMainPage: true).EnsureSuccessful(originalLocations: null).View!;

            var model = ActivatorUtilities.CreateInstance<OnCallModel>(services);
            Arrange(model, rich);

            var viewData = new ViewDataDictionary<OnCallModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model };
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
            return new Output(bodyHtml, styles, scripts);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    /// <summary>The page model the way OnGet would leave it, built by hand: none of OnGet's database reads run.</summary>
    private static void Arrange(OnCallModel model, bool rich)
    {
        model.Start = "2099-01-03";
        model.StartDate = new DateOnly(2099, 1, 3);
        model.EndDate = new DateOnly(2099, 1, 9);
        model.PreviousStart = "2098-12-27";
        model.NextStart = "2099-01-10";
        if (!rich)
            return;

        model.AreaId = 3;
        model.AvailableAreas = new List<Area> { new() { Id = 3, Name = "A3", DisplayName = "Area 3" } };
        model.DutyTypes = new List<OnCallModel.DutyTypeInfo>
        {
            new() { TypeValue = 0, Name = "Hakam", Icon = "shield", Color = "#336699" },
            new() { TypeValue = 7, Name = "Backup", Icon = "shield", Color = "#993366", IsBackupType = true, PrimaryTypeValue = 0 },
        };
        model.DutyTypeFilter = 0;
        model.CanEdit = true;
        model.CanWriteNote = true;
        model.DraftMode = true;
        model.ActiveDraftId = 42;
        model.JustMine = true;
        model.ViewMode = "week";
        model.CurrentUserId = 21;
        model.Users = new List<AppUser> { new() { Id = 21, DisplayName = "User 21", CompanyId = 1 } };
        model.CompanyNamesById = new Dictionary<int, string> { [1] = "Desk 1" };
        model.CalendarData = CalendarGridSwitchOffPinTests.Grid("oncall");
        model.CalendarData.IsReadOnly = false;
    }
}
