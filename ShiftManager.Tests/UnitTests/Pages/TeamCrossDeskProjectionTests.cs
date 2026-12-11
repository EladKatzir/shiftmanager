using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// EVT-03 (AC 11, NT-58, DEF-TEAMX): /Calendar/Team for a desk the viewer is AUTHORIZED to open shows the approved
/// time off and chores of that desk's people, whichever desk the viewer is currently sitting on; a viewer who cannot
/// open that desk's Team is refused (403) and nothing is read or built for it.
///
/// <para>The page, the real <see cref="GrantService"/> / <see cref="HierarchyService"/>, the real
/// <see cref="OverviewCalendarBuilder"/> and the real <see cref="JobTypeService"/> all run over one request context
/// carrying the tenant query filters of the viewer's ACTIVE desk (<see cref="CalendarAnnotationWorld.As"/>), exactly
/// as in production — so the cross-desk rows reach the grid only if the builder re-scopes its loads to the row users.
/// The Team page's authorization (picker boundary = <c>GetShiftVisibleCompanyIdsAsync</c>, crafted out-of-scope
/// <c>SelectedCompanyId</c> → <c>Forbid</c>, stale saved view → own desk) is unchanged by EVT-03; these tests pin it
/// end to end for the new data.</para>
///
/// <para>Actors (fixture): <c>Lead</c> holds ViewAllShifts at Molecule 1 (Desk1 and Desk2), home Desk1, switched to
/// Desk2 here; <c>M2ShiftViewer</c> holds ViewShifts at Molecule 2 (Desk3), home Desk1; <c>Employee</c>, <c>P2User</c>
/// and <c>AreaViewer</c> hold no shift-view grant. Subjects: Alice (Desk1, Alhut), Bob (Desk2, Alhut), Dan (Desk3, Molecule 2,
/// Alhut).</para>
/// </summary>
public sealed class TeamCrossDeskProjectionTests : IDisposable
{
    private static readonly DateOnly Start = W.D;

    private readonly CalendarAnnotationWorld _world = W.Create();
    private readonly List<W.Caller> _callers = new();

    public void Dispose()
    {
        foreach (var caller in _callers) caller.Dispose();
        _world.Dispose();
    }

    // ---- authorized cross-desk view: leave and chores arrive (switch ON) ------------------------------------------

    [Fact]
    public async Task SwitchOn_ADirectorOfDesk2_OnTeamOfDesk1_SeesApprovedLeaveDayAtLabelAndChores()
    {
        SeedAlicesWeek();

        var (result, model) = await OpenTeamAsync(W.Lead, switchedDesk: W.Desk2, openDesk: W.Desk1, switchOn: true);

        result.Should().BeOfType<PageResult>();
        model.SelectedCompanyId.Should().Be(W.Desk1);
        OverlayOf(model, W.Alice, Start.AddDays(1)).HasVacation.Should().BeTrue();
        OverlayOf(model, W.Alice, Start.AddDays(2)).HasVacation.Should().BeTrue();
        OverlayOf(model, W.Alice, Start.AddDays(4)).DayAtLabel.Should().Be("Beach");
        Cell(model, W.Alice, Start.AddDays(1)).Assignments.Should().ContainSingle(a => a.Role == "chore" && a.Name == "Guard");
    }

    [Fact]
    public async Task SwitchOn_APendingOrPendingSecondApprovalRequest_IsInvisibleOnTheCrossDeskTeam()
    {
        SeedAlicesWeek();

        var (_, model) = await OpenTeamAsync(W.Lead, W.Desk2, W.Desk1, switchOn: true);

        // Day 3 holds Alice's Pending request, day 5 her PendingSecondApproval one (SeedAlicesWeek).
        Cell(model, W.Alice, Start.AddDays(3)).Overlay.Should().BeNull();
        Cell(model, W.Alice, Start.AddDays(5)).Overlay.Should().BeNull();
        model.CalendarData.Rows.Sum(r => r.Cells.Values.Count(c => c.Overlay != null)).Should().Be(3,
            "only the approved Vacation (2 days) and the approved Day-at (1 day) of the seeded week render");
    }

