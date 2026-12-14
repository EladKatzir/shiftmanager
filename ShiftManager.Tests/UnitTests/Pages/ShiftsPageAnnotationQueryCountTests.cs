using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// SH-01 (P0-06c review I3; 05 §14 "annotation queries per grid render = 2"): the PAGE-level count. One render of the Shifts
/// page — the real page model's <c>OnGetAsync</c>, the mode configuration <c>Shifts.cshtml</c> builds first, and the grid
/// component with its annotation loader (<see cref="ShiftsPageKit"/>) — runs on ONE context that carries
/// <see cref="AnnotationQueryCounter"/>, on real SQLite. (<see cref="Services.Annotations.AnnotationQueryBudgetTests"/> pins
/// the service; this pins everything a page does around it.)
///
/// <para><b>The rule that is pinned.</b> Per render of the Shifts page with the switch on, for a caller who may view the
/// calendar:</para>
/// <list type="bullet">
/// <item><b>Annotation content = exactly 2 commands</b>: one on <c>CalendarFreeTexts</c>, one on <c>CalendarCellNotes</c>,
/// none on the two revision tables — in both views (By Shift, By Person), on the calendar level and on a tab, in the week,
/// two-week and month view, on a calendar without rows, and whatever number of rows or annotations exists.</item>
/// <item><b>The mode preference does NOT count as an annotation query</b> and has its own budget: exactly 1 command on
/// <c>UserCalendarModePreferences</c> (the stored mode of the mode selector, FND-06 / UI-01). It holds no annotation
/// content and is read by the selector, not by the grid.</item>
/// <item><b>Draft reads do NOT count either</b>, and a render outside Draft Mode sends none: 0 commands on
/// <c>DraftAnnotationChanges</c> and 0 on <c>DraftSessions</c>.</item>
/// <item>With the switch off, or for a calendar the caller may not view: 0 commands on all six tables.</item>
/// </list>
///
/// <para><b>The Draft budget (UI-06; its own numbers, never folded into the 2).</b> Since fix round 2 the kit runs the real
/// Draft path of a render — the real draft service of the page model, the real staging service inside the grid builder and
/// the real <c>DraftCommitClientHook.BuildAsync</c> — so the zeros above are measured on a path that could send those
/// commands, and the tests of the last region prove it by sending them. A render in Draft Mode (<c>?DraftMode=true</c>):</para>
/// <list type="bullet">
/// <item>switch on, no active draft of the caller: content 2, <c>DraftSessions</c> 1 (the page looks for its draft),
/// <c>DraftAnnotationChanges</c> 0;</item>
/// <item>switch on, the caller's own active draft: content still 2, <c>DraftSessions</c> 1 (FX-5 / R143: the page finds the
/// draft, and that ONE read is shared by the mode configuration, which re-checks that it is the caller's own active draft of
/// this calendar, and by the grid builder, which asks the staging service the same before it overlays; it was 3 before
/// FX-5), <c>DraftAnnotationChanges</c> 1 (the staged rows, one read whatever their number);</item>
/// <item>switch off, the caller's own active draft: content 0, preferences 0, <c>DraftSessions</c> 1 (FX-5: the page's read,
/// shared with the hook's session check; it was 2 before FX-5), <c>DraftAnnotationChanges</c> 1 (<c>HasStagedAsync</c>: one
/// EXISTS, with or without staged rows; the leftover-staged-notes warning stays).</item>
/// </list>
/// </summary>
public sealed class ShiftsPageAnnotationQueryCountTests : IAsyncLifetime
{
    private const string Preferences = "UserCalendarModePreferences";
    private const string Staged = "DraftAnnotationChanges";
    private const string Sessions = "DraftSessions";

    private DraftAnnotationTestKit _draft = null!;
    private H _h = null!;
    private W World => _h.World;

    public async Task InitializeAsync()
    {
        _draft = await DraftAnnotationTestKit.CreateAsync();
        _h = _draft.H;
    }

    public Task DisposeAsync()
    {
        _draft.Dispose();
        return Task.CompletedTask;
    }

