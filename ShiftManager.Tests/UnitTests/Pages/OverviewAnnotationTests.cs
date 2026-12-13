using System.Data.Common;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// OV-01: the annotation layer of the Overview calendar (05 §2.5; D17, D18, D21) — the REAL <see cref="OverviewModel"/>,
/// <see cref="OverviewCalendarBuilder"/>, <see cref="ExcelCalendarTableViewComponent"/>, <see cref="CalendarAnnotationGridBuilder"/>,
/// resolver, authorizer and <see cref="TeamProjectionRoster"/> over real SQLite:
/// <list type="bullet">
/// <item>the scope is the switcher-aware desk (<c>overview:{active desk}</c>), never the home-desk claim;</item>
/// <item>the rows are PersonDay anchors of the desk's people; a WriteOverviewNotes holder of the desk writes every one of them
/// and the date header (D21), a reader reads, a Trainee writes only their own day (R102);</item>
/// <item>the load is two annotation queries; with the switch off nothing is loaded and nothing changes;</item>
/// <item><c>SaveNote</c> with the switch on refuses to CREATE a legacy note (400 <c>LEGACY_WRITE_DISABLED</c>, no row) but still
/// edits and deletes an existing one; with the switch off it creates as before;</item>
/// <item>the chips of the page say what they are (their details open), and the details resolve for a person of the desk only.</item>
/// </list>
/// </summary>
public sealed class OverviewAnnotationTests : IAsyncLifetime
{
    private H _h = null!;
    private W World => _h.World;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static readonly CalendarRef Desk1 = CalendarRef.Overview(W.Desk1);
    private static readonly CalendarRef Desk2 = CalendarRef.Overview(W.Desk2);