    [Fact]
    public async Task SwitchOn_TheOtherMoleculesSubject_IsShownToItsAuthorizedViewer_AndHerPendingRequestIsNot()
    {
        // AC 11 other-molecule clause at the Team page: Dan is a Molecule-2 (Desk3) person; the viewer sits on Desk1
        // and holds ViewShifts at Molecule 2.
        AddLeave(W.Dan, W.Desk3, Start.AddDays(1), Start.AddDays(2));
        AddLeave(W.Dan, W.Desk3, Start.AddDays(3), Start.AddDays(3), status: RequestStatus.Pending);
        AddLeave(W.Dan, W.Desk3, Start.AddDays(4), Start.AddDays(4), status: RequestStatus.PendingSecondApproval);

        var (result, model) = await OpenTeamAsync(W.M2ShiftViewer, switchedDesk: null, openDesk: W.Desk3, switchOn: true);

        result.Should().BeOfType<PageResult>();
        model.CalendarData.Rows.Select(r => r.Id).Should().Contain($"user-{W.Dan}");
        OverlayOf(model, W.Dan, Start.AddDays(1)).HasVacation.Should().BeTrue();
        OverlayOf(model, W.Dan, Start.AddDays(2)).HasVacation.Should().BeTrue();
        Cell(model, W.Dan, Start.AddDays(3)).Overlay.Should().BeNull();
        Cell(model, W.Dan, Start.AddDays(4)).Overlay.Should().BeNull();
    }

    [Fact]
    public async Task SwitchOff_TheCrossDeskTeam_IsExactlyTodaysResult_NoLeaveAndNoChores()
    {
        SeedAlicesWeek();

        var (result, model) = await OpenTeamAsync(W.Lead, W.Desk2, W.Desk1, switchOn: false);

        result.Should().BeOfType<PageResult>();
        model.CalendarData.Rows.Select(r => r.Id).Should().Contain($"user-{W.Alice}");
        model.CalendarData.Rows.SelectMany(r => r.Cells.Values).Should().OnlyContain(
            c => c.Overlay == null && c.Assignments.Count == 0,
            "with the switch off the viewer's tenant filter still drops the other desk's rows (DEF-TEAMX, as before)");
    }

    // ---- a viewer who cannot open that desk's Team gets nothing (NT-58) -------------------------------------------

