using System.Net;
using System.Text.RegularExpressions;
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
using ShiftManager.ViewComponents;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// EVT-02 (D27; spec 9 "don't obscure assignment identity further"; R-SYNC-2, R-SYNC-3, R-SYNC-8; AC 9): the read-only
/// context badges of the Shifts By Person and Chores grids keep the assignment's identity and open its details.
///
/// <para><b>Switch on.</b> A typed chore's badge on Shifts By Person is named "{Type} · {Title}" (the times, when it has
/// them, stay after the title) and carries its full name as the tooltip, so a title the 100 px column cuts with an
/// ellipsis stays readable; an untyped chore shows its title. Every context badge (a chore or a duty on Shifts, a shift
/// commitment, a HOME row or a duty on Chores) stays non-removable (<c>Id</c> 0) and says what it IS
/// (<see cref="ExcelCalendarAssignment.DetailsType"/>), so a click on its body opens EVT-04's details for the cell
/// (type, user, date). The shift commitment on Chores keeps its name and times. A badge only ever names the assignment:
/// never the assignment's note, never another molecule's chore (EVT-01).</para>
///
/// <para><b>Switch off.</b> Names, tooltips and markup are exactly what they were: the typed chore badge shows the type
/// name alone, no badge has a tooltip, and the details attributes — which the page builders set whatever the switch
/// says — are not rendered (they are written only with the switch on, pinned by <c>CalendarGridSwitchOffPinTests</c>).</para>
///
/// <para>The service half runs on real SQLite over the FND-01 two-Project world; the page half runs the real Shifts
/// and Chores builders; the render half writes the real <c>_CalendarRow.cshtml</c>.</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ContextBadgeIdentityTests : IDisposable
{
    private const string Dot = " · ";
    private const string KitchenColor = "#F0C14B";
    private const int KitchenType = 11;
    private const int SecretType = 12;
    private static readonly DateOnly D = W.D;

    private readonly RazorPartialRenderer _renderer;
    private readonly W _world = W.Create();
    private readonly List<IDisposable> _disposables = new();

    public ContextBadgeIdentityTests(RazorPartialRenderer renderer)
    {
        _renderer = renderer;
        _world.Db.ChoreTypes.AddRange(
            new ChoreType { Id = KitchenType, MoleculeId = W.Molecule1, Name = "kitchen", DisplayName = "Kitchen", Color = KitchenColor, CreatedByUserId = W.Owner },
            new ChoreType { Id = SecretType, MoleculeId = W.Molecule2, Name = "secret", DisplayName = "Vault", Color = "#112233", CreatedByUserId = W.Owner });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    public void Dispose()
    {
        foreach (var d in _disposables) d.Dispose();
        _world.Dispose();
    }

    // ---- fixtures --------------------------------------------------------------------------------------------------

    private static IAnnotationFeature Switch(bool on) =>
        Mock.Of<IAnnotationFeature>(f => f.IsEnabledAsync() == Task.FromResult(on));

    private static Mock<ICompanyLocalizationService> Names()
    {
        var names = new Mock<ICompanyLocalizationService>();
        names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        return names;
    }

    private ShiftCalendarService Service(bool switchOn)
    {
        var db = _world.ContextFor(W.Desk1);
        _disposables.Add(db);
        return new ShiftCalendarService(db, NullLogger<ShiftCalendarService>.Instance, Mock.Of<ICompanyCacheService>(),
            Names().Object, Switch(switchOn));
    }

    private void AddChore(string title, int? typeId = KitchenType, int moleculeId = W.Molecule1, int userId = W.Alice,
        TimeOnly? start = null, TimeOnly? end = null, string? notes = null)
    {
        _world.Db.Chores.Add(new Chore
        {
            CompanyId = W.Desk1, MoleculeId = moleculeId, ChoreTypeId = typeId, UserId = userId, Date = D, Title = title,
            StartTime = start, EndTime = end, Notes = notes, CreatedBy = W.Owner, CreatedAt = DateTime.UtcNow
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private void AddDuty(string? notes = null)
    {
        _world.Db.OnDuties.Add(new OnDuty { UserId = W.Alice, Date = D, Type = OnDutyType.Hakam, Notes = notes, CreatedBy = W.Owner });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private async Task<FyiOverlayData> OverlayOfAliceAsync(bool switchOn)
    {
        var overlays = await Service(switchOn).GetOverlaysAsync(W.Molecule1, D, D.AddDays(6));
        return overlays[(W.Alice, D)];
    }

    private static IEnumerable<string> AllTexts(FyiOverlayData data) =>
        data.ChoreItems.SelectMany(i => new[] { i.Name, i.Tooltip, i.Color }).OfType<string>()
            .Concat(data.OnDutyItems.SelectMany(i => new[] { i.Name, i.Tooltip, i.Color }).OfType<string>())
            .Concat(data.OtherShifts)
            .Concat(data.OtherShiftDetails?.SelectMany(s => new[] { s.Name, s.StartTime, s.EndTime }) ?? Enumerable.Empty<string>())
            .Append(data.DayAtLabel)
            .OfType<string>();

    // ---- the label: switch on ------------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_ATypedChore_IsNamedTypeDotTitle_WithItsFullNameAsTooltip_AndItsTypeColor()
    {
        AddChore("Night cleanup");

        var chore = (await OverlayOfAliceAsync(switchOn: true)).ChoreItems.Should().ContainSingle().Subject;

        chore.Name.Should().Be("Kitchen" + Dot + "Night cleanup");
        chore.Tooltip.Should().Be(chore.Name);
        chore.Color.Should().Be(KitchenColor);
    }

    [Fact]
    public async Task SwitchOn_ATimedTypedChore_KeepsItsTimesAfterTheTitle()
    {
        AddChore("Night cleanup", start: new TimeOnly(22, 0), end: new TimeOnly(23, 30));

        var chore = (await OverlayOfAliceAsync(switchOn: true)).ChoreItems.Should().ContainSingle().Subject;

        chore.Name.Should().Be("Kitchen" + Dot + "Night cleanup 22:00-23:30");
        chore.Tooltip.Should().Be(chore.Name);
    }

    [Fact]
    public async Task SwitchOn_AnUntypedChore_KeepsItsTitle_AndTheTitleIsItsTooltipToo()
    {
        AddChore("Mop the hall", typeId: null);

        var chore = (await OverlayOfAliceAsync(switchOn: true)).ChoreItems.Should().ContainSingle().Subject;

        chore.Name.Should().Be("Mop the hall");
        chore.Tooltip.Should().Be("Mop the hall");
        chore.Color.Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SwitchOn_ATypedChoreWithoutAUsableTitle_ShowsTheTypeAlone_NoDanglingSeparator(string title)
    {
        AddChore(title);

        var chore = (await OverlayOfAliceAsync(switchOn: true)).ChoreItems.Should().ContainSingle().Subject;

        chore.Name.Should().Be("Kitchen");
        chore.Tooltip.Should().Be("Kitchen");
    }

    [Fact]
    public async Task SwitchOn_HebrewTypeAndTitle_AreShownWhole()
    {
        var type = _world.Db.ChoreTypes.Single(t => t.Id == KitchenType);
        type.DisplayName = "מטבח";
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        AddChore("ניקיון לילה");

        var chore = (await OverlayOfAliceAsync(switchOn: true)).ChoreItems.Should().ContainSingle().Subject;

        chore.Name.Should().Be("מטבח" + Dot + "ניקיון לילה");
        chore.Tooltip.Should().Be(chore.Name);
    }

    [Fact]
    public async Task SwitchOn_AVeryLongTitle_IsNotCutByTheServer_TheTooltipCarriesAllOfIt()
    {
        var title = new string('x', 200);
        AddChore(title);

        var chore = (await OverlayOfAliceAsync(switchOn: true)).ChoreItems.Should().ContainSingle().Subject;

        chore.Name.Should().Be("Kitchen" + Dot + title, "the column's ellipsis cuts the text on screen, never the data");
        chore.Tooltip.Should().Be(chore.Name);
    }

    [Fact]
    public async Task SwitchOn_SeveralChoresOfOneDay_EachKeepsItsOwnTitle()
    {
        AddChore("Night cleanup");
        AddChore("Dishes");
        AddChore("Garbage", typeId: null);

        var chores = (await OverlayOfAliceAsync(switchOn: true)).ChoreItems;

        chores.Select(c => c.Name).Should().BeEquivalentTo(
            "Kitchen" + Dot + "Night cleanup", "Kitchen" + Dot + "Dishes", "Garbage");
    }

    // ---- the label: switch off -----------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOff_ATypedChore_ShowsTheTypeNameAlone_AsBefore_WithNoTooltip()
    {
        AddChore("Night cleanup");

        var chore = (await OverlayOfAliceAsync(switchOn: false)).ChoreItems.Should().ContainSingle().Subject;

        chore.Name.Should().Be("Kitchen");
        chore.Tooltip.Should().BeNull();
        chore.Color.Should().Be(KitchenColor);
    }

    [Fact]
    public async Task SwitchOff_ATimedUntypedChore_IsTitleAndTimes_AsBefore_WithNoTooltip()
    {
        AddChore("Mop", typeId: null, start: new TimeOnly(9, 0), end: new TimeOnly(10, 0));

        var chore = (await OverlayOfAliceAsync(switchOn: false)).ChoreItems.Should().ContainSingle().Subject;

        chore.Name.Should().Be("Mop 09:00-10:00");
        chore.Tooltip.Should().BeNull();
    }

    // ---- what a badge never carries ------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABadge_NeverCarriesTheAssignmentsNote(bool switchOn)
    {
        // R-SYNC-8: badges never import annotation text. The notes of the chore, the duty and the shift stay in details.
        AddChore("Night cleanup", notes: "CHORE-NOTE-9f3");
        AddDuty(notes: "DUTY-NOTE-9f3");
        _world.AddAssignment(W.AlhutMorning, D, W.Desk1, W.Alice);
        var assignment = _world.Db.ShiftAssignments.Single(a => a.UserId == W.Alice);
        assignment.Note = "SHIFT-NOTE-9f3";
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();

        var texts = AllTexts(await OverlayOfAliceAsync(switchOn)).ToList();

        texts.Should().NotBeEmpty();
        texts.Should().OnlyContain(t => !t.Contains("-NOTE-9f3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SwitchOn_AnotherMoleculesTypedChore_IsNotIdentifiableOnThisMolecule()
    {
        // The chore is stamped for molecule 2 with a molecule-2 type: neither its type nor its title may leak into
        // any badge of molecule 1, for anyone (D27, AC 9; EVT-01 keeps it out of the overlay data itself).
        AddChore("Vault inventory", typeId: SecretType, moleculeId: W.Molecule2);
        AddChore("Night cleanup");

        var overlays = await Service(switchOn: true).GetOverlaysAsync(W.Molecule1, D, D.AddDays(6));

        var texts = overlays.Values.SelectMany(AllTexts).ToList();
        texts.Should().Contain(t => t.Contains("Night cleanup", StringComparison.Ordinal), "the molecule's own chore keeps its identity");
        texts.Should().OnlyContain(t => !t.Contains("Vault", StringComparison.Ordinal) && !t.Contains("112233", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SwitchOn_OnDutyBadges_AreNamedAsBefore_WithNoTooltip()
    {
        AddDuty();

        var duty = (await OverlayOfAliceAsync(switchOn: true)).OnDutyItems.Should().ContainSingle().Subject;

        duty.Name.Should().Be("חק\"מ");
        duty.Tooltip.Should().BeNull();
    }

    // ---- Shifts By Person: the page builder ------------------------------------------------------------------------------

    private ShiftsModel ShiftsPage(bool switchOn)
    {
        var db = _world.ContextFor(W.Desk1);
        _disposables.Add(db);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var names = Names();
        var textEntries = new Mock<ICalendarTextEntryService>();
        textEntries.Setup(t => t.GetForUsersAndDateRangeWithTypeAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>>());
        var categories = new Mock<IShiftCategoryService>();
        categories.Setup(c => c.GetCategoriesForMoleculeAsync(It.IsAny<int>(), It.IsAny<bool>()))
            .ReturnsAsync(new List<ShiftCategory>());

        var model = new ShiftsModel(
            db: db,
            calendarService: new ShiftCalendarService(db, NullLogger<ShiftCalendarService>.Instance,
                Mock.Of<ICompanyCacheService>(), names.Object, Switch(switchOn)),
            grantService: Mock.Of<IGrantService>(),
            localizer: localizer.Object,
            companyLocalizationService: names.Object,
            tenantResolver: new W.FixedTenant(W.Desk1),
            logger: NullLogger<ShiftsModel>.Instance,
            jobTypeService: Mock.Of<IJobTypeService>(),
            traineeService: Mock.Of<ITraineeService>(),
            choreTypeService: Mock.Of<IChoreTypeService>(),
            textEntryService: textEntries.Object,
            dayNoteService: Mock.Of<ICalendarDayNoteService>(),
            justiceService: Mock.Of<IJusticeService>(),
            distributionListService: Mock.Of<IDistributionListService>(),
            categoryService: categories.Object,
            tabService: new ShiftTabService(db),
            draftService: Mock.Of<IDraftModeService>(),
            featureFlags: Mock.Of<IFeatureFlagService>());
        model.PageContext = new PageContext { HttpContext = new DefaultHttpContext() };
        model.MoleculeId = W.Molecule1;
        model.JobTypeId = W.Alhut;
        model.ViewMode = "week";
        model.StartDate = D;
        model.EndDate = D.AddDays(6);
        return model;
    }

    private static ExcelCalendarRow AliceRow(ExcelCalendarTableViewModel grid) =>
        grid.Rows.First(r => r.Id == $"user-{W.Alice}");

    private async Task<(ShiftsModel Page, ExcelCalendarRow Row)> ByPersonAsync(bool switchOn)
    {
        var page = ShiftsPage(switchOn);
        await page.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);
        return (page, AliceRow(page.CalendarData));
    }

    private static List<ExcelCalendarAssignment> ChipsOfAlice(ExcelCalendarRow row) => row.Cells[D].Assignments;

    [Fact]
    public async Task ShiftsByPerson_SwitchOn_TheTypedChoreBadge_ShowsItsTitle_IsReadOnly_AndOpensDetails()
    {
        AddChore("Night cleanup");

        var (_, row) = await ByPersonAsync(switchOn: true);

        var badge = ChipsOfAlice(row).Should().ContainSingle(c => c.Name.Contains("Night cleanup", StringComparison.Ordinal)).Subject;
        badge.Name.Should().Be("Kitchen" + Dot + "Night cleanup");
        badge.AssignmentTooltip.Should().Be(badge.Name);
        badge.Id.Should().Be(0, "Id 0 means no remove control: a context badge is shown, never edited, here");
        badge.Role.Should().Be(KitchenColor);
        badge.DetailsType.Should().Be("chore", "a click on the body opens the chore details of this person and day");
        badge.IsBusyElsewhere.Should().BeFalse();
    }

    [Fact]
    public async Task ShiftsByPerson_SwitchOn_TheDutyBadge_OpensDetails_AndStaysReadOnly()
    {
        AddDuty();

        var (_, row) = await ByPersonAsync(switchOn: true);

        var badge = ChipsOfAlice(row).Should().ContainSingle(c => c.Name == "חק\"מ").Subject;
        badge.Id.Should().Be(0);
        badge.DetailsType.Should().Be("duty");
        badge.AssignmentTooltip.Should().BeNull();
    }

    [Fact]
    public async Task ShiftsByPerson_SwitchOn_AnotherMoleculesChore_HasNoBadgeAtAll()
    {
        AddChore("Vault inventory", typeId: SecretType, moleculeId: W.Molecule2);
        AddChore("Night cleanup");

        var (_, row) = await ByPersonAsync(switchOn: true);

        var chips = ChipsOfAlice(row);
        chips.Should().Contain(c => c.Name.Contains("Night cleanup", StringComparison.Ordinal));
        chips.Should().NotContain(c => c.Name.Contains("Vault", StringComparison.Ordinal)
            || c.AssignmentTooltip != null && c.AssignmentTooltip.Contains("Vault", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ShiftsByPerson_SwitchOff_TheTypedChoreBadge_IsTodays_TypeNameAlone_NoTooltip()
    {
        AddChore("Night cleanup");

        var (_, row) = await ByPersonAsync(switchOn: false);

        var badge = ChipsOfAlice(row).Should().ContainSingle(c => c.Id == 0 && c.Role == KitchenColor).Subject;
        badge.Name.Should().Be("Kitchen");
        badge.AssignmentTooltip.Should().BeNull();
    }

    [Fact]
    public async Task ShiftsByPerson_SwitchOn_EveryBadgeResolvesToDetails_OfTheSameIdentityItShows()
    {
        // The click path end to end on the server: the badge's (type, user, date) is what EVT-04's endpoint resolves,
        // and what comes back is the very assignment the badge names.
        AddChore("Night cleanup", notes: "bring gloves");
        AddDuty(notes: "on rotation");
        var (_, row) = await ByPersonAsync(switchOn: true);
        var badges = ChipsOfAlice(row).Where(c => c.Id == 0 && c.DetailsType != null).ToList();
        badges.Select(b => b.DetailsType).Should().BeEquivalentTo(new[] { "chore", "duty" });

        using var caller = _world.As(W.Owner);
        var ctx = await W.Resolver(caller).ResolveAsync("shifts:1:1", caller.UserId);
        ctx.CanView.Should().BeTrue();
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var details = new AssignmentDetailsService(caller.Db, W.Validator(caller.Db), caller.Tenant, Names().Object, localizer.Object);

        var chore = badges.Single(b => b.DetailsType == "chore");
        var choreResult = await details.GetAsync("chore", null, W.Alice, D, ctx);
        choreResult.Status.Should().Be(AssignmentDetailsStatus.Ok);
        var item = choreResult.Items.Should().ContainSingle().Subject;
        item.Title.Should().Be("Night cleanup");
        item.TypeName.Should().Be("Kitchen");
        item.Note.Should().Be("bring gloves", "the note lives in the details, never in the badge");
        chore.Name.Should().Be(item.TypeName + Dot + item.Title, "the badge says exactly what its details say");

        var dutyResult = await details.GetAsync("duty", null, W.Alice, D, ctx);
        dutyResult.Status.Should().Be(AssignmentDetailsStatus.Ok);
        dutyResult.Items.Should().ContainSingle().Which.Note.Should().Be("on rotation");
    }

    // ---- Chores: the page builder ------------------------------------------------------------------------------------------

    private async Task<List<ExcelCalendarAssignment>> ChoresCellAsync(FyiOverlayData overlay,
        Dictionary<(int UserId, DateOnly Date), List<ChoresModel.HomeShiftItem>> homeShifts)
    {
        await using var connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "Area", DisplayName = "Area" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "Mol", Type = MoleculeType.Workforce });
        db.Companies.Add(new Company { Id = 1, MoleculeId = 1, Name = "Co", DisplayName = "Co" });
        db.Users.Add(new AppUser { Id = 1, Email = "a@test.com", DisplayName = "UserA", CompanyId = 1, IsActive = true,
            AccountType = AccountType.Standard, Role = UserRole.Employee, DoesChores = true });
        await db.SaveChangesAsync();

        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var page = new ChoresModel(
            db: db,
            choreService: Mock.Of<IChoreService>(),
            choreTypeService: Mock.Of<IChoreTypeService>(),
            choreCategoryService: new ChoreCategoryService(db),
            grantService: Mock.Of<IGrantService>(),
            companyContext: Mock.Of<ICompanyContext>(),
            localizer: localizer.Object,
            logger: NullLogger<ChoresModel>.Instance,
            textEntryService: Mock.Of<ICalendarTextEntryService>(),
            calendarService: Mock.Of<IShiftCalendarService>(),
            justiceService: Mock.Of<IJusticeService>(),
            draftChoreService: Mock.Of<IDraftChoreService>(),
            draftLifecycle: Mock.Of<IDraftLifecycle>())
        {
            StartDate = D,
            EndDate = D
        };
        page.PageContext = new PageContext { HttpContext = new DefaultHttpContext() };

        var users = new List<AppUser> { new() { Id = 1, DisplayName = "UserA", CompanyId = 1 } };
        var overlays = new Dictionary<(int UserId, DateOnly Date), FyiOverlayData> { [(1, D)] = overlay };
        var (rows, _) = await page.BuildChoreCategoryGroupedRowsAsync(
            users, 1, new List<Chore>(), overlays,
            new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>>(),
            new Dictionary<(int UserId, DateOnly Date), string>(),
            homeShifts,
            isHebrew: false);
        return rows.Single(r => r.Id == "user-1").Cells[D].Assignments;
    }

    private static FyiOverlayData ChoresOverlay() =>
        new(false, new List<FyiOverlayItem>(), new List<FyiOverlayItem> { new("Hakam", "#336699") },
            new List<string> { "party shift" }, null,
            new List<OverlayShiftItem> { new("party shift", "20:00", "02:00", false) });

    [Fact]
    public async Task Chores_TheShiftCommitment_KeepsItsNameAndTimes_AndOpensShiftDetails()
    {
        var chips = await ChoresCellAsync(ChoresOverlay(), new());

        var commitment = chips.Should().ContainSingle(c => c.IsCommitment).Subject;
        commitment.Name.Should().Be("party shift");
        commitment.SubLabel.Should().Be("20:00–02:00");
        commitment.AssignmentTooltip.Should().Be("party shift 20:00–02:00");
        commitment.Id.Should().Be(0, "a commitment is shown, never removed, on the Chores grid");
        commitment.DetailsType.Should().Be("shift");
    }

    [Fact]
    public async Task Chores_TheDutyBadge_OpensDutyDetails_AndStaysReadOnly()
    {
        var chips = await ChoresCellAsync(ChoresOverlay(), new());

        var duty = chips.Should().ContainSingle(c => c.Name == "Hakam").Subject;
        duty.Id.Should().Be(0);
        duty.DetailsType.Should().Be("duty");
    }

    [Fact]
    public async Task Chores_TheHomeRow_OpensShiftDetails_AndStaysReadOnly()
    {
        var home = new Dictionary<(int UserId, DateOnly Date), List<ChoresModel.HomeShiftItem>>
        {
            [(1, D)] = new() { new ChoresModel.HomeShiftItem("Home", "00:00", "23:59", null, null) }
        };

        var chips = await ChoresCellAsync(ChoresOverlay(), home);

        var chip = chips.Should().ContainSingle(c => c.IsHome).Subject;
        chip.Id.Should().Be(0);
        chip.DetailsType.Should().Be("shift");
    }

    [Fact]
    public async Task Chores_EveryContextBadge_IsReadOnly_AndNamesWhatItIs()
    {
        var home = new Dictionary<(int UserId, DateOnly Date), List<ChoresModel.HomeShiftItem>>
        {
            [(1, D)] = new() { new ChoresModel.HomeShiftItem("Home", "00:00", "23:59", null, null) }
        };

        var chips = await ChoresCellAsync(ChoresOverlay(), home);

        chips.Should().HaveCount(3, "the HOME row, the duty and the commitment");
        chips.Should().OnlyContain(c => c.Id == 0 && c.DetailsType != null);
    }

    // ---- the grid: what the row partial writes -----------------------------------------------------------------------------

    private static ExcelCalendarRowViewModel RowModel(ExcelCalendarRow row, bool annotationsEnabled) => new()
    {
        Row = row,
        Days = Enumerable.Range(0, 7).Select(i => D.AddDays(i)).ToList(),
        Today = new DateOnly(2098, 1, 1),
        IsReadOnly = false,
        HasShiftCount = false,
        RowIndex = 2,
        AnnotationsEnabled = annotationsEnabled
    };

    private static string Decoded(string html) => WebUtility.HtmlDecode(html);

    private static List<string> ChipHtmlOf(string html) =>
        Regex.Matches(html, "<div class=\"excel-calendar__assignment[ \"].*?</div>", RegexOptions.Singleline)
            .Select(m => m.Value).ToList();

    [Fact]
    public async Task Render_SwitchOn_TheTypedChoreBadge_WritesTitleTooltipAndDetailsType_NoRemoveControl()
    {
        AddChore("Night cleanup");
        var (_, row) = await ByPersonAsync(switchOn: true);

        var html = Decoded(await _renderer.RenderAsync(
            "~/Pages/Shared/Components/ExcelCalendarTable/_CalendarRow.cshtml", RowModel(row, annotationsEnabled: true)));

        var badge = ChipHtmlOf(html).Should().ContainSingle(c => c.Contains("Night cleanup", StringComparison.Ordinal)).Subject;
        badge.Should().Contain("title=\"Kitchen" + Dot + "Night cleanup\"");
        badge.Should().Contain("data-assignment-id=\"0\"");
        badge.Should().Contain("data-details-type=\"chore\"");
        badge.Should().NotContain("data-details-id");
        badge.Should().NotContain("excel-calendar__remove-btn", "a context badge never offers the x");
    }

    [Fact]
    public async Task Render_SwitchOff_TheTypedChoreBadge_WritesNeitherTooltipNorDetailsAttributes()
    {
        AddChore("Night cleanup");
        var (_, row) = await ByPersonAsync(switchOn: false);

        var html = Decoded(await _renderer.RenderAsync(
            "~/Pages/Shared/Components/ExcelCalendarTable/_CalendarRow.cshtml", RowModel(row, annotationsEnabled: false)));

        var badge = ChipHtmlOf(html).Should().ContainSingle(c => c.Contains("data-role-color=\"" + KitchenColor + "\"", StringComparison.Ordinal)).Subject;
        badge.Should().Contain(">Kitchen<");
        badge.Should().NotContain("title=");
        badge.Should().NotContain("data-details");
        html.Should().NotContain("Night cleanup", "with the switch off the title never reaches the badge");
    }

    [Fact]
    public async Task Render_SwitchOff_TheDetailsTypesTheBuildersSet_ChangeNoByteOfTheRow()
    {
        AddChore("Night cleanup");
        AddDuty();
        var (_, tagged) = await ByPersonAsync(switchOn: false);
        var (_, untagged) = await ByPersonAsync(switchOn: false);
        foreach (var chip in untagged.Cells.Values.SelectMany(c => c.Assignments))
            chip.DetailsType = null;

        var withTags = await _renderer.RenderAsync(
            "~/Pages/Shared/Components/ExcelCalendarTable/_CalendarRow.cshtml", RowModel(tagged, annotationsEnabled: false));
        var withoutTags = await _renderer.RenderAsync(
            "~/Pages/Shared/Components/ExcelCalendarTable/_CalendarRow.cshtml", RowModel(untagged, annotationsEnabled: false));

        tagged.Cells.Values.SelectMany(c => c.Assignments).Should().Contain(c => c.DetailsType == "chore" || c.DetailsType == "duty",
            "the fixture must hold tagged badges for the comparison to mean something");
        withTags.Should().Be(withoutTags);
        withTags.Should().NotContain("data-details");
    }
}
