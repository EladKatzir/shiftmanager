using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Models;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.Services.Annotations;
using ShiftManager.ViewComponents;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.UnitTests.Services.Annotations.AnnotationAuthorizationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// UI-06: the drafter's overlay on the GRID (the full render) and on <c>GET CellFragment</c>. Real SQLite, the real
/// resolver / authorizer / staging service.
/// <list type="bullet">
/// <item>The grid of the draft's OWNER shows the staged Free Text with the draft marker; nobody else's grid does, whatever
/// session id their configuration names (the builder asks the staging gate again — owner and active).</item>
/// <item>A live change under a staged value keeps the staged text and flags "changed live" (the staged base version is no
/// longer the live version) — on the grid and on the fragment a live patch fetches.</item>
/// <item>A staged note change marks its cell as draft; the live note count is not changed by it.</item>
/// </list>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class DraftGridOverlayTests : IAsyncLifetime
{
    private static readonly DateOnly D = W.D;

    private readonly RazorPartialRenderer _host;
    private IServiceScope _scope = null!;
    private ICellAnnotationHtmlRenderer _fragmentRenderer = null!;
    private DraftAnnotationTestKit _kit = null!;

    public DraftGridOverlayTests(RazorPartialRenderer host)
    {
        _host = host;
        CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;
    }

    public async Task InitializeAsync()
    {
        _scope = _host.Services.CreateScope();
        _fragmentRenderer = _scope.ServiceProvider.GetRequiredService<ICellAnnotationHtmlRenderer>();
        _kit = await DraftAnnotationTestKit.CreateAsync();
    }

    public Task DisposeAsync()
    {
        _kit.Dispose();
        _scope.Dispose();
        return Task.CompletedTask;
    }

    private static CellAnchor Slot(CalendarRef? calendar = null) => H.Slot(calendar ?? H.ShiftsM1, W.AlhutMorning);

    private static string RowId => string.Create(CultureInfo.InvariantCulture, $"shift-{W.AlhutMorning}");

    private async Task<CalendarAnnotationGrid> BuildGridAsync(int userId, int? draftSessionId, CalendarRef? calendar = null)
    {
        using var caller = _kit.World.As(userId);
        var config = AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, (calendar ?? H.ShiftsM1).TabId)!;
        config.Enabled = true;
        config.DraftSessionId = draftSessionId;
        var builder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(caller.Db, new W.FixedTime(D)), new W.FixedTime(D), _kit.Staging(caller));
        var grid = await builder.BuildAsync(config, userId, D, D.AddDays(6), new[] { RowId });
        grid.Should().NotBeNull();
        return grid!;
    }

    private Task<IActionResult> FragmentAsync(int userId, CellAnchor anchor, int draftSessionId)
    {
        CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;
        return _kit.H.GetAsync(userId,
            H.CellQuery(anchor) + string.Create(CultureInfo.InvariantCulture, $"&draftSessionId={draftSessionId}"),
            s => new CellFragmentModel(s, _fragmentRenderer, DraftAnnotationTestKit.Staging(s)), p => p.OnGetAsync());
    }

    // ---- who sees the staged value -------------------------------------------------------------------------------------

    [Fact]
    public async Task TheDraftersGrid_ShowsTheStagedFreeText_OnALiveCell_AndOnAnEmptyOne()
    {
        var withLive = Slot();
        var empty = H.Slot(H.ShiftsM1, W.AlhutMorning) with { Date = D.AddDays(1) };
        await _kit.H.SaveFreeTextAsync(withLive, "live text", 0, W.PMoleculeAdmin);
        var session = await _kit.AddSessionAsync(W.PMoleculeAdmin);
        var change = await _kit.StageFreeTextAsync(session, withLive, "staged text", W.PMoleculeAdmin);
        await _kit.StageFreeTextAsync(session, empty, "staged on empty", W.PMoleculeAdmin);

        var grid = await BuildGridAsync(W.PMoleculeAdmin, session);

        var cell = grid.Cell(withLive.Kind, withLive.Date, withLive.TargetId);
        cell.Should().NotBeNull();
        cell!.Staged.Should().NotBeNull();
        cell.Staged!.Text.Should().Be("staged text");
        cell.Staged.ChangeId.Should().Be(change);
        cell.Staged.LiveChanged.Should().BeFalse("the live version is still the staged base version");
        cell.Preview.Should().Be("live text", "the live value stays in the view; the partial draws the staged one");
        cell.Version.Should().Be(1);

        var blank = grid.Cell(empty.Kind, empty.Date, empty.TargetId);
        blank.Should().NotBeNull("a staged value on an empty cell still has a layer to draw");
        blank!.Staged!.Text.Should().Be("staged on empty");
        blank.Version.Should().Be(0);
    }

    [Fact]
    public async Task WithoutASession_AndForAnyoneButTheOwner_NothingStagedIsDrawn()
    {
        var slot = Slot();
        var session = await _kit.AddSessionAsync(W.PMoleculeAdmin);
        await _kit.StageFreeTextAsync(session, slot, "only mine", W.PMoleculeAdmin);

        var live = await BuildGridAsync(W.PMoleculeAdmin, draftSessionId: null);
        live.Cell(slot.Kind, slot.Date, slot.TargetId).Should().BeNull("off draft the owner sees the live calendar");

        // Another viewer of the same calendar, even with a configuration that names the owner's session.
        var other = await BuildGridAsync(W.PLead, session);
        other.Cell(slot.Kind, slot.Date, slot.TargetId).Should().BeNull("a staged value is its owner's alone");

        var unknown = await BuildGridAsync(W.PMoleculeAdmin, 987654);
        unknown.Cell(slot.Kind, slot.Date, slot.TargetId).Should().BeNull();
    }

    [Fact]
    public async Task AnInactiveSession_DrawsNothingStaged()
    {
        var slot = Slot();
        var session = await _kit.AddSessionAsync(W.PMoleculeAdmin);
        await _kit.StageFreeTextAsync(session, slot, "left behind", W.PMoleculeAdmin);
        var row = await _kit.World.Db.DraftSessions.FindAsync(session);
        row!.Status = DraftSessionStatus.Discarded;
        await _kit.World.Db.SaveChangesAsync();
        _kit.World.Db.ChangeTracker.Clear();

        var grid = await BuildGridAsync(W.PMoleculeAdmin, session);

        grid.Cell(slot.Kind, slot.Date, slot.TargetId).Should().BeNull();
    }

    [Fact]
    public async Task AValueStagedOnATab_IsNotDrawnOnTheCalendarLevel()
    {
        var onTab = Slot(DraftAnnotationTestKit.GeoTab);
        var session = await _kit.AddSessionAsync(W.PMoleculeAdmin);
        await _kit.StageFreeTextAsync(session, onTab, "tab text", W.PMoleculeAdmin);

        var all = await BuildGridAsync(W.PMoleculeAdmin, session);
        var tab = await BuildGridAsync(W.PMoleculeAdmin, session, DraftAnnotationTestKit.GeoTab);

        all.Cell(onTab.Kind, onTab.Date, onTab.TargetId)?.Staged.Should().BeNull("the staged change belongs to the tab's level");
        tab.Cell(onTab.Kind, onTab.Date, onTab.TargetId)!.Staged!.Text.Should().Be("tab text");
    }

    // ---- "changed live" -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ALiveChangeUnderAStagedValue_KeepsTheStagedText_AndFlagsChangedLive_OnTheGridAndTheFragment()
    {
        var slot = Slot();
        await _kit.H.SaveFreeTextAsync(slot, "v1", 0, W.PMoleculeAdmin);
        var session = await _kit.AddSessionAsync(W.PMoleculeAdmin);
        await _kit.StageFreeTextAsync(session, slot, "my draft", W.PMoleculeAdmin);

        var before = H.JsonOf(await FragmentAsync(W.PMoleculeAdmin, slot, session)).GetProperty("html").GetString()!;
        before.Should().Contain("cal-annot__draft").And.NotContain("cal-annot__draft--live-changed");

        await _kit.LiveEditFreeTextAsync(slot, "someone else's v2", W.PLead);

        var grid = await BuildGridAsync(W.PMoleculeAdmin, session);
        var cell = grid.Cell(slot.Kind, slot.Date, slot.TargetId)!;
        cell.Staged!.Text.Should().Be("my draft");
        cell.Staged.LiveChanged.Should().BeTrue();
        cell.Version.Should().Be(2, "the layer still orders by the live version");

        var fragment = H.JsonOf(await FragmentAsync(W.PMoleculeAdmin, slot, session));
        fragment.GetProperty("version").GetInt32().Should().Be(2);
        var html = fragment.GetProperty("html").GetString()!;
        html.Should().Contain("my draft").And.NotContain("someone else");
        html.Should().Contain("cal-annot__draft cal-annot__draft--live-changed");
    }

    // ---- staged notes --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AStagedNote_MarksItsCellAsDraft_WithoutCountingAsALiveNote()
    {
        var slot = Slot();
        var session = await _kit.AddSessionAsync(W.PMoleculeAdmin);
        await _kit.StageNoteAddAsync(session, slot, "a staged note", W.PMoleculeAdmin);

        var grid = await BuildGridAsync(W.PMoleculeAdmin, session);

        var cell = grid.Cell(slot.Kind, slot.Date, slot.TargetId);
        cell.Should().NotBeNull();
        cell!.StagedNoteChanges.Should().Be(1);
        cell.NoteCount.Should().Be(0);
        cell.Staged.Should().BeNull();
        cell.HasOwnContent.Should().BeFalse("chip indicators follow the live calendar");

        var html = H.JsonOf(await FragmentAsync(W.PMoleculeAdmin, slot, session)).GetProperty("html").GetString()!;
        html.Should().Contain("cal-annot--draft").And.Contain("cal-annot__draft");
        html.Should().NotContain("a staged note", "the grid never shows note text");

        (await BuildGridAsync(W.PLead, session)).Cell(slot.Kind, slot.Date, slot.TargetId).Should().BeNull();
    }
}