    private static readonly CalendarRef All = CalendarRef.Shifts(W.Molecule1, W.Alhut);
    private static readonly CalendarRef Geo = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo);
    private static readonly CalendarRef Tacti = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabTacti);

    /// <summary>Annotations on every kind of anchor and on every level of the Alhut calendar, for <paramref name="days"/> days.</summary>
    private async Task SeedAnnotationsAsync(int days)
    {
        var slots = new[] { W.AlhutMorning, W.AlhutEvening, W.SharedTactical, W.HomeShared, W.AreaShared };
        var people = new[] { W.Alice, W.Bob, W.Mila, W.Noa };
        for (var d = 0; d < days; d++)
        {
            var date = W.D.AddDays(d);
            foreach (var level in new[] { All, Geo, Tacti })
            {
                await _h.SaveFreeTextAsync(H.Header(level, date), $"header {d}", 0, W.PMoleculeAdmin);
                await _h.CreateNoteAsync(H.Header(level, date), $"header note {d}", W.PEmployee);
                foreach (var slot in slots)
                {
                    await _h.SaveFreeTextAsync(H.Slot(level, slot, date), $"slot {slot} {d}", 0, W.PMoleculeAdmin);
                    await _h.CreateNoteAsync(H.Slot(level, slot, date), $"slot note {slot} {d}", W.PEmployee);
                }
                foreach (var person in people)
                {
                    await _h.SaveFreeTextAsync(H.Person(level, person, date), $"day {person} {d}", 0, W.PMoleculeAdmin);
                    await _h.CreateNoteAsync(H.Person(level, person, date), $"day note {person} {d}", W.PEmployee);
                }
            }
        }
        // History exists too: an edit leaves a revision row. A render must never read the revision tables.
        await _h.SaveFreeTextAsync(H.Slot(All, W.AlhutMorning), "slot edited", 1, W.PMoleculeAdmin);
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

    public static TheoryData<int?, string, string> Renders => new()
    {
        { null, "shift", "week" },
        { null, "shift", "2weeks" },
        { null, "shift", "month" },
        { W.TabGeo, "shift", "week" },
        { W.TabTacti, "shift", "2weeks" },
        { null, "user", "week" },
        { null, "user", "month" },
        { W.TabGeo, "user", "2weeks" },
    };

    [Theory]
    [MemberData(nameof(Renders))]
    public async Task OneRender_ReadsTheAnnotationTablesExactlyTwice(int? tab, string mode, string viewMode)
    {
        await SeedAnnotationsAsync(days: 3);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PMoleculeAdmin, interceptor: counter);

        var (model, config, drawn) = await page.RenderAsync(W.Molecule1, W.Alhut, tab, mode, viewMode);

        drawn.Should().BeTrue();
        model.Tab.Should().Be(tab);
        config!.ScopeKey.Should().Be(CalendarRef.Shifts(W.Molecule1, W.Alhut, tab).ScopeKey);
        model.CalendarData.Rows.Should().NotBeEmpty();
        model.CalendarData.Annotations!.Cells.Should().NotBeEmpty("the render really drew stored annotations");
        ShouldBeTheBudget(counter, $"one range read per table, whatever the view ({mode}, {viewMode}, tab {tab})");
    }

    [Fact]
    public async Task TheCount_DoesNotGrowWithTheData()
    {
        async Task<(int Content, int Cells, int Total)> RenderAsync()
        {
            var counter = new AnnotationQueryCounter();
            using var page = new ShiftsPageKit(World, W.PMoleculeAdmin, interceptor: counter);
            var (model, _, _) = await page.RenderAsync(W.Molecule1, W.Alhut, viewMode: "2weeks");
            ShouldBeTheBudget(counter, "the budget is a constant");
            return (counter.AnnotationContentCommands.Count, model.CalendarData.Annotations!.Cells.Count, counter.Commands.Count);
        }

        var empty = await RenderAsync();
        await SeedAnnotationsAsync(days: 14);
        var dense = await RenderAsync();

        empty.Cells.Should().Be(0);
        dense.Cells.Should().BeGreaterThan(80, "14 days of headers and five slot rows are drawn");
        dense.Content.Should().Be(empty.Content).And.Be(2);
        dense.Total.Should().Be(empty.Total, "annotations add no command of any kind to the render: the whole page sends the same number");
    }

    [Fact]
    public async Task AnEmployee_AReader_CostsTheSameTwo()
    {
        await SeedAnnotationsAsync(days: 2);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PEmployee, interceptor: counter);

        var (model, _, _) = await page.RenderAsync(W.Molecule1, W.Alhut);

        model.CanEdit.Should().BeFalse();
        model.CalendarData.Annotations!.Cells.Should().NotBeEmpty();
        ShouldBeTheBudget(counter, "a reader's render is the same two reads");
    }

    [Fact]
    public async Task ATechCalendar_CostsTheSameTwo()
    {
        await _h.SaveFreeTextAsync(H.Slot(CalendarRef.Shifts(W.Molecule6Tech, null), W.TechA), "tech", 0, W.PTechAdmin);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PTechAdmin, interceptor: counter);

        var (model, config, _) = await page.RenderAsync(W.Molecule6Tech, null);

        config!.ScopeKey.Should().Be(CalendarRef.Shifts(W.Molecule6Tech, null).ScopeKey);
        model.CalendarData.Annotations!.Cell(AnnotationAnchorKind.ShiftSlot, W.D, W.TechA)!.Preview.Should().Be("tech");
        ShouldBeTheBudget(counter, "a Tech calendar is one calendar level like any other");
    }

    [Fact]
    public async Task ARowlessCalendar_CostsTheSameTwo()
    {
        await World.Db.ShiftTypes.Where(st => st.Id == W.P2Shift).ExecuteDeleteAsync();
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PP2Manager, interceptor: counter);

        var (model, _, drawn) = await page.RenderAsync(W.Molecule4, W.P2Job);

        model.CalendarData.Rows.Should().BeEmpty();
        drawn.Should().BeTrue();
        ShouldBeTheBudget(counter, "the header grid of a row-less calendar is one render like any other");
    }

    [Fact]
    public async Task WithTheSwitchOff_TheRenderSendsNoAnnotationCommandAtAll()
    {
        await SeedAnnotationsAsync(days: 1);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PMoleculeAdmin, switchOn: false, interceptor: counter);

        var (model, config, drawn) = await page.RenderAsync(W.Molecule1, W.Alhut);

        drawn.Should().BeTrue();
        config.Should().BeNull();
        model.CalendarData.Annotations.Should().BeNull();
        counter.Commands.Should().NotBeEmpty("the counter saw the page's own queries");
        counter.AnnotationContentCommands.Should().BeEmpty();
        counter.CountFor(Preferences).Should().Be(0);
        counter.CountFor(Staged).Should().Be(0);
        counter.CountFor(Sessions).Should().Be(0);
        page.Hook.Should().BeSameAs(DraftCommitClientHook.None, "the hook ran and wrote nothing");
    }

    [Fact]
    public async Task TheCounter_SeesAnExtraRead_SoTwoIsNotVacuous()
    {
        await SeedAnnotationsAsync(days: 1);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PMoleculeAdmin, interceptor: counter);
        await page.RenderAsync(W.Molecule1, W.Alhut);

        // What a per-cell (N+1) read would look like on the request's context.
        _ = await page.Db.CalendarFreeTexts.AsNoTracking().Where(f => f.Date == W.D).ToListAsync();

        counter.AnnotationContentCommands.Should().HaveCount(3);
    }

    // ---- UI-06: the Draft path of a render (real draft service, real staging service, real hook) -------------------------

    private static readonly CellAnchor StagedSlot = H.Slot(All, W.AlhutMorning);

    /// <summary>The caller's active draft of the Alhut calendar for the rendered week, with <paramref name="staged"/>
    /// staged changes (a Free Text on a slot, then note adds).</summary>
    private async Task<int> DraftOfAsync(int owner, int staged)
    {
        var session = await _draft.AddSessionAsync(owner);
        if (staged > 0)
            await _draft.StageFreeTextAsync(session, StagedSlot, "staged text", owner);
        for (var i = 1; i < staged; i++)
            await _draft.StageNoteAddAsync(session, H.Header(All, W.D.AddDays(i % 7)), $"staged note {i}", owner);
        return session;
    }

    [Fact]
    public async Task WithoutDraftMode_AnActiveDraftWithStagedRows_IsNotRead()
    {
        await SeedAnnotationsAsync(days: 1);
        await DraftOfAsync(W.PMoleculeAdmin, staged: 3);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PMoleculeAdmin, interceptor: counter);

        var (model, config, _) = await page.RenderAsync(W.Molecule1, W.Alhut);

        model.ActiveDraftId.Should().BeNull();
        config!.DraftSessionId.Should().BeNull();
        model.CalendarData.Annotations!.Cell(AnnotationAnchorKind.ShiftSlot, W.D, W.AlhutMorning)!.Staged.Should().BeNull();
        page.Hook.Should().BeSameAs(DraftCommitClientHook.None);
        ShouldBeTheBudget(counter, "the live page of a user who has a draft elsewhere is the plain render: 2 + 0");
    }

    [Fact]
    public async Task InDraftMode_WithoutAnActiveDraft_OnlyThePageLooksForOne()
    {
        await SeedAnnotationsAsync(days: 1);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PMoleculeAdmin, interceptor: counter);

        var (model, config, _) = await page.RenderAsync(W.Molecule1, W.Alhut, draftMode: true);

        model.ActiveDraftId.Should().BeNull();
        config!.DraftSessionId.Should().BeNull();
        page.Hook.Should().BeSameAs(DraftCommitClientHook.None);
        counter.AnnotationContentCommands.Should().HaveCount(2);
        counter.CountFor(Preferences).Should().Be(1);
        counter.CountFor(Sessions).Should().Be(1, "the page model looks for the caller's draft of this week");
        counter.CountFor(Staged).Should().Be(0, "no active draft: nothing staged is read");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public async Task InTheCallersOwnDraft_TheStagedRowsAreOneRead_OnTopOfTheTwo(int staged)
    {
        await SeedAnnotationsAsync(days: 1);
        var session = await DraftOfAsync(W.PMoleculeAdmin, staged);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PMoleculeAdmin, interceptor: counter);

        var (model, config, _) = await page.RenderAsync(W.Molecule1, W.Alhut, draftMode: true);

        model.ActiveDraftId.Should().Be(session);
        config!.DraftSessionId.Should().Be(session);
        model.CalendarData.Annotations!.Cell(AnnotationAnchorKind.ShiftSlot, W.D, W.AlhutMorning)!.Staged!.Text
            .Should().Be("staged text", "the real staging service fed the grid: the path under count is the real one");
        page.Hook!.Commit.Should().NotBeNull("switch on, in a draft: the commit goes through CalendarDraftCommit");
        page.Hook.NotPublishedCheck.Should().BeNull();

        counter.CountFor("CalendarFreeTexts").Should().Be(1);
        counter.CountFor("CalendarCellNotes").Should().Be(1);
        counter.AnnotationContentCommands.Should().HaveCount(2, "the overlay does not repeat the range read");
        counter.CountFor(Preferences).Should().Be(1);
        // The Draft budget, on its own (FX-5 / R143): ONE session read per request, the page model's (it found the draft), shared
        // by the mode configuration and by the grid builder → staging, plus ONE read of the staged rows, whatever their number.
        // The hook reads nothing with the switch on. (Before FX-5: 3 session reads.)
        counter.CountFor(Sessions).Should().Be(1, "the mode configuration and the grid builder use the draft the page already read");
        counter.CountFor(Staged).Should().Be(1);
    }

    [Fact]
    public async Task InSomeoneElsesDraftWeek_NothingStagedIsRead()
    {
        await DraftOfAsync(W.PMoleculeAdmin, staged: 2);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PEmployee, interceptor: counter);

        var (model, config, _) = await page.RenderAsync(W.Molecule1, W.Alhut, draftMode: true);

        model.ActiveDraftId.Should().BeNull("a draft is its owner's alone");
        config!.DraftSessionId.Should().BeNull();
        counter.AnnotationContentCommands.Should().HaveCount(2);
        counter.CountFor(Sessions).Should().Be(1);
        counter.CountFor(Staged).Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public async Task SwitchOff_InTheCallersOwnDraft_TheHookAsksOnceWhetherAnythingIsStaged(int staged)
    {
        await SeedAnnotationsAsync(days: 1);
        var session = await DraftOfAsync(W.PMoleculeAdmin, staged);   // staged while the switch was on
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PMoleculeAdmin, switchOn: false, interceptor: counter);

        var (model, config, _) = await page.RenderAsync(W.Molecule1, W.Alhut, draftMode: true);

        model.ActiveDraftId.Should().Be(session);
        config.Should().BeNull();
        model.CalendarData.Annotations.Should().BeNull();
        if (staged == 0)
            page.Hook.Should().BeSameAs(DraftCommitClientHook.None, "nothing staged: nothing is written into the page");
        else
        {
            page.Hook!.Commit.Should().BeNull();
            page.Hook.NotPublishedCheck.Should().NotBeNull("staged rows are left over: the report gains its one line");
            page.Hook.NotPublishedLine.Should().NotBeNull();
        }

        counter.AnnotationContentCommands.Should().BeEmpty("with the switch off no annotation content is ever read");
        counter.CountFor(Preferences).Should().Be(0);
        // The switch-off Draft budget (FX-5 / R143): the page model's draft lookup, shared with the hook's session check (before
        // FX-5 the hook read it again: 2), and ONE existence check on the staged rows (HasStagedAsync: EXISTS, no row loaded),
        // with or without staged rows.
        counter.CountFor(Sessions).Should().Be(1, "the hook's session check uses the draft the page already read");
        counter.CountFor(Staged).Should().Be(1);
        counter.Commands.Single(sql => sql.Contains("\"DraftAnnotationChanges\"", StringComparison.Ordinal))
            .Should().Contain("EXISTS", "it is an existence check, not a load");
    }
}
