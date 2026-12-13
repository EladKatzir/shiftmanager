using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using ShiftManager.Models.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// CH-02 (behind FF_CALENDAR_ANNOTATIONS): the Chores page refreshes in place on a peer's chore change.
/// <list type="bullet">
/// <item><b>Source pins</b> (the behaviour is in <c>tests/js/chores-inplace-refresh.test.js</c>): the in-place script exists
/// once, only inside <c>@if (modeConfig is not null)</c> (the switch), it never names <c>GetChoresData</c> (open item C35) and
/// never reloads; the switch-off block is unchanged.</item>
/// <item><b>The page query-count pin</b> (05 §14, as the Shifts page has one): one render of the Chores page reads the
/// annotation tables exactly twice (<c>CalendarFreeTexts</c>, <c>CalendarCellNotes</c>), the mode preference once and the
/// draft tables not at all; with the switch off, or for a caller who may not view the calendar, none of the six. An in-place
/// refresh is the page fetched again with <c>X-Requested-With</c>, so the pin also holds for that request.</item>
/// </list>
/// Real SQLite (<see cref="CalendarAnnotationWorld"/>).
/// </summary>
public sealed class ChoresInPlaceRefreshTests : IDisposable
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
        while (dir is not null && !File.Exists(Path.Combine(dir, "Pages", "Calendar", "Chores.cshtml")))
            dir = Path.GetDirectoryName(dir);
        dir.Should().NotBeNull("the repository root is above the test binaries");
        return File.ReadAllText(Path.Combine(dir!, "Pages", "Calendar", "Chores.cshtml")).Replace("\r\n", "\n");
    }

    private static string InPlaceScript(string page)
    {
        var start = page.IndexOf("// CH-02", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the page carries the CH-02 in-place refresh script");
        var end = page.IndexOf("</script>", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);
        return page[start..end];
    }

    [Fact]
    public void TheInPlaceScript_ExistsOnce_AndOnlyInsideTheSwitchBlock()
    {
        var page = PageSource();

        Regex.Matches(page, "// CH-02").Count.Should().Be(1);
        var at = page.IndexOf("// CH-02", StringComparison.Ordinal);
        var gate = page.LastIndexOf("@if (modeConfig is not null)", at, StringComparison.Ordinal);
        gate.Should().BeGreaterThan(page.IndexOf("@section Scripts", StringComparison.Ordinal),
            "the script sits in the Scripts section, inside the block that exists only while the switch is on");
    }

    [Fact]
    public void TheInPlaceScript_RoutesThroughTheInPlaceRefresh_NeverGetChoresData_NeverReloads()
    {
        // Code only: the comments of the script explain what it does NOT call.
        var script = string.Join('\n', InPlaceScript(PageSource()).Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        script.Should().Contain("function refreshCalendarData");
        script.Should().Contain("triggerCalendarRefresh");
        script.Should().NotContain("GetChoresData", "C35: that endpoint still checks the caller's home desk");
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

        hash.Should().Be("8db9dfbe60336739673a8c3f9aef3147ff3cc770172f0d1226c198a00aff5b66",
            "with the switch off the page's refresh code is today's bytes");
        page.Should().Contain("onRefresh: refreshCalendarData,").And.Contain("onChoreChanged: handleChoreChanged");
    }

    // ---- the page query-count pin ----------------------------------------------------------------------------------------------

    private async Task SeedAsync()
    {
        await _world.SeedPersonasAsync();
        await SeedAnnotationsAsync();
    }

    private async Task SeedAnnotationsAsync()
    {
        var chores = CalendarRef.Chores(W.Molecule1);
        var service = new CalendarAnnotationService(_world.Db, new W.FixedTime(W.D));
        await service.SaveFreeTextAsync(new CellAnchor(chores, AnnotationAnchorKind.PersonDay, W.D, W.PLead), "Meeting", 0, W.PLead);
        await service.SaveFreeTextAsync(new CellAnchor(chores, AnnotationAnchorKind.PersonDay, W.D, W.PEmployee), "Mine", 0, W.PEmployee);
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
        counter.CountFor(Staged).Should().Be(0, "no draft is active: nothing staged is read");
        counter.CountFor(Sessions).Should().Be(0, "outside Draft Mode no draft session is looked for");
    }

    [Theory]
    [InlineData(W.PEmployee, false)]
    [InlineData(W.PAssigner, false)]
    [InlineData(W.PEmployee, true)]
    public async Task OneRender_ReadsTheAnnotationTablesExactlyTwice(int persona, bool asARefreshFetch)
    {
        await SeedAsync();
        var counter = new AnnotationQueryCounter();
        using var page = new ChoresPageKit(_world, persona, interceptor: counter);
        if (asARefreshFetch)
            page.Http.Request.Headers["X-Requested-With"] = "XMLHttpRequest";

        var (model, config) = await page.RenderAsync();

        config.Should().NotBeNull();
        model.CalendarData.Rows.Should().NotBeEmpty();
        model.CalendarData.Annotations!.Cells.Should().NotBeEmpty("the render really drew stored annotations");
        ShouldBeTheBudget(counter, "one range read per table, whatever the person or the request kind");
    }

    [Fact]
    public async Task TheCount_DoesNotGrowWithTheData()
    {
        async Task<(int Content, int Total)> RenderAsync()
        {
            var counter = new AnnotationQueryCounter();
            using var page = new ChoresPageKit(_world, W.PEmployee, interceptor: counter);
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
        using var page = new ChoresPageKit(_world, W.PEmployee, switchOn: false, interceptor: counter);

        var (model, config) = await page.RenderAsync();

        config.Should().BeNull();
        model.CalendarData.Annotations.Should().BeNull();
        foreach (var table in new[] { "CalendarFreeTexts", "CalendarCellNotes", "CalendarFreeTextRevisions",
                     "CalendarCellNoteRevisions", Preferences, Staged, Sessions })
            counter.CountFor(table).Should().Be(0, table);
    }
}
