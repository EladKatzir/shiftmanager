using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// OD-02 (behind FF_CALENDAR_ANNOTATIONS): the On-Call page refreshes in place on a peer's duty change, through
/// <c>CalendarEditGuard</c>.
/// <list type="bullet">
/// <item><b>Source pins</b> (the behaviour is in <c>tests/js/oncall-inplace-refresh.test.js</c>): the in-place script exists once, only
/// inside <c>@if (modeConfig is not null)</c> (the switch), after the page's main script (its declaration is the later one); it routes
/// through <c>triggerCalendarRefresh</c>, never names <c>GetOnCallData</c>, never reloads, and its only Razor expression is the viewed
/// area (the early return with no area is kept); the switch-off refresh block and the realtime wiring are unchanged (hash); the
/// broadcaster is registered.</item>
/// <item><b>The page query-count pin</b> (05 section 14, as the Shifts, Chores and Overview pages have one): an in-place refresh is the
/// page fetched again with <c>X-Requested-With</c>; that request reads the annotation tables exactly twice (<c>CalendarFreeTexts</c>,
/// <c>CalendarCellNotes</c>), the mode preference once and the draft tables not at all; with the switch off none of the six. The
/// duty broadcast adds no work to a page render (it is a side effect of the writers).</item>
/// </list>
/// Real SQLite (<see cref="CalendarAnnotationWorld"/>, <see cref="OnCallPageKit"/>).
/// </summary>
public sealed class OnCallInPlaceRefreshTests : IDisposable
{
    private const string Preferences = "UserCalendarModePreferences";
    private const string Staged = "DraftAnnotationChanges";
    private const string Sessions = "DraftSessions";

    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    // ---- source pins ------------------------------------------------------------------------------------------------------

    private static string RepositoryFile(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Pages", "Calendar", "OnCall.cshtml")))
            dir = Path.GetDirectoryName(dir);
        dir.Should().NotBeNull("the repository root is above the test binaries");
        return File.ReadAllText(Path.Combine(new[] { dir! }.Concat(parts).ToArray())).Replace("\r\n", "\n");
    }

    private static string PageSource() => RepositoryFile("Pages", "Calendar", "OnCall.cshtml");

