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
/// UI-02-FX F3. <c>GET CellFragment</c> must follow the GRID's own gate (UI-02 brief: "one partial used by full renders and by
/// CellFragment so server and client rendering can never drift"). For a cell (slot or person day) the grid renders a
/// container only when there is something to show (own text, a live note, an inherited level); a writer's EMPTY cell and a
/// cleared-only cell get none (R116: no per-cell pencil on an empty cell). The fragment used to return a pencil container for
/// them, which a patcher would have drawn and a reload would have removed. A date HEADER keeps its container for a writer
/// (always) and has none for a reader without content. The version is a separate field and keeps the stored version either way.
/// <para>Every case renders the REAL grid (real builder, resolver, authorizer, service and <c>Default.cshtml</c>) and the REAL
/// endpoint over the same data, then compares: container present in both or in neither, the container's markup equal (the grid
/// puts a cell's <c>data-anchor-*</c> on the row, the fragment carries them itself), the version equal.</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CellFragmentGridParityTests : IAsyncLifetime
{
    private static readonly DateOnly D = W.D;
    private static readonly CalendarRef All = H.ShiftsM1;
    private static readonly CalendarRef Geo = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo);

    private readonly RazorPartialRenderer _host;
    private IServiceScope _scope = null!;
    private ICellAnnotationHtmlRenderer _fragmentRenderer = null!;
    private H _h = null!;

    public CellFragmentGridParityTests(RazorPartialRenderer host)
    {
        _host = host;
        CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;
    }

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

    /// <summary>The states, one DATE each (D + offset), so ONE grid render covers all of them.</summary>
    private enum State { Nothing = 0, Text = 1, ClearedOnly = 2, NoteOnly = 3, ClearedAndNote = 4, InheritedOnly = 5 }

    private static readonly State[] States = Enum.GetValues<State>();

    private static DateOnly DayOf(State state) => D.AddDays((int)state);

    private static readonly AnnotationAnchorKind[] Kinds =
        { AnnotationAnchorKind.DateHeader, AnnotationAnchorKind.ShiftSlot, AnnotationAnchorKind.PersonDay };

    private static CellAnchor AnchorOf(CalendarRef calendar, AnnotationAnchorKind kind, DateOnly day) => kind switch
    {
        AnnotationAnchorKind.DateHeader => H.Header(calendar, day),
        AnnotationAnchorKind.ShiftSlot => H.Slot(calendar, W.AlhutMorning, day),
        _ => H.Person(calendar, W.PEmployee, day)
    };

    /// <summary>Stores every state, for every kind, at the viewed level (and, for InheritedOnly, at the OTHER level).</summary>
    private async Task SeedAsync(CalendarRef viewed)
    {
        var other = viewed.TabId is null ? Geo : All;
        const int admin = W.PMoleculeAdmin;
        foreach (var kind in Kinds)
        {
            await _h.SaveFreeTextAsync(AnchorOf(viewed, kind, DayOf(State.Text)), "own text", 0, admin);

            var cleared = AnchorOf(viewed, kind, DayOf(State.ClearedOnly));
            await _h.SaveFreeTextAsync(cleared, "to be cleared", 0, admin);
            await _h.SaveFreeTextAsync(cleared, "", 1, admin);

            await _h.CreateNoteAsync(AnchorOf(viewed, kind, DayOf(State.NoteOnly)), "a note", admin);

            var both = AnchorOf(viewed, kind, DayOf(State.ClearedAndNote));
            await _h.SaveFreeTextAsync(both, "gone", 0, admin);
            await _h.SaveFreeTextAsync(both, "", 1, admin);
            await _h.CreateNoteAsync(both, "still a note", admin);

            await _h.SaveFreeTextAsync(AnchorOf(other, kind, DayOf(State.InheritedOnly)), "other level text", 0, admin);
        }
    }

    private async Task<string> RenderGridAsync(int userId, CalendarRef viewed)
    {
        using var caller = _h.World.As(userId);
        var config = AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, viewed.TabId)!;
        config.Enabled = true;
        var rowIds = new[] { $"shift-{W.AlhutMorning}", $"user-{W.PEmployee}" };
        var builder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(caller.Db, new W.FixedTime(D)), new W.FixedTime(D));
        var grid = await builder.BuildAsync(config, userId, D, D.AddDays(6), rowIds);
        grid.Should().NotBeNull();
        var model = new ExcelCalendarTableViewModel
        {
            StartDate = D,
            EndDate = D.AddDays(6),
            ViewMode = "week",
            CalendarType = "shifts",
            Rows = rowIds.Select(id => new ExcelCalendarRow { Id = id, Label = id }).ToList(),
            TotalRows = 3,
            AnnotationConfig = config,
            Annotations = grid
        };
        return await _host.RenderAsync(ShiftManager.Tests.UnitTests.ViewComponents.CalendarGridSwitchOffPinTests.GridView, model);
    }

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The annotation container the grid drew for the anchor, or "" when it drew none.</summary>
    private static string GridContainer(string html, AnnotationAnchorKind kind, DateOnly day)
    {
        if (kind == AnnotationAnchorKind.DateHeader)
        {
            var th = Regex.Match(html, "<th class=\"excel-calendar__header-day[^\"]*\"[^>]*data-date=\"" + Day(day) + "\">.*?</th>", RegexOptions.Singleline);
            th.Success.Should().BeTrue("the header of {0} renders", day);
            var band = Regex.Match(th.Value, "<div class=\"cal-annot cal-annot--header.*</div>", RegexOptions.Singleline);
            return band.Success ? band.Value.Trim() : "";
        }
        var rowId = kind == AnnotationAnchorKind.ShiftSlot ? $"shift-{W.AlhutMorning}" : $"user-{W.PEmployee}";
        var tr = Regex.Match(html, "<tr[^>]*data-row-id=\"" + Regex.Escape(rowId) + "\".*?</tr>", RegexOptions.Singleline);
        tr.Success.Should().BeTrue("the row {0} renders", rowId);
        var td = Regex.Match(tr.Value, "<td[^>]*data-date=\"" + Day(day) + "\"[^>]*>.*?</td>", RegexOptions.Singleline);
        td.Success.Should().BeTrue("the cell of {0} {1} renders", rowId, day);
        var cell = Regex.Match(td.Value, "<div class=\"cal-annot[ \"].*(?=</td>)", RegexOptions.Singleline);
        return cell.Success ? cell.Value.Trim() : "";
    }

    /// <summary>A cell's container in the grid carries only <c>data-annot-v</c>, and only when it is above 0 (05 §14, the markup
    /// budget: the anchor sits on the row, an absent version is 0). The fragment is standalone: it carries the anchor and always
    /// the version. Those two differences, and only those, are taken off before the two are compared.</summary>
    private static string WithoutAnchorAttributes(string container) =>
        Regex.Replace(container, " data-anchor-(kind|target|writable)=\"[^\"]*\"| data-annot-v=\"0\"", "");

    private async Task<(string Html, int Version)> FragmentAsync(int userId, CellAnchor anchor)
    {
        CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;
        var result = await _h.GetAsync(userId, H.CellQuery(anchor), s => new CellFragmentModel(s, _fragmentRenderer, DraftAnnotationTestKit.Staging(s)),
            p => p.OnGetAsync());
        var json = H.JsonOf(result);
        return (json.GetProperty("html").GetString() ?? "", json.GetProperty("version").GetInt32());
    }

    private async Task<int> CellVersionAsync(int userId, CellAnchor anchor)
    {
        var result = await _h.GetAsync(userId, H.CellQuery(anchor), s => new CellModel(s, DraftAnnotationTestKit.Staging(s)), p => p.OnGetAsync());
        var json = H.JsonOf(result);
        return json.TryGetProperty("freeText", out var freeText) && freeText.ValueKind == System.Text.Json.JsonValueKind.Object
            ? freeText.GetProperty("version").GetInt32()
            : 0;
    }

    private sealed record Outcome(string Case, bool GridHasContainer, bool FragmentHasHtml, bool MarkupEqual, int GridVersion, int FragmentVersion, int CellVersion, string Left = "", string Right = "");

    private async Task<List<Outcome>> CompareAsync(int userId, CalendarRef viewed)
    {
        await SeedAsync(viewed);
        var grid = await RenderGridAsync(userId, viewed);
        var outcomes = new List<Outcome>();
        foreach (var kind in Kinds)
        {
            foreach (var state in States)
            {
                var day = DayOf(state);
                var anchor = AnchorOf(viewed, kind, day);
                var container = GridContainer(grid, kind, day);
                var (html, version) = await FragmentAsync(userId, anchor);
                var cellVersion = await CellVersionAsync(userId, anchor);
                var gridVersion = Regex.Match(container, "data-annot-v=\"(\\d+)\"") is { Success: true } m
                    ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
                    : 0;   // a drawn container without the attribute = version 0 (the grid writes it only when > 0 or when it carries the anchor)
                var left = kind == AnnotationAnchorKind.DateHeader ? container : WithoutAnchorAttributes(html.Trim());
                var right = kind == AnnotationAnchorKind.DateHeader ? html.Trim() : container;
                outcomes.Add(new Outcome($"{kind} / {state}", container.Length > 0, html.Trim().Length > 0,
                    string.Equals(left, right, StringComparison.Ordinal), gridVersion, version, cellVersion, left, right));
            }
        }
        return outcomes;
    }

    public static IEnumerable<object[]> Viewers()
    {
        yield return new object[] { "a writer on All", W.PMoleculeAdmin, All };
        yield return new object[] { "a writer on the Geo tab", W.PMoleculeAdmin, Geo };
        yield return new object[] { "a reader on All", W.PEmployee, All };
        yield return new object[] { "a reader on the Geo tab", W.PEmployee, Geo };
    }

    // ---- grid == fragment, for every case -------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Viewers))]
    public async Task TheGridAndTheFragment_DrawTheSameContainer_ForEveryCase(string viewer, int userId, CalendarRef viewed)
    {
        var outcomes = await CompareAsync(userId, viewed);

        outcomes.Where(o => o.GridHasContainer != o.FragmentHasHtml)
            .Select(o => $"{o.Case}: grid {(o.GridHasContainer ? "draws a container" : "draws none")}, fragment html is {(o.FragmentHasHtml ? "a container" : "empty")}")
            .Should().BeEmpty($"{viewer}: the fragment must follow the grid's gate");
        outcomes.Where(o => o.GridHasContainer && o.FragmentHasHtml && !o.MarkupEqual).Select(o => $"{o.Case}{Environment.NewLine}  left : {o.Left}{Environment.NewLine}  right: {o.Right}")
            .Should().BeEmpty($"{viewer}: the same partial, the same bytes (apart from the anchor attributes the row carries in the grid)");
    }

    [Theory]
    [MemberData(nameof(Viewers))]
    public async Task TheVersion_IsTheStoredVersion_WhetherOrNotAContainerIsDrawn(string viewer, int userId, CalendarRef viewed)
    {
        var outcomes = await CompareAsync(userId, viewed);

        outcomes.Where(o => o.FragmentVersion != o.CellVersion).Select(o => $"{o.Case}: fragment {o.FragmentVersion}, GET Cell {o.CellVersion}")
            .Should().BeEmpty($"{viewer}: the fragment's version is GET Cell's, also for an empty html");
        outcomes.Where(o => o.GridHasContainer && o.GridVersion != o.FragmentVersion)
            .Select(o => $"{o.Case}: grid data-annot-v {o.GridVersion}, fragment {o.FragmentVersion}")
            .Should().BeEmpty($"{viewer}: a drawn container carries the version the fragment answers");
    }

    // ---- the table of expectations (so "both draw nothing" cannot pass vacuously) -------------------------------------------

    [Fact]
    public async Task AWriter_OnAll_GetsExactlyTheseContainers()
    {
        var outcomes = await CompareAsync(W.PMoleculeAdmin, All);
        var drawn = outcomes.ToDictionary(o => o.Case, o => (o.GridHasContainer, o.FragmentHasHtml));

        // a date header: always for a writer (the pencil), whatever it holds
        foreach (var state in States)
            drawn[$"DateHeader / {state}"].Should().Be((true, true), $"a writer's header / {state}");
        // a cell: only when there is something to show
        foreach (var kind in new[] { AnnotationAnchorKind.ShiftSlot, AnnotationAnchorKind.PersonDay })
        {
            drawn[$"{kind} / Nothing"].Should().Be((false, false), "R116: no container (no pencil) on an empty writable cell");
            drawn[$"{kind} / ClearedOnly"].Should().Be((false, false), "a cleared-only cell shows nothing");
            drawn[$"{kind} / Text"].Should().Be((true, true));
            drawn[$"{kind} / NoteOnly"].Should().Be((true, true));
            drawn[$"{kind} / ClearedAndNote"].Should().Be((true, true));
            drawn[$"{kind} / InheritedOnly"].Should().Be((true, true));
        }
    }

    [Fact]
    public async Task AReader_OnAll_GetsNoHeaderContainerWithoutContent_AndNoneForAClearedOnlyCell()
    {
        var outcomes = await CompareAsync(W.PEmployee, All);
        var drawn = outcomes.ToDictionary(o => o.Case, o => (o.GridHasContainer, o.FragmentHasHtml));

        drawn["DateHeader / Nothing"].Should().Be((false, false), "a reader's empty header draws no layer");
        drawn["DateHeader / ClearedOnly"].Should().Be((false, false));
        drawn["DateHeader / Text"].Should().Be((true, true));
        drawn["ShiftSlot / Nothing"].Should().Be((false, false));
        drawn["ShiftSlot / ClearedOnly"].Should().Be((false, false));
    }

    [Fact]
    public async Task ACellThatDrawsNothing_StillAnswersItsStoredVersion()
    {
        var outcomes = await CompareAsync(W.PMoleculeAdmin, All);

        var cleared = outcomes.Single(o => o.Case == "ShiftSlot / ClearedOnly");
        cleared.FragmentHasHtml.Should().BeFalse();
        cleared.FragmentVersion.Should().Be(2, "save + clear = version 2: a client still learns the version from an empty html");
        outcomes.Single(o => o.Case == "ShiftSlot / Nothing").FragmentVersion.Should().Be(0);
    }

    [Fact]
    public async Task AWritersClearedOnlyHeader_IsDrawnWithItsVersion_InTheGridAndInTheFragment()
    {
        var outcomes = await CompareAsync(W.PMoleculeAdmin, All);

        var header = outcomes.Single(o => o.Case == "DateHeader / ClearedOnly");
        header.GridHasContainer.Should().BeTrue();
        header.FragmentHasHtml.Should().BeTrue();
        header.GridVersion.Should().Be(2);
        header.FragmentVersion.Should().Be(2);
        header.MarkupEqual.Should().BeTrue();
    }

    [Fact]
    public async Task OnTheWire_AnEmptyHtmlStillCarriesAVersionAndIndicators()
    {
        // the JSON shape does not change: { version, html, indicators }
        var anchor = AnchorOf(All, AnnotationAnchorKind.ShiftSlot, DayOf(State.Nothing));
        var result = await _h.GetAsync(W.PMoleculeAdmin, H.CellQuery(anchor), s => new CellFragmentModel(s, _fragmentRenderer, DraftAnnotationTestKit.Staging(s)),
            p => p.OnGetAsync());
        var json = H.JsonOf(result);

        json.GetProperty("html").GetString().Should().BeEmpty();
        json.GetProperty("version").GetInt32().Should().Be(0);
        json.GetProperty("indicators").GetArrayLength().Should().Be(1, "the chip indicator is still toggled off for this anchor");
        json.GetProperty("indicators")[0].GetProperty("hasAnnotations").GetBoolean().Should().BeFalse();
    }
}
