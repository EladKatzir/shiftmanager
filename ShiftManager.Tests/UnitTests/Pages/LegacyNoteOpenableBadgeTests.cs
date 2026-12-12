using FluentAssertions;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// LEG-03 fix round 1 (review M-1, rulings R126/R126b): a badge opens its note's details only when the endpoint can answer
/// for it. The endpoint's read rule needs the holder to be LIVE — a live shift assignment on the cell's shift (By Shift), a
/// live non-canceled duty in the area (On-Call) — so a holder who exists only in the viewer's private Draft overlay (a
/// synthetic row with a non-positive id) must get NO details id (the badge stays plain text, as before the feature), not a
/// badge that can only answer 404 and show "could not be loaded".
///
/// <para>On-Call "all areas" has no calendar scope of its own: each live holder's note opens under the holder's OWN area
/// (<c>onduty:{area}</c>, the area of their home desk's molecule), and only when the viewer passes the scope resolver for
/// that area — the endpoint's read rule, asked up front so the page never offers a badge the resolver would 404.</para>
/// </summary>
public sealed class LegacyNoteOpenableBadgeTests : IAsyncLifetime
{
    private static readonly DateOnly D = W.D;

    private W _world = null!;

    public async Task InitializeAsync()
    {
        _world = W.Create();
        await _world.SeedPersonasAsync();
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return localizer.Object;
    }

    private static Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>> Texts(params (int User, int Id, string Text)[] entries) =>
        entries.GroupBy(e => (e.User, D)).ToDictionary(g => (g.Key.User, g.Key.D), g => g.Select(e => (e.Id, e.Text)).ToList());

    private static readonly Dictionary<(int UserId, DateOnly Date), string> NoNotes = new();

    // ---- By Shift: a staged (Draft) assignee ----------------------------------------------------------------------------------

    private static ShiftsModel ShiftsPage(W.Caller caller) => new(
        db: caller.Db, calendarService: Mock.Of<IShiftCalendarService>(), grantService: Mock.Of<IGrantService>(),
        localizer: Localizer(), companyLocalizationService: Mock.Of<ICompanyLocalizationService>(),
        tenantResolver: Mock.Of<ITenantResolver>(), logger: NullLogger<ShiftsModel>.Instance,
        jobTypeService: Mock.Of<IJobTypeService>(), traineeService: Mock.Of<ITraineeService>(),
        choreTypeService: Mock.Of<IChoreTypeService>(), textEntryService: Mock.Of<ICalendarTextEntryService>(),
        dayNoteService: Mock.Of<ICalendarDayNoteService>(), justiceService: Mock.Of<IJusticeService>(),
        distributionListService: Mock.Of<IDistributionListService>(), categoryService: Mock.Of<IShiftCategoryService>(),
        tabService: Mock.Of<IShiftTabService>(), draftService: Mock.Of<IDraftModeService>(),
        featureFlags: Mock.Of<IFeatureFlagService>())
    {
        StartDate = D,
        EndDate = D
    };

    private static (List<ShiftInstance> Instances, List<ShiftAssignment> Assignments) LiveAndStaged()
    {
        var type = new ShiftType { Id = 1, Key = "MORNING", Start = new TimeOnly(7, 0), End = new TimeOnly(15, 0) };
        var instance = new ShiftInstance { Id = 1000, ShiftTypeId = 1, ShiftType = type, WorkDate = D, StaffingRequired = 2 };
        var assignments = new List<ShiftAssignment>
        {
            new() { Id = 1, ShiftInstanceId = 1000, ShiftInstance = instance, UserId = 10, User = new AppUser { Id = 10, DisplayName = "Alice" } },
            // what ApplyDraftOverlayAsync adds: a synthetic assignment with a negative id (nothing of it is stored)
            new() { Id = -1, ShiftInstanceId = 1000, ShiftInstance = instance, UserId = 11, User = new AppUser { Id = 11, DisplayName = "Bob" } }
        };
        return (new List<ShiftInstance> { instance }, assignments);
    }

    [Fact]
    public void ByShift_AStagedAssignee_GetsNoDetailsId_ALiveOneKeepsIt_AndTheTextsAreUntouched()
    {
        using var caller = _world.As(W.PEmployee);
        var (instances, assignments) = LiveAndStaged();

        var cells = ShiftsPage(caller).BuildCellsForShiftType(1, instances, assignments,
            Texts((10, 501, "Left early"), (11, 502, "Gate code"), (11, 503, "Dentist")), NoNotes);

        var overlay = cells[D].Overlay!;
        overlay.TextEntryTexts.Should().Equal("Left early", "Gate code", "Dentist");
        overlay.TextEntryIds.Should().Equal(new[] { 501, 0, 0 },
            "the staged assignee's notes are plain text: the endpoint knows no live assignment of theirs on this shift");
    }

    [Fact]
    public void ByShift_APersonBothLiveAndStagedInTheSameCell_IsLive()
    {
        using var caller = _world.As(W.PEmployee);
        var (instances, assignments) = LiveAndStaged();
        assignments.Add(new ShiftAssignment { Id = -2, ShiftInstanceId = 1000, ShiftInstance = instances[0], UserId = 10, User = new AppUser { Id = 10 } });

        var cells = ShiftsPage(caller).BuildCellsForShiftType(1, instances, assignments, Texts((10, 501, "Left early")), NoNotes);

        cells[D].Overlay!.TextEntryIds.Should().Equal(new[] { 501 });
    }

    // ---- On-Call: a draft-only holder ----------------------------------------------------------------------------------------------