    private static Mock<IAnnotationFeature> Switch(bool on)
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(on);
        return feature;
    }

    private static Mock<IStringLocalizer<SharedResources>> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return localizer;
    }

    private static ICompanyLocalizationService Names()
    {
        var names = new Mock<ICompanyLocalizationService>();
        names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        return names.Object;
    }

    private sealed class QueryCounter : DbCommandInterceptor
    {
        public int AnnotationQueries { get; private set; }

        private void Count(DbCommand command)
        {
            if (command.CommandText.Contains("CalendarFreeText", StringComparison.Ordinal)
                || command.CommandText.Contains("CalendarCellNote", StringComparison.Ordinal))
                AnnotationQueries++;
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Count(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count(command);
            return new ValueTask<InterceptionResult<DbDataReader>>(result);
        }
    }

    /// <summary>The Overview page of <paramref name="caller"/> as the app builds it: the real page model and builder, then the
    /// page's own configuration (the mode builder) handed to the grid, then the real grid component.</summary>
    private async Task<OverviewModel> PageAsync(W.Caller caller, bool switchOn = true, QueryCounter? counter = null,
        string? usersFilter = null)
    {
        var feature = Switch(switchOn);
        var localizer = Localizer();
        var builder = new OverviewCalendarBuilder(caller.Db, new CalendarTextEntryService(caller.Db), Names(), localizer.Object,
            feature.Object);
        var model = new OverviewModel(caller.Db, new CalendarTextEntryService(caller.Db), caller.Grants, Mock.Of<ICompanyContext>(),
            localizer.Object, Names(), caller.Tenant, Mock.Of<IAuditLogService>(), Mock.Of<ICalendarNotificationService>(),
            builder, NullLogger<OverviewModel>.Instance, feature.Object, W.Resolver(caller))
        {
            PageContext = new PageContext { HttpContext = caller.Http },
            Start = W.D.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ViewMode = "week",
            UsersFilter = usersFilter
        };
        (await model.OnGetAsync()).Should().BeOfType<PageResult>();

        // Overview.cshtml: the selector's configuration is also the grid's.
        var modeConfig = await new CalendarModeConfigBuilder(feature.Object, W.Resolver(caller), W.Authorizer(caller),
                W.Validator(caller.Db), new CalendarModePreferenceService(caller.Db, new W.FixedTime(W.D)), caller.Db,
                new W.FixedTime(W.D))
            .ForOverviewAsync(caller.Http.User, model.CompanyId, model.CanEnterTimeOff);
        if (modeConfig is not null)
            model.CalendarData.AnnotationConfig = modeConfig;

        var db = counter is null
            ? caller.Db
            : new AppDbContext(new DbContextOptionsBuilder<AppDbContext>(World.Options).AddInterceptors(counter).Options, caller.Tenant);
        var gridBuilder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(db, new W.FixedTime(W.D)), new W.FixedTime(W.D),
            teamRoster: new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)), db: caller.Db);
        var rowOrder = new Mock<ICalendarRowOrderService>();
        rowOrder.Setup(r => r.GetOrderMapAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new Dictionary<(string GroupId, string RowId), int>());
        var widths = new Mock<ICalendarColumnWidthService>();
        widths.Setup(w => w.GetWidthMapAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(new Dictionary<string, int>());
        var component = new ExcelCalendarTableViewComponent(rowOrder.Object, widths.Object, feature.Object, gridBuilder)
        {
            ViewEngine = Mock.Of<Microsoft.AspNetCore.Mvc.ViewEngines.ICompositeViewEngine>(),
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext
                {
                    HttpContext = caller.Http,
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
                }
            }
        };
        await component.InvokeAsync(model.CalendarData);
        if (counter is not null)
            db.Dispose();
        return model;
    }

    // ---- the scope: the switcher-aware desk ---------------------------------------------------------------------------------

    [Fact]
    public async Task TheGridsScope_IsTheActiveDesk_AndFollowsTheSwitcher()
    {
        await _h.SaveFreeTextAsync(H.Person(Desk1, W.Alice), "desk one text", 0, W.PEmployee);
        await _h.SaveFreeTextAsync(H.Person(Desk2, W.Bob), "desk two text", 0, W.POtherDeskDirector);

        using var home = World.As(W.POwner);
        var onHome = await PageAsync(home);
        using var switched = World.As(W.POwner, W.Desk2);
        var onSwitched = await PageAsync(switched);

        onHome.CompanyId.Should().Be(W.Desk1);
        onHome.CalendarData.AnnotationConfig!.ScopeKey.Should().Be("overview:1");
        onHome.CalendarData.AnnotationConfig.Enabled.Should().BeTrue();
        onHome.CalendarData.Annotations!.Cell(AnnotationAnchorKind.PersonDay, W.D, W.Alice)!.Preview.Should().Be("desk one text");
        onHome.CalendarData.Annotations.Cell(AnnotationAnchorKind.PersonDay, W.D, W.Bob).Should().BeNull("Bob is not a person of Desk1");

        onSwitched.CompanyId.Should().Be(W.Desk2, "the page shows the desk the switcher selected, not the home-desk claim");
        onSwitched.CalendarData.AnnotationConfig!.ScopeKey.Should().Be("overview:2");
        onSwitched.CalendarData.Annotations!.Cell(AnnotationAnchorKind.PersonDay, W.D, W.Bob)!.Preview.Should().Be("desk two text");
        onSwitched.CalendarData.Annotations.Cells.Keys.Should().NotContain(k => k.TargetId == W.Alice,
            "nothing of Desk1 is on Desk2's Overview");
    }

    [Fact]
    public async Task TheRows_ArePersonDayAnchorsOfTheDesksPeople_AndTheLoadIsTwoAnnotationQueries()
    {
        await _h.SaveFreeTextAsync(H.Person(Desk1, W.Alice), "Back after lunch", 0, W.PEmployee);
        await _h.CreateNoteAsync(H.Person(Desk1, W.Alice), "call her", W.PLead);
        await _h.SaveFreeTextAsync(H.Header(Desk1), "Desk day", 0, W.PEmployee);
        var counter = new QueryCounter();

        using var caller = World.As(W.PEmployee);
        var page = await PageAsync(caller, counter: counter);
        var grid = page.CalendarData.Annotations!;

        counter.AnnotationQueries.Should().Be(2, "one read of the free texts and one of the notes, whatever the grid's size");
        page.CalendarData.Rows.Should().NotBeEmpty();
        foreach (var row in page.CalendarData.Rows)
        {
            var userId = int.Parse(row.Id["user-".Length..], System.Globalization.CultureInfo.InvariantCulture);
            grid.Row(row.Id).Should().NotBeNull("every Overview row is a person of the desk");
            grid.Row(row.Id)!.Value.Kind.Should().Be(AnnotationAnchorKind.PersonDay);
            grid.Row(row.Id)!.Value.TargetId.Should().Be(userId);
        }
        var alice = grid.Cell(AnnotationAnchorKind.PersonDay, W.D, W.Alice)!;
        alice.Preview.Should().Be("Back after lunch");
        alice.NoteCount.Should().Be(1);
        grid.Cell(AnnotationAnchorKind.DateHeader, W.D, 0)!.Preview.Should().Be("Desk day");
    }

    [Fact]
    public async Task TheOverviewText_IsItsOwn_IndependentOfTheShiftsCalendarsText()
    {
        // AC 1, last clause: the desk's Overview header and the molecule's Shifts header are different calendars.
        await _h.SaveFreeTextAsync(H.Header(H.ShiftsM1), "shifts header", 0, W.PMoleculeAdmin);
        await _h.SaveFreeTextAsync(H.Person(H.ShiftsM1, W.Alice), "shifts person", 0, W.PMoleculeAdmin);
        await _h.SaveFreeTextAsync(H.Header(Desk1), "overview header", 0, W.PEmployee);

        using var caller = World.As(W.PEmployee);
        var grid = (await PageAsync(caller)).CalendarData.Annotations!;

        grid.Cell(AnnotationAnchorKind.DateHeader, W.D, 0)!.Preview.Should().Be("overview header");
        grid.Cell(AnnotationAnchorKind.PersonDay, W.D, W.Alice).Should().BeNull("the Shifts calendar's person text is not the Overview's");
    }

    // ---- who writes -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AWriteOverviewNotesHolderOfTheDesk_WritesEveryPersonDay_AndTheDateHeader()
    {
        using var caller = World.As(W.PEmployee);
        var page = await PageAsync(caller);
        var grid = page.CalendarData.Annotations!;

        page.CalendarData.AnnotationConfig!.FreeTextModeAvailable.Should().BeTrue();
        grid.HeaderWritable.Should().BeTrue("D21: an employee writes the date header of their desk (NT-65)");
        grid.Rows.Values.Should().OnlyContain(r => r.Writable, "D21: every person of the desk is writable for a note writer of the desk");
        grid.Row($"user-{W.Alice}")!.Value.Writable.Should().BeTrue();
    }

    [Fact]
    public async Task AReaderOfTheDesk_ReadsEverything_AndWritesNothing()
    {
        await _h.SaveFreeTextAsync(H.Person(Desk1, W.Alice), "readable", 0, W.PEmployee);
        World.RevokeAll(W.PTemplateless, "WriteOverviewNotes");

        using var caller = World.As(W.PTemplateless);
        var page = await PageAsync(caller);
        var grid = page.CalendarData.Annotations!;

        page.CanEditNotes.Should().BeFalse();
        page.CalendarData.AnnotationConfig!.FreeTextModeAvailable.Should().BeFalse();
        grid.HeaderWritable.Should().BeFalse();
        grid.Rows.Values.Should().OnlyContain(r => !r.Writable);
        grid.HasWritableRow.Should().BeFalse("no shared pencil for a reader");
        var view = grid.Cell(AnnotationAnchorKind.PersonDay, W.D, W.Alice)!;
        view.Preview.Should().Be("readable");
        view.CanWrite.Should().BeFalse();
        view.CanAddNote.Should().BeFalse();
    }

    [Fact]
    public async Task ATrainee_WritesOnlyTheirOwnDay()
    {
        using var caller = World.As(W.PTrainee);
        var grid = (await PageAsync(caller)).CalendarData.Annotations!;

        grid.Row($"user-{W.PTrainee}")!.Value.Writable.Should().BeTrue("R102: a trainee's own person-day");
        grid.Row($"user-{W.Alice}")!.Value.Writable.Should().BeFalse();
        grid.HeaderWritable.Should().BeFalse();
    }

    [Fact]
    public async Task TheInactiveFilter_ShowsTheDesksInactivePeople_WithTheirAnnotations_ToTheDesksOwnViewers()
    {
        // SEC-1: the Team projection is narrowed, the desk's own Overview is not.
        await _h.SaveFreeTextAsync(H.Person(Desk1, W.Ina), "inactive text", 0, W.PEmployee);

        using var caller = World.As(W.PEmployee);
        var page = await PageAsync(caller, usersFilter: "inactive");

        page.CalendarData.Rows.Select(r => r.Id).Should().Contain($"user-{W.Ina}");
        page.CalendarData.Annotations!.Cell(AnnotationAnchorKind.PersonDay, W.D, W.Ina)!.Preview.Should().Be("inactive text");
    }

    // ---- the switch ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WithTheSwitchOff_NothingIsLoaded_AndThePageIsTodays()
    {
        await _h.SaveFreeTextAsync(H.Person(Desk1, W.Alice), "hidden while off", 0, W.PEmployee);
        var counter = new QueryCounter();

        using var caller = World.As(W.PEmployee);
        var page = await PageAsync(caller, switchOn: false, counter);

        page.CalendarData.AnnotationConfig.Should().BeNull("the mode builder answers null while the switch is off");
        page.CalendarData.Annotations.Should().BeNull();
        page.CalendarData.LegacyNotesEnabled.Should().BeFalse();
        counter.AnnotationQueries.Should().Be(0);
        page.CalendarData.Rows.SelectMany(r => r.Cells.Values).SelectMany(c => c.Assignments)
            .Should().OnlyContain(a => a.DetailsType == null, "chips carry no identity while the switch is off");
    }

    // ---- SaveNote: no new legacy note with the switch on ----------------------------------------------------------------------

    private static OverviewModel SaveModel(W.Caller caller, bool switchOn)
    {
        var localizer = Localizer();
        return new OverviewModel(caller.Db, new CalendarTextEntryService(caller.Db), caller.Grants, Mock.Of<ICompanyContext>(),
            localizer.Object, Names(), caller.Tenant, Mock.Of<IAuditLogService>(), Mock.Of<ICalendarNotificationService>(),
            Mock.Of<IOverviewCalendarBuilder>(), NullLogger<OverviewModel>.Instance, Switch(switchOn).Object, W.Resolver(caller))
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
    }

    private async Task<JsonResult> SaveAsync(int userId, int target, string note, bool switchOn, int? switchedDesk = null)
    {
        using var caller = World.As(userId, switchedDesk);
        var result = await SaveModel(caller, switchOn).OnPostSaveNoteAsync(
            new OverviewModel.SaveNoteRequest { UserId = target, Date = W.D, Note = note });
        World.Db.ChangeTracker.Clear();
        return result.Should().BeOfType<JsonResult>().Subject;
    }

    private List<CalendarTextEntry> OverviewNotes() =>
        World.Db.CalendarTextEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.EntryType == CalendarTextEntryType.OverviewNote).ToList();

    private static string Json(JsonResult result) => System.Text.Json.JsonSerializer.Serialize(result.Value);

    [Fact]
    public async Task SaveNote_WithTheSwitchOn_RefusesToCreateALegacyNote_AndAddsNoRow()
    {
        var result = await SaveAsync(W.PEmployee, W.Alice, "a new legacy note", switchOn: true);

        result.StatusCode.Should().Be(400);
        Json(result).Should().Contain("LEGACY_WRITE_DISABLED");
        OverviewNotes().Should().BeEmpty("zero new CalendarTextEntries rows");
    }

    [Fact]
    public async Task SaveNote_WithTheSwitchOn_StillEditsAndDeletesAnExistingLegacyNote()
    {
        (await SaveAsync(W.PEmployee, W.Alice, "written before the switch", switchOn: false)).StatusCode.Should().BeNull();
        OverviewNotes().Should().ContainSingle();

        var edited = await SaveAsync(W.PEmployee, W.Alice, "edited after the switch", switchOn: true);

        edited.StatusCode.Should().BeNull("an existing legacy note is still editable (LEG-02 moves this UI)");
        Json(edited).Should().Contain("\"success\":true");
        OverviewNotes().Should().ContainSingle().Which.Text.Should().Be("edited after the switch");

        var deleted = await SaveAsync(W.PEmployee, W.Alice, "", switchOn: true);

        deleted.StatusCode.Should().BeNull();
        OverviewNotes().Should().BeEmpty("an empty text deletes the existing note, as before");
    }

    [Fact]
    public async Task SaveNote_WithTheSwitchOff_CreatesAsBefore()
    {
        var result = await SaveAsync(W.PEmployee, W.Alice, "today's behaviour", switchOn: false);

        result.StatusCode.Should().BeNull();
        Json(result).Should().Contain("\"success\":true");
        OverviewNotes().Should().ContainSingle().Which.Text.Should().Be("today's behaviour");
    }

    [Fact]
    public async Task SaveNote_WithTheSwitchOn_TheRefusalIsPerCell_AnotherPersonsNoteDoesNotOpenTheDoor()
    {
        (await SaveAsync(W.PEmployee, W.Alice, "alice's", switchOn: false)).StatusCode.Should().BeNull();

        var result = await SaveAsync(W.PEmployee, W.Carol, "carol has none", switchOn: true);

        result.StatusCode.Should().Be(400);
        OverviewNotes().Should().ContainSingle().Which.UserId.Should().Be(W.Alice);
    }

    // ---- chips: identity and details ------------------------------------------------------------------------------------------

    private void Chore(int userId, string title, string? notes)
    {
        World.Db.Chores.Add(new Chore
        {
            CompanyId = W.HomeDeskOf(userId), MoleculeId = W.Molecule1, UserId = userId, Date = W.D, Title = title, Notes = notes,
            CreatedBy = W.Owner, CreatedAt = DateTime.UtcNow
        });
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
    }

    private void Duty(int userId, string? notes)
    {
        World.Db.OnDuties.Add(new OnDuty { UserId = userId, Date = W.D, Type = OnDutyType.Hakam, Notes = notes, CreatedBy = W.Owner });
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
    }

    private async Task<AssignmentDetailsResult> DetailsAsync(int actor, string scope, string type, int? user, int? id = null,
        int? switchedDesk = null)
    {
        using var caller = World.As(actor, switchedDesk);
        var context = await W.Resolver(caller).ResolveAsync(scope, actor);
        var service = new AssignmentDetailsService(caller.Db, W.Validator(caller.Db), caller.Tenant, Names(), Localizer().Object);
        return await service.GetAsync(type, id, user, user.HasValue ? W.D : null, context);
    }

    [Fact]
    public async Task TheChipsOfThePage_SayWhatTheyAre_WithTheSwitchOn()
    {
        World.AddAssignment(W.AlhutMorning, W.D, W.Desk1, W.Alice);
        Chore(W.Alice, "Sweep", "the long corridor");
        Duty(W.Alice, "bring the phone");

        using var caller = World.As(W.PEmployee);
        var page = await PageAsync(caller);

        var chips = page.CalendarData.Rows.Single(r => r.Id == $"user-{W.Alice}").Cells[W.D].Assignments;
        chips.Select(c => (c.Role, c.DetailsType)).Should().BeEquivalentTo(new[]
        {
            ("shift", AssignmentDetailsTypes.Shift), ("chore", AssignmentDetailsTypes.Chore), ("duty", AssignmentDetailsTypes.Duty)
        });
        chips.Should().OnlyContain(c => c.Id == 0 && c.UserId == W.Alice, "an Overview chip is resolved by its cell (person, day)");
    }

    [Fact]
    public async Task TheDetails_OfAnOverviewChip_ResolveForAPersonOfTheActiveDesk()
    {
        World.AddAssignment(W.AlhutMorning, W.D, W.Desk1, W.Alice);
        Chore(W.Alice, "Sweep", "the long corridor");
        Duty(W.Alice, "bring the phone");

        var shift = await DetailsAsync(W.PEmployee, "overview:1", "shift", W.Alice);
        var chore = await DetailsAsync(W.PEmployee, "overview:1", "chore", W.Alice);
        var duty = await DetailsAsync(W.PEmployee, "overview:1", "duty", W.Alice);

        shift.Status.Should().Be(AssignmentDetailsStatus.Ok);
        shift.Items.Should().ContainSingle().Which.Anchor.Should().Be(H.Person(Desk1, W.Alice));
        // Fix round 1 (Important 1): the details of an Overview chip say what the cell already draws, never the note.
        shift.Items[0].Note.Should().BeNull();
        chore.Items.Should().ContainSingle().Which.Note.Should().BeNull();
        duty.Items.Should().ContainSingle().Which.Note.Should().BeNull();
    }

    [Fact]
    public async Task TheDetails_AreNotFound_ForAPersonOfAnotherDesk_ById_AndOnATeamProjection()
    {
        // Bob (Desk2) holds AlhutMorning on D (the world's seed); Alice gets a chore.
        Chore(W.Alice, "Sweep", "secret corridor");
        Chore(W.Bob, "Mop", "desk two chore");

        (await DetailsAsync(W.PEmployee, "overview:1", "shift", W.Bob)).Status.Should().Be(AssignmentDetailsStatus.NotFound,
            "Bob is not a person of Desk1's Overview");
        (await DetailsAsync(W.PEmployee, "overview:1", "chore", W.Bob)).Status.Should().Be(AssignmentDetailsStatus.NotFound);
        (await DetailsAsync(W.PEmployee, "overview:1", "chore", W.Mila)).Status.Should().Be(AssignmentDetailsStatus.NotFound,
            "a Mil account is on no Overview row");
        (await DetailsAsync(W.PEmployee, "overview:1", "chore", null, id: 1)).Status.Should().Be(AssignmentDetailsStatus.NotFound,
            "an Overview chip has no id of its own");

        // Desk1's Overview is a Team projection for the Desk2 director: Team chips are TM-01's — nothing is answered yet.
        using (var director = World.As(W.POtherDeskDirector))
        {
            (await W.Resolver(director).ResolveAsync("overview:1", W.POtherDeskDirector)).ReadOnlyReason
                .Should().Be(CalendarReadOnlyReason.TeamProjection);
        }
        (await DetailsAsync(W.POtherDeskDirector, "overview:1", "chore", W.Alice)).Status.Should().Be(AssignmentDetailsStatus.NotFound);
        // ...while their own desk answers.
        (await DetailsAsync(W.POtherDeskDirector, "overview:2", "chore", W.Bob)).Items.Should().ContainSingle()
            .Which.Title.Should().Be("Mop");
    }

    // ---- fix round 1, Important 1: the details never say more than the Overview cell draws ------------------------------------------

    [Fact]
    public async Task ATrainee_OpeningAChoreChipStampedByAnotherMolecule_GetsTheChipsName_NotItsNoteTypeTitleOrTimes()
    {
        // Alice (Desk1) has a chore another molecule's desk stamped (EVT-03 draws its chip on Desk1's Overview). The Chores
        // calendar of that molecule is not viewable for a Trainee of Desk1: nothing beyond the chip may come back.
        World.Db.ChoreTypes.Add(new ChoreType
        {
            Id = 77, MoleculeId = W.Molecule2, Name = "Kitchen", DisplayName = "Kitchen", NameEn = "Kitchen", NameHe = "מטבח",
            CreatedByUserId = W.Owner
        });
        World.Db.Chores.Add(new Chore
        {
            CompanyId = W.Desk3, MoleculeId = W.Molecule2, UserId = W.Alice, Date = W.D, Title = "SECRET-TITLE", Notes = "SECRET-NOTE",
            ChoreTypeId = 77, StartTime = new TimeOnly(9, 0), EndTime = new TimeOnly(11, 0), CreatedBy = W.Owner, CreatedAt = DateTime.UtcNow
        });
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
        using (var trainee = World.As(W.PTrainee))
            (await W.Resolver(trainee).ResolveAsync("chores:2", W.PTrainee)).CanView.Should().BeFalse("the fixture: the source calendar is closed to the viewer");

        var result = await DetailsAsync(W.PTrainee, "overview:1", "chore", W.Alice);

        var item = result.Items.Should().ContainSingle().Subject;
        item.Title.Should().Be("Kitchen", "the chip draws the chore type's name");
        item.Note.Should().BeNull();
        item.TypeName.Should().BeNull();
        item.StartTime.Should().BeNull();
        item.EndTime.Should().BeNull();
        string.Join("|", item.Title, item.TypeName, item.AssigneeName, item.TraineeName, item.Note).Should().NotContain("SECRET");
    }

    [Fact]
    public async Task ATrainee_OpeningAShiftChipOfAJobTypeCalendarTheyCannotOpen_GetsTheChipsName_NotItsNoteTimesOrTrainee()
    {
        // A desk-stamped assignment of Alice on a shift type of Molecule 2 (its Shifts calendar is closed to a Trainee of Desk1).
        var instance = new ShiftInstance { CompanyId = W.Desk1, ShiftTypeId = W.M2Alhut, WorkDate = W.D, Name = "OV01", StaffingRequired = 1 };
        World.Db.ShiftInstances.Add(instance);
        World.Db.SaveChanges();
        World.Db.ShiftAssignments.Add(new ShiftAssignment
        {
            ShiftInstanceId = instance.Id, CompanyId = W.Desk1, UserId = W.Alice, TraineeUserId = W.Carol, Note = "SECRET-SHIFT-NOTE"
        });
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
        using (var trainee = World.As(W.PTrainee))
            (await W.Resolver(trainee).ResolveAsync("shifts:2:1", W.PTrainee)).CanView.Should().BeFalse("the fixture: the source calendar is closed to the viewer");

        var onAssignee = (await DetailsAsync(W.PTrainee, "overview:1", "shift", W.Alice)).Items.Should().ContainSingle().Subject;
        var onTrainee = (await DetailsAsync(W.PTrainee, "overview:1", "shift", W.Carol)).Items.Should().ContainSingle().Subject;

        onAssignee.Title.Should().Be("FND_M2_ALHUT");
        onAssignee.Note.Should().BeNull();
        onAssignee.StartTime.Should().BeNull("a non-HOME chip draws no times on Overview");
        onAssignee.EndTime.Should().BeNull();
        onAssignee.TraineeName.Should().BeNull("the assignee's chip does not name the trainee");
        onTrainee.Note.Should().BeNull();
        onTrainee.AssigneeName.Should().Be(World.Db.Users.IgnoreQueryFilters().Single(u => u.Id == W.Carol).DisplayName,
            "the trainee's own chip is about the trainee: it does not name the assignee");
        onTrainee.TraineeName.Should().BeNull();
    }

    [Fact]
    public async Task AViewerWhoCanOpenTheSourceCalendar_GetsTheSameAnswer_NoNoteOnOverviewForAnybody()
    {
        // Ruling (fix round 1): the details service is not told who asks (it gets a resolved context, not a viewer), so there is
        // no existing check to reuse per source calendar. Overview therefore answers the chip's own fields to everybody; the note
        // is read on the source calendar.
        Chore(W.Alice, "Sweep", "the long corridor");
        Duty(W.Alice, "bring the phone");
        using (var admin = World.As(W.PMoleculeAdmin))
            (await W.Resolver(admin).ResolveAsync("chores:1", W.PMoleculeAdmin)).CanView.Should().BeTrue();

        var chore = (await DetailsAsync(W.PMoleculeAdmin, "overview:1", "chore", W.Alice)).Items.Should().ContainSingle().Subject;
        var duty = (await DetailsAsync(W.PMoleculeAdmin, "overview:1", "duty", W.Alice)).Items.Should().ContainSingle().Subject;

        chore.Title.Should().Be("Sweep", "a chore without a type draws its title");
        chore.Note.Should().BeNull();
        duty.Note.Should().BeNull();
    }

    // ---- fix round 1, Important 2: a desk whose Overview scope does not resolve keeps the legacy note ------------------------------

    private void DetachDesk1FromItsMolecule()
    {
        var desk = World.Db.Companies.IgnoreQueryFilters().Single(c => c.Id == W.Desk1);
        desk.MoleculeId = null;
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task SaveNote_WithTheSwitchOn_OnADeskWithoutAMolecule_StillCreatesTheLegacyNote()
    {
        DetachDesk1FromItsMolecule();
        using (var caller = World.As(W.PEmployee))
            (await W.Resolver(caller).ResolveAsync("overview:1", W.PEmployee)).CanView.Should().BeFalse("the fixture: no annotation scope for this desk");

        var result = await SaveAsync(W.PEmployee, W.Alice, "the only text this desk can write", switchOn: true);

        result.StatusCode.Should().BeNull("with no Free Text to write instead, the legacy create is not refused");
        Json(result).Should().Contain("\"success\":true");
        OverviewNotes().Should().ContainSingle().Which.Text.Should().Be("the only text this desk can write");
    }

    [Fact]
    public async Task ADeskWithoutAMolecule_HasNoAnnotationSurface_AndItsPageStaysTheLegacyOne()
    {
        DetachDesk1FromItsMolecule();

        using var caller = World.As(W.PEmployee);
        var page = await PageAsync(caller);

        page.CanEditNotes.Should().BeTrue();
        page.CalendarData.AnnotationConfig!.ScopeKey.Should().BeNullOrEmpty();
        page.CalendarData.AnnotationConfig.Enabled.Should().BeFalse("the grid draws no annotation surface: the script falls back to the legacy editor");
        page.CalendarData.Annotations.Should().BeNull();
    }
}
