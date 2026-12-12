using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// UI-02 fix round 2, review N1 (the rest of I-4). Round 1 made a cleared Free Text keep its stored version in
/// <c>GET CellFragment</c>, <c>GET Cell</c> and the grid's cells. A writer's DATE HEADER was missed: its band is always
/// drawn for a writer (even when empty), so a cleared-only header was drawn as a blank container with
/// <c>data-annot-v="0"</c> while the fragment and GET Cell answered the stored version N. An editor taking its base
/// version from the grid then got a 409 every time, and the patcher compared a live clear (N) with 0. The header's version
/// must be the stored version of the cleared row of the VIEWED level, the same value in the grid, in GET Cell and in the
/// fragment, with no preview markup and with no extra annotation query.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ClearedHeaderVersionTests : IAsyncLifetime
{
    private static readonly DateOnly D = W.D;
    private static readonly CalendarRef Geo = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo);
    private static readonly CalendarRef Tacti = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabTacti);

    private readonly RazorPartialRenderer _host;
    private IServiceScope _scope = null!;
    private ICellAnnotationHtmlRenderer _fragmentRenderer = null!;
    private H _h = null!;

    public ClearedHeaderVersionTests(RazorPartialRenderer host)
    {
        _host = host;
        English();
    }

    private static void English() => CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;

    public async Task InitializeAsync()
    {
        _scope = _host.Services.CreateScope();
        _fragmentRenderer = _scope.ServiceProvider.GetRequiredService<ICellAnnotationHtmlRenderer>();
        _h = await H.CreateAsync();
    }

    public Task DisposeAsync()
    {
        _h.Dispose();
        _scope.Dispose();
        return Task.CompletedTask;
    }

    public static IEnumerable<object[]> Levels()
    {
        yield return new object[] { "All", H.ShiftsM1 };
        yield return new object[] { "Geo tab", Geo };
    }

    private Task<IActionResult> FragmentAsync(int userId, CellAnchor anchor)
    {
        English();
        return _h.GetAsync(userId, H.CellQuery(anchor), s => new CellFragmentModel(s, _fragmentRenderer, DraftAnnotationTestKit.Staging(s)),
            p => p.OnGetAsync());
    }

    private Task<IActionResult> CellAsync(int userId, CellAnchor anchor) =>
        _h.GetAsync(userId, H.CellQuery(anchor), s => new CellModel(s, DraftAnnotationTestKit.Staging(s)), p => p.OnGetAsync());

    /// <summary>save "first" (version 1), then clear it (version 2).</summary>
    private async Task<int> SaveThenClearAsync(CellAnchor anchor, int editor)
    {
        await _h.SaveFreeTextAsync(anchor, "first", 0, editor);
        return await _h.SaveFreeTextAsync(anchor, "", 1, editor);
    }

    private async Task<string> RenderGridAsync(int userId, CalendarRef calendar)
    {
        using var caller = _h.World.As(userId);
        var config = AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, calendar.TabId)!;
        config.Enabled = true;
        var rowId = $"shift-{W.AlhutMorning}";
        var builder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(caller.Db, new W.FixedTime(D)), new W.FixedTime(D));
        var grid = await builder.BuildAsync(config, userId, D, D.AddDays(6), new[] { rowId });
        grid.Should().NotBeNull();
        var model = new ExcelCalendarTableViewModel
        {
            StartDate = D,
            EndDate = D.AddDays(6),
            ViewMode = "week",
            CalendarType = "shifts",
            Rows = { new ExcelCalendarRow { Id = rowId, Label = "Morning" } },
            TotalRows = 2,
            AnnotationConfig = config,
            Annotations = grid
        };
        return await _host.RenderAsync(ShiftManager.Tests.UnitTests.ViewComponents.CalendarGridSwitchOffPinTests.GridView, model);
    }

    /// <summary>The <c>&lt;th&gt;</c> of one date header, with everything the annotation layer wrote into it.</summary>
    private static string HeaderOf(string html, DateOnly day)
    {
        var match = Regex.Match(html,
            "<th class=\"excel-calendar__header-day[^\"]*\"[^>]*data-date=\"" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\">.*?</th>",
            RegexOptions.Singleline);
        match.Success.Should().BeTrue("the header of {0} must render", day);
        return match.Value;
    }

    // ---- the grid's header == GET Cell == the fragment -------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Levels))]
    public async Task AWritersClearedOnlyHeader_CarriesTheStoredVersion_WithoutAPreview(string level, CalendarRef calendar)
    {
        var header = H.Header(calendar);
        var cleared = await SaveThenClearAsync(header, W.PMoleculeAdmin);
        cleared.Should().Be(2, "the {0} level: version 2 after save + clear", level);

        var th = HeaderOf(await RenderGridAsync(W.PMoleculeAdmin, calendar), D);

        th.Should().Contain("cal-annot--header", "a writer's header is always drawn, empty or not")
            .And.Contain("data-annot-v=\"2\"", "the cleared row keeps its version: an editor's base and the patcher's drop rule")
            .And.NotContain("data-annot-v=\"0\"");
        th.Should().NotContain("cal-annot__text").And.NotContain("first", "no preview markup for an empty text");
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public async Task TheGridHeader_GetCell_AndTheFragment_ReportTheSameVersion(string level, CalendarRef calendar)
    {
        var header = H.Header(calendar);
        await SaveThenClearAsync(header, W.PMoleculeAdmin);

        var th = HeaderOf(await RenderGridAsync(W.PMoleculeAdmin, calendar), D);
        var gridVersion = int.Parse(Regex.Match(th, "data-annot-v=\"(\\d+)\"").Groups[1].Value, CultureInfo.InvariantCulture);
        var cellVersion = H.JsonOf(await CellAsync(W.PMoleculeAdmin, header)).GetProperty("freeText").GetProperty("version").GetInt32();
        var fragment = H.JsonOf(await FragmentAsync(W.PMoleculeAdmin, header));

        gridVersion.Should().Be(cellVersion, "{0}: grid == GET Cell", level);
        fragment.GetProperty("version").GetInt32().Should().Be(cellVersion, "{0}: fragment == GET Cell", level);
        fragment.GetProperty("html").GetString().Should().Contain($"data-annot-v=\"{cellVersion}\"");
        cellVersion.Should().Be(2);
    }

    [Fact]
    public async Task AfterAClearAndAFurtherSave_TheHeaderFollowsTheVersion_AndShowsTheText()
    {
        var header = H.Header(H.ShiftsM1);
        await SaveThenClearAsync(header, W.PMoleculeAdmin);
        await _h.SaveFreeTextAsync(header, "again", 2, W.PMoleculeAdmin);

        var th = HeaderOf(await RenderGridAsync(W.PMoleculeAdmin, H.ShiftsM1), D);

        th.Should().Contain("data-annot-v=\"3\"").And.Contain("again");
    }

    [Fact]
    public async Task AHeaderThatWasNeverWritten_StillCarriesVersionZero_ForAWriter()
    {
        var th = HeaderOf(await RenderGridAsync(W.PMoleculeAdmin, H.ShiftsM1), D);

        th.Should().Contain("cal-annot--header").And.Contain("data-annot-v=\"0\"", "never written: the base of the first save is 0");
    }

    // ---- scope of the version ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task OnlyTheClearedDateCarriesTheVersion_TheNextDaysHeaderIsStillZero()
    {
        await SaveThenClearAsync(H.Header(H.ShiftsM1), W.PMoleculeAdmin);

        var html = await RenderGridAsync(W.PMoleculeAdmin, H.ShiftsM1);

        HeaderOf(html, D).Should().Contain("data-annot-v=\"2\"");
        HeaderOf(html, D.AddDays(1)).Should().Contain("data-annot-v=\"0\"");
    }

    [Fact]
    public async Task ACleared_CalendarLevelHeader_IsNotTheVersionOfATabsHeader()
    {
        await SaveThenClearAsync(H.Header(H.ShiftsM1), W.PMoleculeAdmin);   // the All level, cleared (version 2)

        var th = HeaderOf(await RenderGridAsync(W.PMoleculeAdmin, Geo), D);

        th.Should().Contain("data-annot-v=\"0\"", "the cleared row belongs to the All level, not to the Geo tab");
        th.Should().NotContain("data-annot-v=\"2\"");
    }

    [Fact]
    public async Task ACleared_TabLevelHeader_IsNotTheVersionOfTheCalendarLevelHeader_NorOfAnotherTab()
    {
        await SaveThenClearAsync(H.Header(Geo), W.PMoleculeAdmin);          // Geo tab level, cleared (version 2)

        HeaderOf(await RenderGridAsync(W.PMoleculeAdmin, H.ShiftsM1), D).Should().Contain("data-annot-v=\"0\"");
        HeaderOf(await RenderGridAsync(W.PMoleculeAdmin, Tacti), D).Should().Contain("data-annot-v=\"0\"");
    }

    [Fact]
    public async Task AHeaderWithANoteAndAClearedText_StillCarriesTheClearedVersion()
    {
        var header = H.Header(H.ShiftsM1);
        await SaveThenClearAsync(header, W.PMoleculeAdmin);
        await _h.CreateNoteAsync(header, "day remark", W.PMoleculeAdmin);

        var th = HeaderOf(await RenderGridAsync(W.PMoleculeAdmin, H.ShiftsM1), D);

        th.Should().Contain("data-annot-v=\"2\"").And.Contain("cal-notes-marker");
        th.Should().NotContain("cal-annot__text");
    }

    // ---- a reader gets no header layer, so no version either -----------------------------------------------------------------

    [Fact]
    public async Task AReader_GetsNoHeaderContainer_SoTheClearedVersionIsNotRenderedForThem()
    {
        await SaveThenClearAsync(H.Header(H.ShiftsM1), W.PMoleculeAdmin);

        var th = HeaderOf(await RenderGridAsync(W.PEmployee, H.ShiftsM1), D);

        th.Should().NotContain("cal-annot").And.NotContain("data-annot-v", "nothing to draw for a reader: no layer, no version");
    }
}