    [Theory]
    [InlineData(W.Employee, null, W.Desk2, true)]      // no shift-view grant at all, asks for a sibling desk
    [InlineData(W.Employee, null, W.Desk2, false)]
    [InlineData(W.P2User, null, W.Desk1, true)]        // another Project
    [InlineData(W.AreaViewer, null, W.Desk2, true)]    // ViewAllAreas is not a shift-view grant
    [InlineData(W.Lead, W.Desk2, W.Desk3, true)]       // ViewAllShifts at Molecule 1 does not reach Molecule 2
    [InlineData(W.Lead, W.Desk2, W.Desk3, false)]
    [InlineData(W.M2ShiftViewer, null, W.Desk2, true)] // ViewShifts at Molecule 2 does not reach Molecule 1
    public async Task AViewerWhoCannotOpenTheDesksTeam_IsRefused_AndNothingIsReadOrBuilt(
        int viewer, int? switchedDesk, int requestedDesk, bool switchOn)
    {
        // Data exists on every desk, so any leak would show up as a row or a badge.
        AddLeave(W.Alice, W.Desk1, Start.AddDays(1), Start.AddDays(1));
        AddLeave(W.Bob, W.Desk2, Start.AddDays(1), Start.AddDays(1));
        AddLeave(W.Dan, W.Desk3, Start.AddDays(1), Start.AddDays(1));
        AddLeave(W.Pat, W.Desk4, Start.AddDays(1), Start.AddDays(1));
        var builder = new Mock<IOverviewCalendarBuilder>(MockBehavior.Strict);

        var (result, model) = await OpenTeamAsync(viewer, switchedDesk, requestedDesk, switchOn, builder.Object);

        result.Should().BeOfType<ForbidResult>("the desk is outside the viewer's shift-view scope (page-level 403)");
        model.Users.Should().BeEmpty("no row user of the refused desk is loaded");
        model.CalendarData.Rows.Should().BeEmpty("no calendar is built for the refused desk");
        builder.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AStaleSavedViewOfADeskTheViewerCanNoLongerOpen_FallsBackToTheOwnDesk_WithNoDataOfTheOtherDesk()
    {
        AddLeave(W.Dan, W.Desk3, Start.AddDays(1), Start.AddDays(1));   // the desk the saved view points at
        AddLeave(W.Bob, W.Desk2, Start.AddDays(2), Start.AddDays(2));   // the viewer's own (switched-to) desk
        // The viewer (switched to Desk2) saved a view of Desk3 while a grant of Molecule 2 still existed; it is gone.
        var staleView = new DeskTeamView
        {
            OwnerId = W.Lead,
            CompanyId = W.Desk2,
            TargetCompanyId = W.Desk3,
            JobTypeId = W.Alhut,
            Name = "Desk 3 Alhut",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _world.Db.DeskTeamViews.Add(staleView);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();

        var (result, model) = await OpenTeamAsync(W.Lead, W.Desk2, openDesk: null, switchOn: true, viewId: staleView.Id);

        result.Should().BeOfType<PageResult>();
        model.RequestedViewInaccessible.Should().BeTrue();
        model.SelectedCompanyId.Should().Be(W.Desk2);
        model.CalendarData.Rows.Select(r => r.Id).Should().NotContain($"user-{W.Dan}");
        OverlayOf(model, W.Bob, Start.AddDays(2)).HasVacation.Should().BeTrue("the viewer's own desk still renders its leave");
        model.CalendarData.Rows.SelectMany(r => r.Cells.Values).Count(c => c.Overlay != null).Should().Be(1);
    }

    // ---- fixture helpers ------------------------------------------------------------------------------------------

    /// <summary>Alice's week: an approved 2-day Vacation (days 1-2), a Pending request (day 3), an approved Day-at
    /// "Beach" (day 4), a PendingSecondApproval request (day 5) and a chore on day 1 — all stamped on her own desk.</summary>
    private void SeedAlicesWeek()
    {
        AddLeave(W.Alice, W.Desk1, Start.AddDays(1), Start.AddDays(2));
        AddLeave(W.Alice, W.Desk1, Start.AddDays(3), Start.AddDays(3), status: RequestStatus.Pending);
        AddLeave(W.Alice, W.Desk1, Start.AddDays(4), Start.AddDays(4), type: TimeOffType.DayAt, label: "Beach");
        AddLeave(W.Alice, W.Desk1, Start.AddDays(5), Start.AddDays(5), status: RequestStatus.PendingSecondApproval);
        AddChore(W.Alice, W.Desk1, Start.AddDays(1), "Guard");
    }

    /// <summary>Opens Team the way the browser does: a request by <paramref name="viewer"/> (switched to
    /// <paramref name="switchedDesk"/> when given) for <paramref name="openDesk"/> × Alhut, over the real services.</summary>
    private async Task<(IActionResult Result, TeamModel Model)> OpenTeamAsync(
        int viewer, int? switchedDesk, int? openDesk, bool switchOn, IOverviewCalendarBuilder? builder = null,
        int? viewId = null)
    {
        var caller = _world.As(viewer, switchedDesk);
        _callers.Add(caller);

        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));

        var model = new TeamModel(
            caller.Db,
            caller.Grants,
            W.JobTypes(caller.Db),
            caller.Tenant,
            builder ?? OverviewBuilderFactory.Create(caller.Db, switchOn),
            new DeskTeamViewService(caller.Db, caller.Tenant, new HttpContextAccessor { HttpContext = caller.Http }),
            localizer.Object,
            NullLogger<TeamModel>.Instance)
        {
            PageContext = new PageContext { HttpContext = caller.Http },
            SelectedCompanyId = openDesk,
            SelectedJobTypeId = W.Alhut,
            Start = Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ViewMode = "week",
            ViewId = viewId
        };

        var result = await model.OnGetAsync();
        return (result, model);
    }

    private static ExcelCalendarCell Cell(TeamModel model, int userId, DateOnly date) =>
        model.CalendarData.Rows.Single(r => r.Id == string.Create(CultureInfo.InvariantCulture, $"user-{userId}")).Cells[date];

    private static ExcelCalendarOverlay OverlayOf(TeamModel model, int userId, DateOnly date)
    {
        var overlay = Cell(model, userId, date).Overlay;
        overlay.Should().NotBeNull("person {0} carries leave on {1}", userId, date);
        return overlay!;
    }

    private void AddLeave(int userId, int companyId, DateOnly from, DateOnly to,
        RequestStatus status = RequestStatus.Approved, TimeOffType type = TimeOffType.Vacation, string? label = null)
    {
        _world.Db.TimeOffRequests.Add(new TimeOffRequest
        {
            UserId = userId,
            CompanyId = companyId,
            StartDate = from,
            EndDate = to,
            Status = status,
            Type = type,
            Label = label
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private void AddChore(int userId, int companyId, DateOnly date, string title)
    {
        _world.Db.Chores.Add(new Chore
        {
            CompanyId = companyId,
            MoleculeId = W.Molecule1,
            UserId = userId,
            Date = date,
            Title = title,
            CreatedBy = W.Owner,
            CreatedAt = DateTime.UtcNow
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }
}