    private static OnCallModel OnCallPage(W.Caller caller, ICalendarScopeResolver? resolver = null) => new(
        db: caller.Db, onDutyService: Mock.Of<IOnDutyService>(), grantService: Mock.Of<IGrantService>(),
        companyContext: Mock.Of<ICompanyContext>(), localizer: Localizer(), logger: NullLogger<OnCallModel>.Instance,
        textEntryService: Mock.Of<ICalendarTextEntryService>(), justiceService: Mock.Of<IJusticeService>(),
        draftDutyService: Mock.Of<IDraftDutyService>(), draftLifecycle: Mock.Of<IDraftLifecycle>(),
        scopeResolver: resolver)
    {
        StartDate = D,
        EndDate = D,
        CurrentUserId = caller.UserId
    };

    private static OnDuty Duty(int id, int userId, int deskId = W.Desk1) => new()
    {
        Id = id, UserId = userId, Type = OnDutyType.Hakam, Date = D,
        User = new AppUser { Id = userId, DisplayName = "User " + userId, CompanyId = deskId }
    };

    [Fact]
    public void OnCall_ADraftOnlyHolder_GetsNoDetailsId_ALiveOneKeepsIt()
    {
        using var caller = _world.As(W.PEmployee);
        var onDuties = new List<OnDuty> { Duty(1, 7), Duty(0, 8) };    // 0 = a synthetic row of the viewer's Draft

        var cells = OnCallPage(caller).BuildCellsForDutyType((int)OnDutyType.Hakam, onDuties,
            Texts((7, 601, "On the phone"), (8, 602, "Back at 10")), NoNotes);

        var overlay = cells[D].Overlay!;
        overlay.TextEntryTexts.Should().Equal("On the phone", "Back at 10");
        overlay.TextEntryIds.Should().Equal(new[] { 601, 0 });
        overlay.TextEntryScopeKeys.Should().BeEmpty("an area view opens every note under the grid's own scope: no scope per badge");
    }

    // ---- On-Call "all areas": each holder's own area, only where the viewer may open it --------------------------------------------

    [Fact]
    public void OnCallAllAreas_EachBadgeNamesItsHoldersArea_AndAHolderWithoutAnOpenableAreaGetsNoId()
    {
        using var caller = _world.As(W.PEmployee);
        var onDuties = new List<OnDuty> { Duty(1, 7), Duty(2, 8), Duty(3, 9) };
        var scopes = new Dictionary<int, string> { [7] = "onduty:1", [9] = "onduty:2" };   // 8: an area the viewer may not open

        var cells = OnCallPage(caller).BuildCellsForDutyType((int)OnDutyType.Hakam, onDuties,
            Texts((7, 601, "A"), (8, 602, "B"), (9, 603, "C")), NoNotes, scopes);

        var overlay = cells[D].Overlay!;
        overlay.TextEntryTexts.Should().Equal("A", "B", "C");
        overlay.TextEntryIds.Should().Equal(new[] { 601, 0, 603 });
        overlay.TextEntryScopeKeys.Should().Equal(new string?[] { "onduty:1", null, "onduty:2" }, "parallel to the texts");
    }

    [Fact]
    public void OnCallAllAreas_ADraftOnlyHolder_StaysPlainEvenWhenHisAreaIsOpenable()
    {
        using var caller = _world.As(W.PEmployee);
        var onDuties = new List<OnDuty> { Duty(0, 7) };

        var cells = OnCallPage(caller).BuildCellsForDutyType((int)OnDutyType.Hakam, onDuties,
            Texts((7, 601, "A")), NoNotes, new Dictionary<int, string> { [7] = "onduty:1" });

        cells[D].Overlay!.TextEntryIds.Should().Equal(new[] { 0 });
    }

    private async Task<IReadOnlyDictionary<int, string>> ScopesAsync(int viewer, IEnumerable<OnDuty> duties, bool withResolver = true)
    {
        using var caller = _world.As(viewer);
        var page = OnCallPage(caller, withResolver ? W.Resolver(caller) : null);
        return await page.ResolveHolderNoteScopesAsync(duties);
    }

    [Fact]
    public async Task TheScopesOfTheHolders_AreTheirHomeAreas_ForTheAreasTheViewerMayOpen()
    {
        // Alice: Desk1 (Area 1). OnCallEditor: Desk7 (Area 2). An employee sees Area 1 only; ViewAllAreas sees both.
        var duties = new[] { Duty(1, W.Alice, W.Desk1), Duty(2, W.OnCallEditor, W.Desk7) };

        var employee = await ScopesAsync(W.PEmployee, duties);
        var areaViewer = await ScopesAsync(W.AreaViewer, duties);

        employee.Should().Equal(new Dictionary<int, string> { [W.Alice] = "onduty:1" });
        areaViewer.Should().Equal(new Dictionary<int, string> { [W.Alice] = "onduty:1", [W.OnCallEditor] = "onduty:2" });
    }

    [Fact]
    public async Task TheScopesOfTheHolders_LeaveOutDraftOnlyHolders_UnknownUsers_AndEveryoneWithoutAResolver()
    {
        var duties = new[] { Duty(0, W.Alice), Duty(5, 99999, 1) };   // a staged row; a duty of a user that does not exist

        (await ScopesAsync(W.AreaViewer, duties)).Should().BeEmpty();
        (await ScopesAsync(W.AreaViewer, new[] { Duty(1, W.Alice) }, withResolver: false)).Should().BeEmpty("no resolver: nothing opens");
    }

    [Fact]
    public async Task TheScopesOfTheHolders_TakeTheHomeDeskFromTheUser_NotFromTheRowsUserObject()
    {
        // the duty row's User navigation may be a partial object; the home desk is read from the user's own record
        var duty = Duty(1, W.Alice, deskId: W.Desk7);

        (await ScopesAsync(W.AreaViewer, new[] { duty })).Should().Equal(new Dictionary<int, string> { [W.Alice] = "onduty:1" });
    }
}
