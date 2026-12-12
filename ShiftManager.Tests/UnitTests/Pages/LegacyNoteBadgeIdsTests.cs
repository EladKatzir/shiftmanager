using FluentAssertions;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// LEG-03: the text-entry badges of the By Shift (Shifts) and On-Call calendars draw the person notes of the people in the
/// cell. They used to carry the TEXT only; with the annotation switch on a badge opens the note's details, so the cell now
/// also says WHICH entries the badges are: <see cref="ExcelCalendarOverlay.TextEntryIds"/>, parallel to
/// <see cref="ExcelCalendarOverlay.TextEntryTexts"/> (the Overview / Team builder has its own test). The texts, their order
/// and everything else of the cell stay exactly as before.
/// </summary>
public sealed class LegacyNoteBadgeIdsTests
{
    private static readonly DateOnly D = new(2026, 12, 13);

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return localizer.Object;
    }

    private static Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>> Texts(params (int User, int Id, string Text)[] entries) =>
        entries.GroupBy(e => (e.User, D)).ToDictionary(g => (g.Key.User, g.Key.D), g => g.Select(e => (e.Id, e.Text)).ToList());

    private static readonly Dictionary<(int UserId, DateOnly Date), string> NoNotes = new();

    // ---- By Shift --------------------------------------------------------------------------------------------------------

    private static ShiftsModel ShiftsPage(SqliteDbContextFixture f) => new(
        db: f.Db, calendarService: Mock.Of<IShiftCalendarService>(), grantService: Mock.Of<IGrantService>(),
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

    private static (List<ShiftInstance> Instances, List<ShiftAssignment> Assignments) TwoAssigned()
    {
        var type = new ShiftType { Id = 1, Key = "MORNING", Start = new TimeOnly(7, 0), End = new TimeOnly(15, 0) };
        var instance = new ShiftInstance { Id = 1000, ShiftTypeId = 1, ShiftType = type, WorkDate = D, StaffingRequired = 2 };
        var assignments = new List<ShiftAssignment>
        {
            new() { Id = 1, ShiftInstanceId = 1000, ShiftInstance = instance, UserId = 10, User = new AppUser { Id = 10, DisplayName = "Alice" } },
            new() { Id = 2, ShiftInstanceId = 1000, ShiftInstance = instance, UserId = 11, User = new AppUser { Id = 11, DisplayName = "Bob" } }
        };
        return (new List<ShiftInstance> { instance }, assignments);
    }

    [Fact]
    public async Task ByShift_TheBadgesOfAllTheAssignedPeople_CarryTheirEntryIds_InTheOrderOfTheTexts()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var (instances, assignments) = TwoAssigned();
        var page = ShiftsPage(f);

        var cells = page.BuildCellsForShiftType(1, instances, assignments,
            Texts((10, 501, "Left early"), (10, 502, "Dentist"), (11, 503, "Gate code")), NoNotes);

        var overlay = cells[D].Overlay!;
        overlay.HasTextEntry.Should().BeTrue();
        overlay.TextEntryTexts.Should().Equal("Left early", "Dentist", "Gate code");
        overlay.TextEntryIds.Should().Equal(new[] { 501, 502, 503 }, "TextEntryIds[i] is the entry TextEntryTexts[i] shows");
    }

    [Fact]
    public async Task ByShift_ACellWithoutTextEntries_HasNoIds_AndNoOverlayIsInvented()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var (instances, assignments) = TwoAssigned();

        var cells = ShiftsPage(f).BuildCellsForShiftType(1, instances, assignments, Texts(), NoNotes);

        cells[D].Overlay.Should().BeNull();
    }

    // ---- On-Call -----------------------------------------------------------------------------------------------------------

    private static OnCallModel OnCallPage(SqliteDbContextFixture f) => new(
        db: f.Db, onDutyService: Mock.Of<IOnDutyService>(), grantService: Mock.Of<IGrantService>(),
        companyContext: Mock.Of<ICompanyContext>(), localizer: Localizer(), logger: NullLogger<OnCallModel>.Instance,
        textEntryService: Mock.Of<ICalendarTextEntryService>(), justiceService: Mock.Of<IJusticeService>(),
        draftDutyService: Mock.Of<IDraftDutyService>(), draftLifecycle: Mock.Of<IDraftLifecycle>())
    {
        StartDate = D,
        EndDate = D
    };

    [Fact]
    public async Task OnCall_TheBadgesOfTheDutyHolders_CarryTheirEntryIds_InTheOrderOfTheTexts()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var onDuties = new List<OnDuty>
        {
            new() { Id = 1, UserId = 7, Type = OnDutyType.Hakam, Date = D, User = new AppUser { Id = 7, DisplayName = "Dana" } },
            new() { Id = 2, UserId = 8, Type = OnDutyType.Hakam, Date = D, User = new AppUser { Id = 8, DisplayName = "Eli" } }
        };

        var cells = OnCallPage(f).BuildCellsForDutyType((int)OnDutyType.Hakam, onDuties,
            Texts((7, 601, "On the phone"), (8, 602, "Back at 10"), (8, 603, "Gate")), NoNotes);

        var overlay = cells[D].Overlay!;
        overlay.TextEntryTexts.Should().Equal("On the phone", "Back at 10", "Gate");
        overlay.TextEntryIds.Should().Equal(new[] { 601, 602, 603 });
    }

    [Fact]
    public async Task OnCall_ADutyHolderWithoutTextEntries_AddsNoBadge()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var onDuties = new List<OnDuty>
        {
            new() { Id = 1, UserId = 7, Type = OnDutyType.Hakam, Date = D, User = new AppUser { Id = 7, DisplayName = "Dana" } }
        };

        var cells = OnCallPage(f).BuildCellsForDutyType((int)OnDutyType.Hakam, onDuties, Texts(), NoNotes);

        cells[D].Overlay.Should().BeNull();
    }
}
