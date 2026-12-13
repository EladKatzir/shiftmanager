using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using ShiftManager.Models.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// OV-02 (behind FF_CALENDAR_ANNOTATIONS): the Overview page refreshes in place on a peer's change, and is keyboard-navigable.
/// <list type="bullet">
/// <item><b>Source pins</b> (the behaviour is in <c>tests/js/overview-inplace-refresh.test.js</c> and
/// <c>tests/js/overview-keyboard.test.js</c>): the in-place script exists once, only inside <c>@if (modeConfig is not null)</c>
/// (the switch), it never names <c>GetOverviewData</c> and never reloads; the switch-off refresh block is unchanged (hash); the
/// keyboard script is linked, and the period links carry <c>data-cal-nav</c>, only with the switch on.</item>
/// <item><b>The page query-count pin</b> (05 §14, as the Shifts and Chores pages have one): one render of the Overview page reads
/// the annotation tables exactly twice (<c>CalendarFreeTexts</c>, <c>CalendarCellNotes</c>), the mode preference once and the
/// draft tables not at all; with the switch off, or for a caller who may not view the calendar, none of the six. An in-place
/// refresh is the page fetched again with <c>X-Requested-With</c>, so the pin also holds for that request.</item>
/// </list>
/// Real SQLite (<see cref="CalendarAnnotationWorld"/>).
/// </summary>
public sealed class OverviewInPlaceRefreshTests : IDisposable
{
    private const string Preferences = "UserCalendarModePreferences";
    private const string Staged = "DraftAnnotationChanges";
    private const string Sessions = "DraftSessions";

    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    // ---- source pins ------------------------------------------------------------------------------------------------------

