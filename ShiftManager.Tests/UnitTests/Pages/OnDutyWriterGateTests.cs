using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Api.Calendar;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Remediation;
using ShiftManager.Tests.Helpers;
using Xunit;
using PublicOnDutyModel = ShiftManager.Pages.Public.OnDutyModel;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-07 (DEF-ODX): every page-level duty writer refuses a target outside the actor's scope, through the REAL
/// <see cref="OnDutyService"/> + <see cref="GrantService"/> over real SQLite (see <see cref="OnDutyScopeWorld"/>).
/// <list type="bullet">
/// <item>Inventory 1/2 via the internal endpoints <c>/Api/Calendar/QuickAddOnDuty</c> and <c>DeleteOnDuty</c>
/// (out of scope → 403, nothing written; an unknown duty id → 404 before any authorization).</item>
/// <item>Inventory 3: <c>Pages/Public/OnDuty</c> create and cancel (an [AllowAnonymous] page class whose POST
/// handlers are live): out of scope → 403 with the existing no-permission message, nothing written.</item>
/// <item>Inventory 4: On-Call draft entry (area the actor can edit → 200; other area, or no area unless
/// AdminAccess → 403) and the draft staging handlers (an out-of-scope target → 403, nothing staged).</item>
/// <item>The On-Call page rule, the server-filtered assignee picker and the per-chip × (<c>IsRemovableByViewer</c>).</item>
/// </list>
/// </summary>
public sealed class OnDutyWriterGateTests : IDisposable
{
    private static readonly DateOnly Future = DateOnly.FromDateTime(DateTime.Today.AddDays(10));
    private static readonly DateOnly WeekStart = new(2027, 1, 10);
    private static readonly DateOnly D = new(2027, 1, 12);
    private readonly W _w = W.Create();

