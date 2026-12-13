using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// LEG-02: the page builders say WHICH legacy overview note ("C") each of their chips, badges and texts is, so the row
/// partial can open its details with the annotation switch on. The text of every note, its order and everything else of the
/// cell stay exactly as before (the existing builder tests assert them); what is new:
/// <list type="bullet">
/// <item><see cref="LegacyOverviewNotes.Collect"/> — the one rule the By Person / By Shift / On-Call loaders share: the
/// OverviewNote entry of the viewer's desk, the first on a duplicate, with the id of THAT entry;</item>
/// <item>Overview / Team (<see cref="OverviewCalendarBuilder"/>): <c>ExcelCalendarCell.NoteId</c>, with the switch on only;</item>
/// <item>By Person chips (Shifts, Chores): <c>ExcelCalendarAssignment.OverviewNoteId</c>;</item>
/// <item>By Shift and On-Call cells: the parallel <c>OverviewNoteTexts / Ids / ScopeKeys</c> of the overlay.</item>
/// </list>
/// </summary>
public sealed class LegacyNoteCBuilderTests
{
    private static readonly DateOnly D = new(2026, 12, 13);

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return localizer.Object;
    }

    private static readonly Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>> NoTexts = new();

    private static Dictionary<(int UserId, DateOnly Date), string> Notes(params (int User, string Text)[] notes) =>
        notes.ToDictionary(n => (n.User, D), n => n.Text);

    private static Dictionary<(int UserId, DateOnly Date), int> Ids(params (int User, int Id)[] ids) =>
        ids.ToDictionary(i => (i.User, D), i => i.Id);

    // ---- the shared rule ------------------------------------------------------------------------------------------------------

    [Fact]
    public void Collect_TakesTheViewersDesksOverviewNote_AndTheIdOfThatSameEntry()
    {
        var entries = new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>>
        {
            [(1, D)] = new()
            {
                (501, "Left early", CalendarTextEntryType.QuickEntry, 5),
                (502, "Another desk's note", CalendarTextEntryType.OverviewNote, 6),
                (503, "Desk note", CalendarTextEntryType.OverviewNote, 5),
                (504, "A duplicate", CalendarTextEntryType.OverviewNote, 5)
            },
            [(2, D)] = new() { (505, "Only a person note", CalendarTextEntryType.QuickEntry, 5) },
            [(3, D)] = new() { (506, "Only another desk's", CalendarTextEntryType.OverviewNote, 6) }
        };

        var loaded = LegacyOverviewNotes.Collect(entries, viewerCompanyId: 5);

        loaded.Texts.Should().BeEquivalentTo(new Dictionary<(int, DateOnly), string> { [(1, D)] = "Desk note" },
            "the OverviewNote kind, the viewer's desk, the first of a duplicate: exactly what the loaders always did");
        loaded.Ids.Should().BeEquivalentTo(new Dictionary<(int, DateOnly), int> { [(1, D)] = 503 },
            "the id is the one of the entry whose text is shown");
    }

    [Fact]
    public void Collect_OfNothing_IsEmpty()
    {
        var loaded = LegacyOverviewNotes.Collect(new(), viewerCompanyId: 5);

        loaded.Texts.Should().BeEmpty();
        loaded.Ids.Should().BeEmpty();
    }

    // ---- Overview / Team ----------------------------------------------------------------------------------------------------------

    private sealed class OverviewFixture : IAsyncDisposable
    {
        public const int Desk = 5;
        public SqliteConnection Connection { get; } = new("DataSource=:memory:;Foreign Keys=False");
        public AppDbContext Db { get; private set; } = null!;

        public async Task InitAsync()
        {
            await Connection.OpenAsync();
            Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(Connection).Options);
            await Db.Database.EnsureCreatedAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await Connection.DisposeAsync();
        }

        public OverviewCalendarBuilder Builder(bool switchOn)
        {
            var textEntries = new Mock<ICalendarTextEntryService>();
            textEntries.Setup(s => s.GetOverviewNotesForCompanyAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
                .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), string> { [(1, D)] = "Desk note" });
            textEntries.Setup(s => s.GetForUsersAndDateRangeWithTypeAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
                .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>>());
            var feature = new Mock<IAnnotationFeature>();
            feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(switchOn);
            return new OverviewCalendarBuilder(Db, textEntries.Object, Mock.Of<ICompanyLocalizationService>(), Localizer(), feature.Object);
        }

        public static AppUser User(int id) => new()
        {
            Id = id, CompanyId = Desk, Email = $"u{id}@test.com", DisplayName = $"User {id}", Role = UserRole.Employee,
            IsActive = true, AccountType = AccountType.Standard
        };

        public int Seed(int user, string text, int desk, DateOnly? date = null, CalendarTextEntryType type = CalendarTextEntryType.OverviewNote)
        {
            var entry = new CalendarTextEntry
            {
                UserId = user, Date = date ?? D, Text = text, CompanyId = desk, CreatedByUserId = 9, EntryType = type,
                CreatedAt = DateTime.UtcNow
            };
            Db.CalendarTextEntries.Add(entry);
            Db.SaveChanges();
            return entry.Id;
        }
    }

    [Fact]
    public async Task Overview_WithTheSwitchOn_TheNoteCellNamesTheNote()
    {
        await using var f = new OverviewFixture();
        await f.InitAsync();
        var id = f.Seed(1, "Desk note", OverviewFixture.Desk);
        f.Seed(1, "Another desk's note", 6, D.AddDays(1));

        var vm = await f.Builder(true).BuildAsync(OverviewFixture.Desk, new[] { OverviewFixture.User(1) }, D, D.AddDays(6), "week", canEditNotes: true);

        var cell = vm.Rows[0].Cells[D];
        cell.Note.Should().Be("Desk note");
        cell.NoteId.Should().Be(id);
        vm.Rows[0].Cells[D.AddDays(1)].Note.Should().BeNull("another desk's note is not this desk's");
        vm.Rows[0].Cells[D.AddDays(1)].NoteId.Should().Be(0);
    }

    [Fact]
    public async Task Overview_WithTheSwitchOn_ATeamDesksNote_IsNamedToo()
    {
        await using var f = new OverviewFixture();
        await f.InitAsync();
        var id = f.Seed(1, "Desk note", 7);   // the desk the Team page displays is not the caller's active desk

        var vm = await f.Builder(true).BuildAsync(7, new[] { OverviewFixture.User(1) }, D, D.AddDays(6), "week", canEditNotes: false);

        vm.Rows[0].Cells[D].NoteId.Should().Be(id);
    }

    [Fact]
    public async Task Overview_WithTheSwitchOff_NoIdIsRead_TodaysModel()
    {
        await using var f = new OverviewFixture();
        await f.InitAsync();
        f.Seed(1, "Desk note", OverviewFixture.Desk);

        var vm = await f.Builder(false).BuildAsync(OverviewFixture.Desk, new[] { OverviewFixture.User(1) }, D, D.AddDays(6), "week", canEditNotes: true);

        vm.Rows[0].Cells[D].Note.Should().Be("Desk note", "the service read of today");
        vm.Rows[0].Cells[D].NoteId.Should().Be(0, "no id with the switch off");
    }

    // ---- By Shift -------------------------------------------------------------------------------------------------------------------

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

    private static (List<ShiftInstance> Instances, List<ShiftAssignment> Assignments) TwoAssigned(int bobAssignmentId = 2)
    {
        var type = new ShiftType { Id = 1, Key = "MORNING", Start = new TimeOnly(7, 0), End = new TimeOnly(15, 0) };
        var instance = new ShiftInstance { Id = 1000, ShiftTypeId = 1, ShiftType = type, WorkDate = D, StaffingRequired = 2 };
        var assignments = new List<ShiftAssignment>
        {
            new() { Id = 1, ShiftInstanceId = 1000, ShiftInstance = instance, UserId = 10, User = new AppUser { Id = 10, DisplayName = "Alice" } },
            new() { Id = bobAssignmentId, ShiftInstanceId = 1000, ShiftInstance = instance, UserId = 11, User = new AppUser { Id = 11, DisplayName = "Bob" } }
        };
        return (new List<ShiftInstance> { instance }, assignments);
    }

    [Fact]
    public async Task ByShift_EachHoldersNote_IsNamed_InTheOrderOfTheAggregatedText()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var (instances, assignments) = TwoAssigned();
        var page = ShiftsPage(f);
        page.OverviewNoteIds = Ids((10, 901), (11, 902));

        var cells = page.BuildCellsForShiftType(1, instances, assignments, NoTexts, Notes((10, "note A"), (11, "note B")));

        var overlay = cells[D].Overlay!;
        overlay.HasOverviewNote.Should().BeTrue();
        overlay.OverviewNoteText.Should().Be("note A\nnote B", "the aggregated text is what it always was");
        overlay.OverviewNoteTexts.Should().Equal("note A", "note B");
        overlay.OverviewNoteIds.Should().Equal(new[] { 901, 902 }, "OverviewNoteIds[i] is the note OverviewNoteTexts[i] shows");
        overlay.OverviewNoteScopeKeys.Should().BeEmpty("the grid's own scope applies on a Shifts calendar");
    }

    [Fact]
    public async Task ByShift_AHolderStagedInADraftOnly_HasNoDetails_TheNoteStaysPlain()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var (instances, assignments) = TwoAssigned(bobAssignmentId: -7);   // Bob: a synthetic row of the viewer's draft
        var page = ShiftsPage(f);
        page.OverviewNoteIds = Ids((10, 901), (11, 902));

        var overlay = page.BuildCellsForShiftType(1, instances, assignments, NoTexts, Notes((10, "note A"), (11, "note B")))[D].Overlay!;

        overlay.OverviewNoteTexts.Should().Equal("note A", "note B");
        overlay.OverviewNoteIds.Should().Equal(new[] { 901, 0 }, "the note endpoint answers for a LIVE assignment only");
    }

    [Fact]
    public async Task ByShift_WithoutKnownIds_TheTextIsAsBefore_AndTheIdsAreZero()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var (instances, assignments) = TwoAssigned();

        var overlay = ShiftsPage(f).BuildCellsForShiftType(1, instances, assignments, NoTexts, Notes((10, "note A")))[D].Overlay!;

        overlay.OverviewNoteText.Should().Be("note A");
        overlay.OverviewNoteIds.Should().OnlyContain(i => i == 0);
    }

    // ---- By Person ---------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ShiftsByPerson_TheOverviewNoteChip_NamesItsNote()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var (instances, assignments) = TwoAssigned();
        var page = ShiftsPage(f);
        page.OverviewNoteIds = Ids((10, 901));

        var cells = page.BuildCellsForUser(10, instances, assignments,
            new Dictionary<(int UserId, DateOnly Date), FyiOverlayData>(), new Dictionary<int, string> { [1] = "Morning" },
            NoTexts, Notes((10, "note A")));

        var chip = cells[D].Assignments.Single(a => a.Role == "overview-note");
        chip.Name.Should().Be("note A");
        chip.Id.Should().Be(0, "never removable");
        chip.OverviewNoteId.Should().Be(901);
    }

    [Fact]
    public async Task ChoresByPerson_TheOverviewNoteChip_NamesItsNote()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var page = new ChoresModel(
            db: f.Db, choreService: Mock.Of<IChoreService>(), choreTypeService: Mock.Of<IChoreTypeService>(),
            choreCategoryService: Mock.Of<IChoreCategoryService>(), grantService: Mock.Of<IGrantService>(),
            companyContext: Mock.Of<ICompanyContext>(), localizer: Localizer(), logger: NullLogger<ChoresModel>.Instance,
            textEntryService: Mock.Of<ICalendarTextEntryService>(), calendarService: Mock.Of<IShiftCalendarService>(),
            justiceService: Mock.Of<IJusticeService>(), draftChoreService: Mock.Of<IDraftChoreService>(),
            draftLifecycle: Mock.Of<IDraftLifecycle>())
        {
            StartDate = D,
            EndDate = D
        };
        page.PageContext = new PageContext { HttpContext = new DefaultHttpContext() };
        page.OverviewNoteIds = Ids((10, 901));

        var cells = page.BuildCellsForUser(10, new List<Chore>(),
            new Dictionary<(int UserId, DateOnly Date), FyiOverlayData>(), NoTexts, Notes((10, "note A")),
            new Dictionary<(int UserId, DateOnly Date), List<ChoresModel.HomeShiftItem>>(), isHebrew: false);

        cells[D].Assignments.Single(a => a.Role == "overview-note").OverviewNoteId.Should().Be(901);
    }

    // ---- On-Call -------------------------------------------------------------------------------------------------------------------------

    private static OnCallModel OnCallPage(SqliteDbContextFixture f) => new(
        db: f.Db, onDutyService: Mock.Of<IOnDutyService>(), grantService: Mock.Of<IGrantService>(),
        companyContext: Mock.Of<ICompanyContext>(), localizer: Localizer(), logger: NullLogger<OnCallModel>.Instance,
        textEntryService: Mock.Of<ICalendarTextEntryService>(), justiceService: Mock.Of<IJusticeService>(),
        draftDutyService: Mock.Of<IDraftDutyService>(), draftLifecycle: Mock.Of<IDraftLifecycle>())
    {
        StartDate = D,
        EndDate = D
    };

    private static List<OnDuty> TwoHolders(int secondDutyId = 2) => new()
    {
        new() { Id = 1, UserId = 7, Type = OnDutyType.Hakam, Date = D, User = new AppUser { Id = 7, DisplayName = "Dana" } },
        new() { Id = secondDutyId, UserId = 8, Type = OnDutyType.Hakam, Date = D, User = new AppUser { Id = 8, DisplayName = "Eli" } }
    };

    [Fact]
    public async Task OnCall_EachHoldersNote_IsNamed()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var page = OnCallPage(f);
        page.OverviewNoteIds = Ids((7, 801), (8, 802));

        var overlay = page.BuildCellsForDutyType((int)OnDutyType.Hakam, TwoHolders(), NoTexts, Notes((7, "note A"), (8, "note B")))[D].Overlay!;

        overlay.OverviewNoteText.Should().Be("note A\nnote B");
        overlay.OverviewNoteTexts.Should().Equal("note A", "note B");
        overlay.OverviewNoteIds.Should().Equal(new[] { 801, 802 });
        overlay.OverviewNoteScopeKeys.Should().BeEmpty("one area: the grid's own scope");
    }

    [Fact]
    public async Task OnCall_AllAreas_EachNoteOpensUnderItsHoldersArea_OnlyWhereTheViewerMayOpenIt()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var page = OnCallPage(f);
        page.OverviewNoteIds = Ids((7, 801), (8, 802));
        var scopes = new Dictionary<int, string> { [7] = "onduty:2" };   // Eli's area is one the viewer cannot open

        var overlay = page.BuildCellsForDutyType((int)OnDutyType.Hakam, TwoHolders(), NoTexts,
            Notes((7, "note A"), (8, "note B")), scopes)[D].Overlay!;

        overlay.OverviewNoteTexts.Should().Equal("note A", "note B");
        overlay.OverviewNoteIds.Should().Equal(new[] { 801, 0 }, "a holder without a viewable area stays plain text");
        overlay.OverviewNoteScopeKeys.Should().Equal("onduty:2", null);
    }

    [Fact]
    public async Task OnCall_AHolderStagedInADraftOnly_HasNoDetails()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var page = OnCallPage(f);
        page.OverviewNoteIds = Ids((7, 801), (8, 802));

        var overlay = page.BuildCellsForDutyType((int)OnDutyType.Hakam, TwoHolders(secondDutyId: 0), NoTexts,
            Notes((7, "note A"), (8, "note B")))[D].Overlay!;

        overlay.OverviewNoteIds.Should().Equal(new[] { 801, 0 }, "a staged draft duty (Id 0) is no row of the calendar");
    }
}