    private static string PageSource()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Pages", "Calendar", "Overview.cshtml")))
            dir = Path.GetDirectoryName(dir);
        dir.Should().NotBeNull("the repository root is above the test binaries");
        return File.ReadAllText(Path.Combine(dir!, "Pages", "Calendar", "Overview.cshtml")).Replace("\r\n", "\n");
    }

    private static string InPlaceScript(string page)
    {
        var start = page.IndexOf("// OV-02", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the page carries the OV-02 in-place refresh script");
        var end = page.IndexOf("</script>", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);
        return page[start..end];
    }

    /// <summary>The text between the nearest <c>@if (modeConfig is not null)</c> before <paramref name="marker"/> and the marker.</summary>
    private static string SinceTheSwitchGate(string page, string marker)
    {
        var at = page.IndexOf(marker, StringComparison.Ordinal);
        at.Should().BeGreaterThan(0, marker + " is on the page");
        var gate = page.LastIndexOf("@if (modeConfig is not null)", at, StringComparison.Ordinal);
        gate.Should().BeGreaterThan(page.IndexOf("@section Scripts", StringComparison.Ordinal),
            marker + " sits in the Scripts section, behind the switch gate");
        return page[gate..at];
    }

    [Fact]
    public void TheInPlaceScript_ExistsOnce_AndOnlyInsideTheSwitchBlock()
    {
        var page = PageSource();

        Regex.Matches(page, "// OV-02").Count.Should().Be(1);
        var sinceGate = SinceTheSwitchGate(page, "// OV-02");
        sinceGate.Should().NotContain("}", "no block closes between the switch gate and the script: it is inside the gate");
    }

    [Fact]
    public void TheInPlaceScript_RoutesThroughTheInPlaceRefresh_NeverGetOverviewData_NeverReloads()
    {
        // Code only: the comments of the script explain what it does NOT call.
        var script = string.Join('\n', InPlaceScript(PageSource()).Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        script.Should().Contain("function refreshCalendarData");
        script.Should().Contain("triggerCalendarRefresh");
        script.Should().NotContain("GetOverviewData", "the page itself is fetched: it resolves the viewed desk with the tenant resolver");
        script.Should().NotContain("location.reload", "the guard-aware refresh decides when (and whether) to reload");
        script.Should().NotContain("location.href");
    }

    [Fact]
    public void TheSwitchOffBlock_IsUnchanged()
    {
        var page = PageSource();
        var start = page.IndexOf("// Refresh calendar data via AJAX", StringComparison.Ordinal);
        var end = page.IndexOf("// Update calendar with new filter selections", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);
        end.Should().BeGreaterThan(start);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(page[start..end]))).ToLowerInvariant();

        hash.Should().Be("4c29df0b6820b0ce3f7e17716d1f3b0c2f39f0fe1df22278afed0f8f95917c28",
            "with the switch off the page's refresh code is today's bytes");
        page.Should().Contain("onRefresh: refreshCalendarData,").And.Contain("onNoteChanged: handleNoteChanged");
    }

    [Fact]
    public void TheKeyboardScript_IsLinkedOnce_OnlyWithTheSwitchOn()
    {
        var page = PageSource();

        const string Tag = "<script src=\"~/js/calendar-keyboard-nav.js\"";
        Regex.Matches(page, Regex.Escape(Tag)).Count.Should().Be(1, "linked once");
        SinceTheSwitchGate(page, Tag)
            .Should().NotContain("}", "the link is inside the switch gate: with the switch off the Scripts section is today's bytes");
    }

    [Fact]
    public void ThePeriodLinks_CarryDataCalNav_OnlyThroughTheSwitchedAttribute()
    {
        var page = PageSource();

        // Razor writes a conditional data-* attribute even when it is null, so the attribute is a constant HtmlString that
        // exists only with the switch on (the layout does the same for data-calendar-modes). No literal attribute in the markup.
        Regex.Matches(page, "HtmlString\\(\" data-cal-nav=\\\\\"(prev|next)\\\\\"\"\\)").Count.Should().Be(2, "two constants: prev and next");
        page.Should().NotContain("data-cal-nav=\"", "no literal attribute in the markup");
        page.Should().Contain("\"@Localizer[\"Previous\"]\"@").And.Contain("\"@Localizer[\"Next\"]\"@",
            "the attribute is glued to the end of the link's last attribute (no whitespace changes with the switch off)");
    }

    // ---- the page query-count pin ----------------------------------------------------------------------------------------------

    private async Task SeedAsync()
    {
        await _world.SeedPersonasAsync();
        await SeedAnnotationsAsync();
    }

    private async Task SeedAnnotationsAsync()
    {
        var overview = CalendarRef.Overview(W.Desk1);
        var service = new CalendarAnnotationService(_world.Db, new W.FixedTime(W.D));
        await service.SaveFreeTextAsync(new CellAnchor(overview, AnnotationAnchorKind.PersonDay, W.D, W.Alice), "Back after lunch", 0, W.PEmployee);
        await service.SaveFreeTextAsync(new CellAnchor(overview, AnnotationAnchorKind.DateHeader, W.D, 0), "Desk day", 0, W.PEmployee);
        await service.CreateNoteAsync(new CellAnchor(overview, AnnotationAnchorKind.PersonDay, W.D, W.Alice), "call her", W.PLead);
        _world.Db.ChangeTracker.Clear();
    }

    private static void ShouldBeTheBudget(AnnotationQueryCounter counter, string because)
    {
        counter.CountFor("CalendarFreeTexts").Should().Be(1, because);
        counter.CountFor("CalendarCellNotes").Should().Be(1, because);
        counter.CountFor("CalendarFreeTextRevisions").Should().Be(0, "a render never reads history");
        counter.CountFor("CalendarCellNoteRevisions").Should().Be(0, "a render never reads history");
        counter.AnnotationContentCommands.Should().HaveCount(2, because);
        counter.CountFor(Preferences).Should().Be(1, "the stored mode is one read of its own (not an annotation query)");
        counter.CountFor(Staged).Should().Be(0, "Overview has no draft: nothing staged is read");
        counter.CountFor(Sessions).Should().Be(0, "Overview has no draft: no draft session is looked for");
    }

    [Theory]
    [InlineData(W.PEmployee, false)]
    [InlineData(W.PLead, false)]
    [InlineData(W.PEmployee, true)]
    public async Task OneRender_ReadsTheAnnotationTablesExactlyTwice(int persona, bool asARefreshFetch)
    {
        await SeedAsync();
        var counter = new AnnotationQueryCounter();
        using var page = new OverviewPageKit(_world, persona, interceptor: counter);
        if (asARefreshFetch)
            page.Http.Request.Headers["X-Requested-With"] = "XMLHttpRequest";

        var (model, config) = await page.RenderAsync();

        config.Should().NotBeNull();
        config!.ScopeKey.Should().Be("overview:" + W.Desk1, "the viewed desk, from the tenant resolver");
        model.CalendarData.Rows.Should().NotBeEmpty();
        model.CalendarData.Annotations!.Cells.Should().NotBeEmpty("the render really drew stored annotations");
        ShouldBeTheBudget(counter, "one range read per table, whatever the person or the request kind");
    }

    [Fact]
    public async Task TheRefresh_FollowsTheSwitchedDesk_NotTheHomeDeskClaim()
    {
        await SeedAsync();
        using var page = new OverviewPageKit(_world, W.POwner, switchedDesk: W.Desk2);

        var (model, config) = await page.RenderAsync();

        model.CompanyId.Should().Be(W.Desk2, "the page a refresh fetches is the desk the switcher selected");
        config!.ScopeKey.Should().Be("overview:" + W.Desk2);
    }

    [Fact]
    public async Task TheCount_DoesNotGrowWithTheData()
    {
        async Task<(int Content, int Total)> RenderAsync()
        {
            var counter = new AnnotationQueryCounter();
            using var page = new OverviewPageKit(_world, W.PEmployee, interceptor: counter);
            await page.RenderAsync();
            ShouldBeTheBudget(counter, "the budget is a constant");
            return (counter.AnnotationContentCommands.Count, counter.Commands.Count);
        }

        await _world.SeedPersonasAsync();
        var empty = await RenderAsync();
        await SeedAnnotationsAsync();
        var seeded = await RenderAsync();

        seeded.Content.Should().Be(empty.Content).And.Be(2);
        seeded.Total.Should().Be(empty.Total, "annotations add no command of any kind to the render");
    }

    [Fact]
    public async Task WithTheSwitchOff_TheRenderSendsNoCommandToAnyAnnotationOrDraftTable()
    {
        await SeedAsync();
        var counter = new AnnotationQueryCounter();
        using var page = new OverviewPageKit(_world, W.PEmployee, switchOn: false, interceptor: counter);

        var (model, config) = await page.RenderAsync();

        config.Should().BeNull();
        model.CalendarData.Annotations.Should().BeNull();
        foreach (var table in new[] { "CalendarFreeTexts", "CalendarCellNotes", "CalendarFreeTextRevisions",
                     "CalendarCellNoteRevisions", Preferences, Staged, Sessions })
            counter.CountFor(table).Should().Be(0, table);
    }
}