    public void Dispose() => _w.Dispose();

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        return loc.Object;
    }

    private static DefaultHttpContext Http(int actor, string? jsonBody = null)
    {
        var http = new DefaultHttpContext { User = W.Principal(actor, W.HomeDeskOf(actor)) };
        if (jsonBody != null)
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(jsonBody));
        return http;
    }

    private static int StatusOf(IActionResult r) => ((JsonResult)r).StatusCode ?? 200;

    // =========================================================================================================
    // Inventory 1: QuickAddOnDuty (creates through OnDutyService.CreateOnDutyAsync → CreateForActorAsync)
    // =========================================================================================================

    private async Task<int> QuickAddAsync(int actor, int assignee)
    {
        var body = $"{{\"assigneeId\":{assignee},\"date\":\"{Future:yyyy-MM-dd}\",\"onDutyType\":0,\"moleculeId\":1}}";
        var http = Http(actor, body);
        var model = new QuickAddOnDutyModel(
            _w.NewOnDutyService(http),
            Mock.Of<INotificationService>(),
            Mock.Of<IAuditLogService>(),
            NullLogger<QuickAddOnDutyModel>.Instance,
            Localizer(),
            Mock.Of<IFailureRemediationService>())
        { PageContext = new PageContext { HttpContext = http } };
        return StatusOf(await model.OnPostAsync());
    }

    [Theory]
    [InlineData(W.AreaEditor, W.UserA, 200)]
    [InlineData(W.AreaEditor, W.UserB, 200)]
    [InlineData(W.AreaEditor, W.UserC, 403)]      // another area
    [InlineData(W.Assigner, W.UserA, 200)]
    [InlineData(W.Assigner, W.UserB, 403)]        // another desk
    [InlineData(W.SelfHolder, W.SelfHolder, 200)]
    [InlineData(W.SelfHolder, W.UserA, 403)]
    [InlineData(W.Trainee, W.UserA, 403)]
    [InlineData(W.Project2Manager, W.UserA, 403)] // BV-13d: a Project-2 manager writing a Project-1 duty
    [InlineData(W.Admin, W.UserP2, 200)]          // AdminAccess (DEF-PRJ)
    public async Task QuickAddOnDuty_IsScopedToTheAssignee(int actor, int assignee, int expectedStatus)
    {
        (await QuickAddAsync(actor, assignee)).Should().Be(expectedStatus);
        (await _w.HasActiveDutyAsync(assignee, Future)).Should().Be(expectedStatus == 200);
    }

    // =========================================================================================================
    // Inventory 2: DeleteOnDuty (cancels through OnDutyService.CancelOnDutyAsync → CancelForActorAsync)
    // =========================================================================================================

    private async Task<int> DeleteAsync(int actor, int onDutyId)
    {
        var http = Http(actor, $"{{\"id\":{onDutyId}}}");
        var model = new DeleteOnDutyModel(
            _w.NewOnDutyService(http),
            Mock.Of<INotificationService>(),
            Mock.Of<IAuditLogService>(),
            NullLogger<DeleteOnDutyModel>.Instance,
            Localizer())
        { PageContext = new PageContext { HttpContext = http } };
        return StatusOf(await model.OnPostAsync());
    }

    [Theory]
    [InlineData(W.AreaEditor, W.UserA, 200)]
    [InlineData(W.AreaEditor, W.UserC, 403)]
    [InlineData(W.AreaEditor, W.UserP2, 403)]     // BV-13e: a Project-1 editor deleting a Project-2 duty
    [InlineData(W.MoleculeManager, W.UserP2, 403)]
    [InlineData(W.Assigner, W.UserB, 403)]
    [InlineData(W.Trainee, W.UserA, 403)]
    [InlineData(W.Admin, W.UserP2, 200)]
    public async Task DeleteOnDuty_IsScopedToTheDutysPerson(int actor, int dutyOwner, int expectedStatus)
    {
        var id = await _w.AddLiveDutyAsync(dutyOwner, D);

        (await DeleteAsync(actor, id)).Should().Be(expectedStatus);
        (await _w.IsActiveDutyAsync(id)).Should().Be(expectedStatus != 200, "a refused delete leaves the duty active");
    }

    [Fact]
    public async Task DeleteOnDuty_UnknownId_Is404_BeforeAnyAuthorization()
    {
        (await DeleteAsync(W.AreaEditor, 424242)).Should().Be(404);
        (await DeleteAsync(W.Trainee, 424242)).Should().Be(404, "row-id invariant: load the row (404) before the authorizer (403)");
    }

    // =========================================================================================================
    // Inventory 3: Pages/Public/OnDuty create + cancel
    // =========================================================================================================

    private PublicOnDutyModel PublicModel(int actor, HttpContext http)
    {
        var busy = new Mock<IBusyUserService>();
        busy.Setup(b => b.GetBusyUsersAsync(It.IsAny<DateOnly>(), It.IsAny<TimeOnly>(), It.IsAny<TimeOnly>(), It.IsAny<int?>()))
            .ReturnsAsync(new Dictionary<int, BusyStatus>());
        return new PublicOnDutyModel(
            _w.NewOnDutyService(http),
            Mock.Of<INotificationService>(),
            Mock.Of<IAuditLogService>(),
            busy.Object,
            NullLogger<PublicOnDutyModel>.Instance,
            _w.Db,
            Localizer())
        { PageContext = new PageContext { HttpContext = http } };
    }

    [Theory]
    [InlineData(W.AreaEditor, W.UserA, true)]
    [InlineData(W.AreaEditor, W.UserC, false)]
    [InlineData(W.Project2Manager, W.UserA, false)]
    [InlineData(W.Trainee, W.UserA, false)]
    public async Task PublicOnDuty_Create_IsScopedToTheAssignee(int actor, int assignee, bool allowed)
    {
        var http = Http(actor);
        var model = PublicModel(actor, http);
        model.AssigneeId = assignee;
        model.OnDutyDate = Future;
        model.OnDutyType = OnDutyType.Hakam;

        var result = await model.OnPostCreateOnDutyAsync();

        (await _w.HasActiveDutyAsync(assignee, Future)).Should().Be(allowed);
        if (allowed)
        {
            result.Should().BeOfType<RedirectToPageResult>();
        }
        else
        {
            http.Response.StatusCode.Should().Be(403);
            model.ErrorMessage.Should().Be("OnDuty_Error_NoPermissionCreate");
        }
    }

    [Theory]
    [InlineData(W.AreaEditor, W.UserA, true)]
    [InlineData(W.AreaEditor, W.UserC, false)]
    [InlineData(W.Assigner, W.UserB, false)]
    public async Task PublicOnDuty_Cancel_IsScopedToTheDutysPerson(int actor, int dutyOwner, bool allowed)
    {
        var id = await _w.AddLiveDutyAsync(dutyOwner, D);
        var http = Http(actor);
        http.Request.ContentType = "application/x-www-form-urlencoded";
        http.Request.Form = new FormCollection(new Dictionary<string, StringValues>
        {
            ["OnDutyId"] = id.ToString(System.Globalization.CultureInfo.InvariantCulture)
        });
        var model = PublicModel(actor, http);

        var result = await model.OnPostCancelOnDutyAsync();

        (await _w.IsActiveDutyAsync(id)).Should().Be(!allowed);
        if (allowed)
        {
            result.Should().BeOfType<RedirectToPageResult>();
        }
        else
        {
            http.Response.StatusCode.Should().Be(403);
            model.ErrorMessage.Should().Be("OnDuty_Error_NoPermissionCancel");
        }
    }

    // =========================================================================================================
    // Inventory 4: On-Call draft entry + draft staging handlers; the page rule, picker and chip ×
    // =========================================================================================================

    private OnCallModel OnCall(int actor, out DraftDutyService draftDuty)
    {
        var http = Http(actor);
        var onDuty = _w.NewOnDutyService(http);
        draftDuty = new DraftDutyService(_w.Db, onDuty);
        var company = new Mock<ICompanyContext>();
        company.SetupGet(c => c.CompanyId).Returns(W.HomeDeskOf(actor));
        return new OnCallModel(
            db: _w.Db,
            onDutyService: onDuty,
            grantService: _w.Grants,
            companyContext: company.Object,
            localizer: Localizer(),
            logger: NullLogger<OnCallModel>.Instance,
            textEntryService: new CalendarTextEntryService(_w.Db),
            justiceService: Mock.Of<IJusticeService>(),
            draftDutyService: draftDuty,
            draftLifecycle: new DraftLifecycle(_w.Db, new IDraftReconciler[] { draftDuty }))
        { PageContext = new PageContext { HttpContext = http } };
    }

    private async Task<int> EnterDraftAsync(int actor, int? areaId)
    {
        var model = OnCall(actor, out _);
        var result = await model.OnPostEnterDraftAsync(new OnCallModel.EnterOnCallDraftRequest
        {
            AreaId = areaId, WeekStart = WeekStart, WeekEnd = WeekStart.AddDays(6)
        });
        return StatusOf(result);
    }

    [Theory]
    [InlineData(W.AreaEditor, W.Area1, 200)]
    [InlineData(W.AreaEditor, W.Area2, 403)]
    [InlineData(W.Assigner, W.Area1, 200)]        // their desk is inside Area 1
    [InlineData(W.SelfHolder, W.Area1, 403)]      // a self-scoped grant never opens the area edit mode
    [InlineData(W.Trainee, W.Area1, 403)]
    [InlineData(W.Project2Manager, W.Area1, 403)]
    [InlineData(W.Admin, W.Area3, 200)]
    public async Task OnCall_EnterDraft_RequiresAnAreaTheActorCanEdit(int actor, int areaId, int expectedStatus)
    {
        (await EnterDraftAsync(actor, areaId)).Should().Be(expectedStatus);
        (await _w.Db.DraftSessions.AsNoTracking().AnyAsync(d => d.OwnerUserId == actor)).Should().Be(expectedStatus == 200);
    }

    [Theory]
    [InlineData(W.AreaEditor, 403)]
    [InlineData(W.ProjectEditor, 403)]
    [InlineData(W.Admin, 200)]
    public async Task OnCall_EnterDraft_WithNoArea_IsAdminAccessOnly(int actor, int expectedStatus)
        => (await EnterDraftAsync(actor, null)).Should().Be(expectedStatus);

    private async Task<int> SeedDraftAsync(int owner, int areaId)
    {
        var session = new DraftSession
        {
            OwnerUserId = owner, Surface = DraftSurface.OnCall, AreaId = areaId,
            WeekStart = WeekStart, WeekEnd = WeekStart.AddDays(6), Status = DraftSessionStatus.Active
        };
        _w.Db.DraftSessions.Add(session);
        await _w.Db.SaveChangesAsync();
        _w.Db.ChangeTracker.Clear();
        return session.Id;
    }

    [Theory]
    [InlineData(W.UserA, 200)]
    [InlineData(W.UserB, 200)]
    [InlineData(W.UserC, 403)]
    [InlineData(W.UserP2, 403)]
    public async Task OnCall_DraftDutyAssign_IsScopedToTheStagedPerson(int target, int expectedStatus)
    {
        var draftId = await SeedDraftAsync(W.AreaEditor, W.Area1);
        var model = OnCall(W.AreaEditor, out _);

        var status = StatusOf(await model.OnPostDraftDutyAssignAsync(new OnCallModel.DraftDutyRequest
        {
            DraftSessionId = draftId, DutyTypeValue = (int)OnDutyType.Hakam, Date = D, UserId = target
        }));

        status.Should().Be(expectedStatus);
        (await _w.Db.DraftDutyCells.AsNoTracking().AnyAsync(c => c.DraftSessionId == draftId)).Should().Be(expectedStatus == 200,
            "a refused stage writes no draft cell");
    }

    [Theory]
    [InlineData(W.UserA, 200)]
    [InlineData(W.UserC, 403)]
    public async Task OnCall_DraftDutyClear_IsScopedToTheStagedPerson(int dutyOwner, int expectedStatus)
    {
        await _w.AddLiveDutyAsync(dutyOwner, D);
        var draftId = await SeedDraftAsync(W.AreaEditor, W.Area1);
        var model = OnCall(W.AreaEditor, out _);

        var status = StatusOf(await model.OnPostDraftDutyClearAsync(new OnCallModel.DraftDutyRequest
        {
            DraftSessionId = draftId, DutyTypeValue = (int)OnDutyType.Hakam, Date = D, UserId = dutyOwner
        }));

        status.Should().Be(expectedStatus);
        (await _w.Db.DraftDutyCells.AsNoTracking().AnyAsync(c => c.DraftSessionId == draftId)).Should().Be(expectedStatus == 200);
    }

    private async Task<OnCallModel> OnGetAsync(int actor, int areaId)
    {
        var model = OnCall(actor, out _);
        model.AreaId = areaId;
        model.Start = WeekStart.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        model.ViewMode = "week";
        var result = await model.OnGetAsync();
        result.Should().BeOfType<PageResult>();
        model.AreaId.Should().Be(areaId, "the test must look at the area it asked for");
        return model;
    }

    private static ExcelCalendarAssignmentLookup Chips(OnCallModel model)
        => new(model.CalendarData.Rows.Single(r => r.Id == $"dutytype-{(int)OnDutyType.Hakam}").Cells[D].Assignments);

    private sealed record ExcelCalendarAssignmentLookup(List<ShiftManager.ViewComponents.ExcelCalendarAssignment> All)
    {
        public ShiftManager.ViewComponents.ExcelCalendarAssignment Of(int userId) => All.Single(a => a.UserId == userId);
    }

    [Fact]
    public async Task OnCall_Assigner_EditsArea1_ButThePickerAndTheChipXFollowTheirDesk()
    {
        await _w.AddLiveDutyAsync(W.UserA, D);
        await _w.AddLiveDutyAsync(W.UserB, D, OnDutyType.Hakam);

        var model = await OnGetAsync(W.Assigner, W.Area1);

        model.CanEdit.Should().BeTrue("DeskA, the Assigner's desk, is inside Area 1");
        model.Users.Select(u => u.Id).Should().Contain(W.UserA).And.NotContain(W.UserB,
            "the picker lists only people the actor may manage (DeskA), not the whole area");
        model.Users.Should().OnlyContain(u => u.CompanyId == W.DeskA);

        var chips = Chips(model);
        chips.Of(W.UserA).IsRemovableByViewer.Should().BeTrue();
        chips.Of(W.UserB).IsRemovableByViewer.Should().BeFalse("DeleteOnDuty would answer 403 for another desk's duty");
    }

    [Fact]
    public async Task OnCall_AreaEditor_EditsArea1_AndManagesEveryoneInIt()
    {
        await _w.AddLiveDutyAsync(W.UserA, D);
        await _w.AddLiveDutyAsync(W.UserB, D);

        var model = await OnGetAsync(W.AreaEditor, W.Area1);

        model.CanEdit.Should().BeTrue();
        model.Users.Select(u => u.Id).Should().Contain(new[] { W.UserA, W.UserB, W.AreaEditor });
        model.Users.Select(u => u.Id).Should().NotContain(new[] { W.UserC, W.UserP2, W.MultiDesk });
        var chips = Chips(model);
        chips.Of(W.UserA).IsRemovableByViewer.Should().BeTrue();
        chips.Of(W.UserB).IsRemovableByViewer.Should().BeTrue();
    }

    [Fact]
    public async Task OnCall_SelfScopedHolder_IsReadOnly_AndThePickerListsOnlyThemselves()
    {
        await _w.AddLiveDutyAsync(W.UserA, D);

        var model = await OnGetAsync(W.SelfHolder, W.Area1);

        model.CanEdit.Should().BeFalse("a self-scoped grant never opens the area edit mode");
        model.CalendarData.IsReadOnly.Should().BeTrue();
        model.Users.Select(u => u.Id).Should().BeEquivalentTo(new[] { W.SelfHolder });
        Chips(model).Of(W.UserA).IsRemovableByViewer.Should().BeFalse();
    }

    [Fact]
    public async Task OnCall_OtherAreaDirector_SeesArea1ReadOnly_WithAnEmptyPicker()
    {
        await _w.AddLiveDutyAsync(W.UserA, D);

        var model = await OnGetAsync(W.OtherAreaDirector, W.Area1);

        model.CanEdit.Should().BeFalse("their on-call grant covers Area 2, not Area 1");
        model.Users.Should().BeEmpty("nobody in Area 1 is theirs to manage");
        Chips(model).Of(W.UserA).IsRemovableByViewer.Should().BeFalse();
    }

    [Fact]
    public async Task OnCall_Trainee_IsReadOnly_WithAnEmptyPicker()
    {
        await _w.AddLiveDutyAsync(W.UserA, D);

        var model = await OnGetAsync(W.Trainee, W.Area1);

        model.CanEdit.Should().BeFalse();
        model.Users.Should().BeEmpty();
        Chips(model).Of(W.UserA).IsRemovableByViewer.Should().BeFalse();
    }
}
