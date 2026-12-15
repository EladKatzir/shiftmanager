using FluentAssertions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-04 (same class as O6, always on): On-Call "Just mine" with an open Draft. The page filtered the LIVE duties to the viewer
/// and only then laid the Draft overlay on top; the overlay replaces every touched cell with its staged set (the live people
/// of that cell and whoever was staged next to them), so everybody the viewer had staged or shared a cell with came back.
/// The filter now runs after the overlay: Just mine is the viewer's duties, live or staged.
///
/// The page runs for real (<see cref="OnCallPageKit"/>: real page model and on-duty service over real SQLite) with the REAL
/// <see cref="DraftDutyService"/> holding the viewer's Draft. Area 1, the week of <see cref="W.D"/>.
/// </summary>
public sealed class OnCallJustMineDraftOverlayTests : IDisposable
{
    private const int Viewer = W.PEmployee;
    private const int Hakam = (int)OnDutyType.Hakam;
    private const int Lead = (int)OnDutyType.Lead;
    private static readonly DateOnly D = W.D;

    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    /// <summary>Live: Bob holds Hakam on day 1 and the viewer holds Lead on day 2.</summary>
    private async Task SeedAsync()
    {
        await _world.SeedPersonasAsync();
        _world.Db.OnDuties.AddRange(
            new OnDuty { UserId = W.Bob, Type = OnDutyType.Hakam, Date = D, CreatedBy = W.Owner },
            new OnDuty { UserId = Viewer, Type = OnDutyType.Lead, Date = D.AddDays(1), CreatedBy = W.Owner });
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
    }

    // The draft owner may manage everyone here: this class is about the render, not about who may stage (DraftDutyScopeTests).
    private static IOnDutyService OwnerManagesEveryone()
    {
        var onDuty = new Mock<IOnDutyService>();
        onDuty.Setup(o => o.CanManageDutyForUserAsync(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(true);
        return onDuty.Object;
    }

    /// <summary>The viewer's open Draft: themselves staged into Hakam on day 1 (next to the live Bob), Alice into the empty Lead
    /// cell on day 1 and Carol into Hakam on day 3.</summary>
    private async Task<(DraftDutyService Service, int SessionId)> StageAsync(OnCallPageKit page)
    {
        var service = new DraftDutyService(page.Db, OwnerManagesEveryone());
        var lifecycle = new DraftLifecycle(page.Db, new IDraftReconciler[] { service });
        var session = await lifecycle.EnterAsync(Viewer,
            new DraftScope(DraftSurface.OnCall, MoleculeId: null, JobTypeId: null, AreaId: W.Area1, WeekStart: D, WeekEnd: D.AddDays(6)));
        await service.StageDutyAssignAsync(session.Id, Hakam, D, Viewer);
        await service.StageDutyAssignAsync(session.Id, Lead, D, W.Alice);
        await service.StageDutyAssignAsync(session.Id, Hakam, D.AddDays(2), W.Carol);
        page.Db.ChangeTracker.Clear();
        return (service, session.Id);
    }

    private static async Task<OnCallModel> RunAsync(OnCallModel model)
    {
        var result = await model.OnGetAsync();
        result.Should().BeOfType<PageResult>("the On-Call page renders");
        return model;
    }

    /// <summary>Every chip of the grid with the row and day it sits on.</summary>
    private static List<(string Row, DateOnly Date, int? UserId)> Chips(OnCallModel model) =>
        model.CalendarData.Rows
            .SelectMany(r => r.Cells.Select(kv => (Row: r.Id, Date: kv.Key, Cell: kv.Value)))
            .SelectMany(x => x.Cell.Assignments.Select(a => (x.Row, x.Date, a.UserId)))
            .ToList();

    [Fact]
    public async Task JustMine_WithOpenDraft_ShowsOnlyViewersStagedDuties()
    {
        await SeedAsync();
        using var page = new OnCallPageKit(_world, Viewer);
        var (service, sessionId) = await StageAsync(page);

        var model = await RunAsync(page.Model(W.Area1, draftMode: true, justMine: true, draftDutyService: service));

        model.ActiveDraftId.Should().Be(sessionId, "the page rendered over the viewer's open Draft");
        Chips(model).Should().BeEquivalentTo(new[]
            {
                (Row: "dutytype-0", Date: D, UserId: (int?)Viewer),               // staged, next to the live Bob
                (Row: "dutytype-1", Date: D.AddDays(1), UserId: (int?)Viewer)     // live, in a cell the Draft did not touch
            },
            "only the viewer's duties: Bob (live), Alice and Carol (staged) are not Just mine");
    }

    [Fact]
    public async Task JustMine_WithOpenDraft_OffShowsEveryone_AsBefore()
    {
        await SeedAsync();
        using var page = new OnCallPageKit(_world, Viewer);
        var (service, _) = await StageAsync(page);

        var model = await RunAsync(page.Model(W.Area1, draftMode: true, justMine: false, draftDutyService: service));

        Chips(model).Select(c => c.UserId).Should().BeEquivalentTo(new int?[] { W.Bob, Viewer, W.Alice, W.Carol, Viewer },
            "without the filter: the staged cell holds the live Bob and the staged viewer, plus the other staged cells and the live Lead");
    }

    [Fact]
    public async Task JustMine_WithoutDraft_ShowsOnlyViewersLiveDuties()
    {
        await SeedAsync();
        using var page = new OnCallPageKit(_world, Viewer);

        var model = await RunAsync(page.Model(W.Area1, justMine: true));

        Chips(model).Should().BeEquivalentTo(new[] { (Row: "dutytype-1", Date: D.AddDays(1), UserId: (int?)Viewer) },
            "the live path is unchanged: the viewer's duties only");
    }
}