    private static string InPlaceScript(string page)
    {
        var start = page.IndexOf("// OD-02", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the page carries the OD-02 in-place refresh script");
        var end = page.IndexOf("</script>", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);
        return page[start..end];
    }

    private static string Sha(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    [Fact]
    public void TheInPlaceScript_ExistsOnce_OnlyInsideTheSwitchBlock_AfterTheMainScript()
    {
        var page = PageSource();

        Regex.Matches(page, "// OD-02").Count.Should().Be(1);
        var at = page.IndexOf("// OD-02", StringComparison.Ordinal);
        var gate = page.LastIndexOf("@if (modeConfig is not null)", at, StringComparison.Ordinal);
        gate.Should().BeGreaterThan(page.IndexOf("@section Scripts", StringComparison.Ordinal),
            "the script sits in the Scripts section, behind the switch gate");
        page[gate..at].Should().NotContain("}", "no block closes between the switch gate and the script: it is inside the gate");
        gate.Should().BeGreaterThan(page.IndexOf("// Refresh calendar data via AJAX", StringComparison.Ordinal),
            "after the main script, so a function declared here is the later declaration and wins");
    }

    [Fact]
    public void TheInPlaceScript_RoutesThroughTheInPlaceRefresh_NeverGetOnCallData_NeverReloads()
    {
        // Code only: the comments of the script explain what it does NOT call.
        var script = string.Join('\n', InPlaceScript(PageSource()).Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        script.Should().Contain("function refreshCalendarData");
        script.Should().Contain("triggerCalendarRefresh");
        script.Should().NotContain("GetOnCallData", "the page itself is fetched: it carries its own area in the query string");
        script.Should().NotContain("location.reload", "the guard-aware refresh decides when (and whether) to reload");
        script.Should().NotContain("location.href");
    }

    [Fact]
    public void TheInPlaceScript_KeepsTheNoAreaEarlyReturn_AndItsOnlyRazorExpressionIsTheViewedArea()
    {
        var script = InPlaceScript(PageSource());

        Regex.Matches(script, "@[A-Za-z(]").Count.Should().Be(1, "one Razor hole");
        script.Should().Contain("@(Model.AreaId ?? 0)");
        script.Should().Contain("if (areaId <= 0) return;", "with no area selected the refresh returns early, as today");
    }

    [Fact]
    public void TheSwitchOffBlocks_AreUnchanged()
    {
        var page = PageSource();
        var start = page.IndexOf("// Refresh calendar data via AJAX", StringComparison.Ordinal);
        var end = page.IndexOf("// Update calendar with new filter selections", StringComparison.Ordinal);
        var wiring = page.IndexOf("// Initialize real-time updates", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);
        end.Should().BeGreaterThan(start);
        wiring.Should().BeGreaterThan(0).And.BeLessThan(start);

        Sha(page[start..end]).Should().Be("c112a682990f36200b5b2fa4aebc51cf7139335fb59ab3a8d9c773e4c58d6d71",
            "with the switch off the page's refresh code is today's bytes");
        Sha(page[wiring..start]).Should().Be("0b3819c9f6c64e26282b0a19356196fdaa6c5cae0eb2c09cb13fcbbce5a6888c",
            "the realtime wiring (onRefresh, onOnCallChanged) is today's bytes");
    }

    [Fact]
    public void TheBroadcaster_IsRegisteredForInjection_NextToTheNotificationService()
    {
        var program = RepositoryFile("Program.cs");

        program.Should().Contain("AddScoped<IOnCallBroadcaster, OnCallBroadcaster>()");
    }

    // ---- the page query-count pin ----------------------------------------------------------------------------------------------

    private async Task SeedAsync()
    {
        await _world.SeedPersonasAsync();
        var service = new CalendarAnnotationService(_world.Db, new W.FixedTime(W.D));
        var onDuty = CalendarRef.OnDuty(W.Area1);
        await service.SaveFreeTextAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DutySlot, W.D, 0), "Backup if Noa sick", 0, W.POnDutyManager);
        await service.SaveFreeTextAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DateHeader, W.D, 0), "Holiday week", 0, W.POnDutyManager);
        await service.CreateNoteAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DutySlot, W.D, 1), "call the base first", W.PEmployee);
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
        counter.CountFor(Staged).Should().Be(0, "outside Draft Mode nothing staged is read");
        counter.CountFor(Sessions).Should().Be(0, "outside Draft Mode no draft session is looked for");
    }

    [Theory]
    [InlineData(W.PEmployee)]
    [InlineData(W.POnDutyManager)]
    [InlineData(W.PTrainee)]
    public async Task TheRefreshFetch_ReadsTheAnnotationTablesExactlyTwice(int persona)
    {
        await SeedAsync();
        var counter = new AnnotationQueryCounter();
        using var page = new OnCallPageKit(_world, persona, interceptor: counter);
        page.Http.Request.Headers["X-Requested-With"] = "XMLHttpRequest"; // what triggerCalendarRefresh sends

        var (model, config) = await page.RenderAsync(areaId: W.Area1);

        config.Should().NotBeNull();
        config!.ScopeKey.Should().Be("onduty:" + W.Area1, "the area the refreshed page is asked for (it is in its query string)");
        model.CalendarData.Annotations!.Cells.Should().NotBeEmpty("the render really drew stored annotations");
        ShouldBeTheBudget(counter, "one range read per table, whatever the person or the request kind");
    }

    [Fact]
    public async Task TheRefreshFetch_WithTheSwitchOff_SendsNoCommandToAnyAnnotationOrDraftTable()
    {
        await SeedAsync();
        var counter = new AnnotationQueryCounter();
        using var page = new OnCallPageKit(_world, W.PEmployee, switchOn: false, interceptor: counter);
        page.Http.Request.Headers["X-Requested-With"] = "XMLHttpRequest";

        var (model, config) = await page.RenderAsync(areaId: W.Area1);

        config.Should().BeNull();
        model.CalendarData.Annotations.Should().BeNull();
        foreach (var table in new[] { "CalendarFreeTexts", "CalendarCellNotes", "CalendarFreeTextRevisions",
                     "CalendarCellNoteRevisions", Preferences, Staged, Sessions })
            counter.CountFor(table).Should().Be(0, table);
    }
}
