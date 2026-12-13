using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// TM-01: what the Team grid's MARKUP carries once the page hands it the Overview scope of the viewed desk (R-TM-4): the grid root says
/// <c>data-calendar-surface="team"</c>, a "From Overview" label sits next to it, every row is a read-only anchor (no
/// <c>data-anchor-writable="true"</c>, no shared pencil, no write window), the projected Free Text / note markers and the legacy C text
/// are drawn, the chips carry their details attributes — and nothing of a person the Team page does not list. The Overview's own
/// grid and a Team grid with the switch off carry neither the attribute nor the label. The real page model, builders, component,
/// <c>Default.cshtml</c> and <c>_CalendarRow.cshtml</c> over real SQLite (the <c>TeamPageKit</c>).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class TeamAnnotationMarkupTests : IAsyncLifetime
{
    private static readonly CalendarRef Desk1 = CalendarRef.Overview(W.Desk1);
    private static readonly int[] Hidden = { W.Ina, W.Rina, W.Mila, W.Bob };

    private readonly RazorPartialRenderer _renderer;
    private H _h = null!;
    private W World => _h.World;

    public TeamAnnotationMarkupTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public async Task InitializeAsync()
    {
        _h = await H.CreateAsync();
        foreach (var person in new[] { W.Alice, W.Carol }.Concat(Hidden))
        {
            await _h.SaveFreeTextAsync(H.Person(Desk1, person), "FT-SECRET-" + person, 0, W.PEmployee);
            await _h.CreateNoteAsync(H.Person(Desk1, person), "NOTE-SECRET-" + person, W.PEmployee);
            World.Db.CalendarTextEntries.Add(new CalendarTextEntry
            {
                UserId = person, Date = W.D, Text = "C-SECRET-" + person, CompanyId = W.HomeDeskOf(person), CreatedByUserId = W.Carol,
                CreatedAt = new DateTime(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc), EntryType = CalendarTextEntryType.OverviewNote
            });
            World.Db.SaveChanges();
            World.Db.ChangeTracker.Clear();
        }
        await _h.SaveFreeTextAsync(H.Header(Desk1), "DESK-HEADER-TEXT", 0, W.PEmployee);
        World.Db.Chores.Add(new Chore
        {
            CompanyId = W.Desk1, MoleculeId = W.Molecule1, UserId = W.Alice, Date = W.D, Title = "Sweep", Notes = "secret chore note",
            CreatedBy = W.Owner, CreatedAt = DateTime.UtcNow
        });
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
    }

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private async Task<string> TeamGridHtmlAsync(int viewer, bool switchOn = true)
    {
        using var page = new TeamPageKit(World, viewer, switchOn);
        var (_, model, _) = await page.RenderAsync();
        return await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, model.CalendarData);
    }

    private static (string Tag, string Body) Row(string html, int userId)
    {
        var m = Regex.Match(html, "(<tr data-row-id=\"user-" + userId + "\"[^>]*>)(.*?)</tr>", RegexOptions.Singleline);
        m.Success.Should().BeTrue("the row of user {0} renders", userId);
        return (m.Groups[1].Value, m.Groups[2].Value);
    }

    [Theory]
    [InlineData(W.POtherDeskDirector)]
    [InlineData(W.PEmployee)]
    public async Task TheTeamGrid_CarriesTheSurface_AndTheLabel_AndNoWriteAffordance(int viewer)
    {
        var html = await TeamGridHtmlAsync(viewer);

        var root = Regex.Match(html, "<div class=\"excel-calendar[^>]*>", RegexOptions.Singleline).Value;
        root.Should().Contain("data-calendar-surface=\"team\"")
            .And.Contain("data-annotation-scope=\"overview:1\"")
            .And.Contain("data-annotation-calendar=\"team:1\"")
            .And.Contain("data-annotations-enabled")
            .And.NotContain("data-annotation-write-from", "no write window: nothing on Team is written")
            .And.Contain("data-legacy-note-scope=\"overview:1\"");
        html.Should().NotContain("cal-annot__edit--floating", "no shared pencil");
        Regex.Matches(html, "class=\"cal-from-overview\"").Should().HaveCount(1, "one label, for the grid");
        html.IndexOf("class=\"cal-from-overview\"", StringComparison.Ordinal).Should().BeLessThan(html.IndexOf("<div class=\"excel-calendar", StringComparison.Ordinal),
            "the label sits before the grid root (the swap of an in-place refresh replaces the root only)");
        Regex.Match(html, "class=\"cal-from-overview\"[^>]*>(?<t>[^<]*)<").Groups["t"].Value.Trim().Should().Be("From Overview");

        var (tag, body) = Row(html, W.Alice);
        tag.Should().Contain("data-anchor-kind=\"person\"").And.Contain($"data-anchor-target=\"{W.Alice}\"")
            .And.Contain("data-anchor-writable=\"false\"");
        body.Should().Contain("FT-SECRET-" + W.Alice, "the Free Text of the person is projected")
            .And.Contain("cal-notes-marker", "the note count of the person is projected")
            .And.NotContain("NOTE-SECRET-" + W.Alice, "a note's text is never in the grid: only its count")
            .And.Contain("C-SECRET-" + W.Alice, "the legacy C of the person is projected (RD-06)");
        Regex.IsMatch(html, "data-anchor-writable=\"true\"").Should().BeFalse("no row of a Team grid is writable");
        html.Should().Contain("DESK-HEADER-TEXT", "the desk's date-header Free Text is projected as well");
    }

    [Fact]
    public async Task TheTeamGrid_DrawsNothingOfAPersonTheTeamPageDoesNotList()
    {
        var html = await TeamGridHtmlAsync(W.POtherDeskDirector);

        foreach (var hidden in Hidden)
        {
            html.Should().NotContain("FT-SECRET-" + hidden).And.NotContain("C-SECRET-" + hidden).And.NotContain("NOTE-SECRET-" + hidden)
                .And.NotContain($"data-row-id=\"user-{hidden}\"");
        }
    }

    [Fact]
    public async Task TheChipsOfTheTeamGrid_OpenTheirDetails()
    {
        var html = await TeamGridHtmlAsync(W.POtherDeskDirector);

        var (_, body) = Row(html, W.Alice);
        body.Should().Contain("data-details-type=\"chore\"", "the chip says what it is, so its details open (the roster gate answers it)");
    }

    [Fact]
    public async Task WithTheSwitchOff_TheTeamGrid_HasNoSurfaceAttribute_AndNoLabel()
    {
        var html = await TeamGridHtmlAsync(W.POtherDeskDirector, switchOn: false);

        html.Should().NotContain("data-calendar-surface").And.NotContain("cal-from-overview")
            .And.NotContain("data-annotation-scope").And.NotContain("data-legacy-note-scope");
    }

    [Fact]
    public async Task TheOverviewsOwnGrid_HasNoSurfaceAttribute_AndNoLabel()
    {
        using var overview = new OverviewPageKit(World, W.PEmployee);
        var (model, _) = await overview.RenderAsync();

        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, model.CalendarData);

        html.Should().Contain("data-annotation-scope=\"overview:1\"");
        html.Should().NotContain("data-calendar-surface").And.NotContain("cal-from-overview",
            "the surface attribute and the label are Team's alone");
    }

    // ---- the label's text and style ---------------------------------------------------------------------------------------------

    private static string Resx(string file) => CssTestHelpers.ReadRepoFile("Resources", file);

    private static (string Value, int Position) KeyOf(string resx, string name)
    {
        var doc = XDocument.Parse(resx);
        var data = doc.Root!.Elements("data").Single(e => (string?)e.Attribute("name") == name);
        var position = doc.Root.Elements("data").ToList().IndexOf(data);
        return (data.Element("value")!.Value, position);
    }

    [Fact]
    public void TheLabelKey_IsInBothResxFiles_JustBeforeLegacyNoteWrittenBy_AndTranslated()
    {
        var english = Resx("SharedResources.resx");
        var hebrew = Resx("SharedResources.he-IL.resx");

        var en = KeyOf(english, "Annotation_Team_FromOverview");
        var he = KeyOf(hebrew, "Annotation_Team_FromOverview");

        en.Value.Should().Be("From Overview");
        he.Value.Should().NotBeNullOrWhiteSpace().And.NotBe(en.Value);
        Regex.IsMatch(he.Value, "[\\u0590-\\u05FF]").Should().BeTrue("the Hebrew text is Hebrew");
        en.Position.Should().BeLessThan(KeyOf(english, "LegacyNote_WrittenBy").Position, "new keys go just before LegacyNote_WrittenBy");
        he.Position.Should().BeLessThan(KeyOf(hebrew, "LegacyNote_WrittenBy").Position);
    }

    private static string StripComments(string css) => Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);

    [Fact]
    public void TheLabelStyle_LivesInCalendarAnnotationsCss_BeforeTheLegacySection_WithAnExplicitTextColourAndLogicalProperties()
    {
        var raw = CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css");
        var at = raw.IndexOf(".cal-from-overview", StringComparison.Ordinal);
        at.Should().BeGreaterThan(0, "the label has a rule");
        at.Should().BeLessThan(raw.IndexOf("LEG-01: legacy day notes", StringComparison.Ordinal), "new CSS goes before the LEG-01 section");

        var css = StripComments(raw);
        var rule = Regex.Match(css, @"(?<![\w-])\.cal-from-overview\s*\{(?<body>[^{}]*)\}").Groups["body"].Value;
        rule.Should().NotBeNullOrWhiteSpace();
        Regex.IsMatch(rule, @"(?<![\w-])color\s*:").Should().BeTrue("a labelled surface states its own text colour (both themes)");
        Regex.IsMatch(rule, @"(?<![\w-])(margin|padding)-(left|right)\s*:|(?<![\w-])(left|right)\s*:|text-align\s*:\s*(left|right)").Should().BeFalse(
            "logical properties only: RTL is the default");

        foreach (var protectedFile in new[] { "calendar.css", "components.css" })
            CssTestHelpers.ReadRepoFile("wwwroot", "css", protectedFile).Should().NotContain("cal-from-overview");
    }
}
