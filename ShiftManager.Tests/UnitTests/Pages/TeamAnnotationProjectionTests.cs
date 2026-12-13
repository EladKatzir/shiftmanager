using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Moq;
using ShiftManager.Models;
using ShiftManager.Pages.Api.Calendar.Annotations;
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
/// TM-01 (05 §2.6; D16, D41; AC 10 Team part; RD-06; NT-05, NT-48, NT-58): the Team page shows a READ-ONLY projection of the
/// Overview annotations of the desk it displays — the desk's date-header Free Text, the people's Free Text and notes, and the
/// legacy C notes (the cell text of an Overview note) — for exactly the viewers who may open that desk's Team (the picker rule,
/// the rule FND-01 uses for the read-only Overview scope) and for exactly the people the Team page lists (the SEC-1 roster gate).
/// <list type="bullet">
/// <item>the REAL <see cref="TeamModel"/>, <see cref="OverviewCalendarBuilder"/>, <see cref="CalendarModeConfigBuilder"/>,
/// <see cref="AnnotationConfig.ForTeamGrid"/>, <see cref="ExcelCalendarTableViewComponent"/>,
/// <see cref="CalendarAnnotationGridBuilder"/>, resolver, authorizer and roster gate over real SQLite (the <c>TeamPageKit</c>);</item>
/// <item>nothing on Team is writable — not even for a viewer who writes the same desk's Overview — and the projected desk refuses
/// every write (403);</item>
/// <item>a desk the viewer cannot open projects nothing and costs no annotation query;</item>
/// <item>with the switch off the page is today's page: no config, no annotation read, no cross-desk legacy note.</item>
/// </list>
/// The people (Desk1): Alice (Alhut) and Carol (Text) are listed by the Team page; Ina (inactive), Rina (no job type), Mila (Mil)
/// and Bob (another desk) are not. The viewer of a Team projection is <see cref="W.POtherDeskDirector"/> (Desk2's director).
/// </summary>
public sealed class TeamAnnotationProjectionTests : IAsyncLifetime
{
    private const int Director = W.POtherDeskDirector;   // active desk Desk2: Desk1 is a Team projection
    private const int DeskWriter = W.PEmployee;          // Desk1's own viewer; writes Desk1's Overview annotations (D21)
    private const int Nobody = 987654;
    private const string Preferences = "UserCalendarModePreferences";
    private const string Staged = "DraftAnnotationChanges";
    private const string Sessions = "DraftSessions";

    private static readonly CalendarRef Desk1 = CalendarRef.Overview(W.Desk1);
    private static readonly int[] Listed = { W.Alice, W.Carol };
    private static readonly int[] Hidden = { W.Ina, W.Rina, W.Mila, W.Bob };

    private H _h = null!;
    private W World => _h.World;

    public async Task InitializeAsync()
    {
        _h = await H.CreateAsync();
        foreach (var person in Listed.Concat(Hidden))
        {
            await _h.SaveFreeTextAsync(H.Person(Desk1, person), FreeTextOf(person), 0, DeskWriter);
            await _h.CreateNoteAsync(H.Person(Desk1, person), NoteOf(person), DeskWriter);
            SeedLegacyNote(person);
        }
        await _h.SaveFreeTextAsync(H.Header(Desk1), HeaderText, 0, DeskWriter);
    }

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private const string HeaderText = "DESK-HEADER-TEXT";

    private static string FreeTextOf(int person) => "FT-SECRET-" + person.ToString(CultureInfo.InvariantCulture);

    private static string NoteOf(int person) => "NOTE-SECRET-" + person.ToString(CultureInfo.InvariantCulture);

    private static string LegacyOf(int person) => "C-SECRET-" + person.ToString(CultureInfo.InvariantCulture);

    /// <summary>A legacy C note (the Overview note of a person's day), stored on the person's home desk.</summary>
    private void SeedLegacyNote(int person)
    {
        World.Db.CalendarTextEntries.Add(new CalendarTextEntry
        {
            UserId = person, Date = W.D, Text = LegacyOf(person), CompanyId = W.HomeDeskOf(person), CreatedByUserId = W.Carol,
            CreatedAt = new DateTime(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc), EntryType = CalendarTextEntryType.OverviewNote
        });
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
    }

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        MaxDepth = 256
    };

    private static string Serialize(object model) => JsonSerializer.Serialize(model, SerializerOptions);

    // ---- the grid builder, as the Team page asks it ------------------------------------------------------------------------------

    /// <summary>What the Team page hands its grid: the Overview scope of the desk, the Team calendar key.</summary>
    private static AnnotationConfig TeamGridConfig(int desk = W.Desk1) =>
        new() { ScopeKey = CalendarRef.Overview(desk).ScopeKey, CalendarKey = string.Create(CultureInfo.InvariantCulture, $"team:{desk}") };

    /// <summary>The widest row set a page could ask for: the whole Overview roster of Desk1 and an id nobody has.</summary>
    private List<string> WidestRows() =>
        // SECURITY-AUDITED: SAFE — test-only read of the Overview roster predicate for one desk.
        CalendarRosterQueries.UsersForOverview(World.Db.Users.IgnoreQueryFilters(), W.Desk1).Select(u => u.Id).OrderBy(id => id).ToList()
            .Select(id => $"user-{id}").Append($"user-{Nobody}").ToList();

    private async Task<CalendarAnnotationGrid?> GridAsync(int viewer, AnnotationConfig config)
    {
        using var caller = World.As(viewer);
        var time = new W.FixedTime(W.D);
        var builder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(caller.Db, time), time,
            teamRoster: new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)), db: caller.Db);
        return await builder.BuildAsync(config, viewer, W.D, W.D.AddDays(6), WidestRows());
    }

    [Fact]
    public async Task TheGrid_OfATeamProjection_HoldsTheListedPeoplesAnnotations_ReadOnly_AndNothingOfTheHiddenOnes()
    {
        var grid = await GridAsync(Director, TeamGridConfig());

        grid.Should().NotBeNull("the director may open Desk1's Team");
        grid!.Rows.Keys.Should().Contain(Listed.Select(p => $"user-{p}"), "the people the Team page lists are anchors").And.NotContain(Hidden.Select(p => $"user-{p}"), "a row is an anchor only for a person the Team page lists");
        grid.Rows.Values.Should().OnlyContain(r => !r.Writable);
        grid.HeaderWritable.Should().BeFalse();
        grid.HasWritableRow.Should().BeFalse("no shared pencil on Team");
        foreach (var person in Listed)
        {
            var cell = grid.Cell(AnnotationAnchorKind.PersonDay, W.D, person);
            cell.Should().NotBeNull();
            cell!.Preview.Should().Be(FreeTextOf(person));
            cell.NoteCount.Should().Be(1);
            cell.CanWrite.Should().BeFalse();
            cell.CanAddNote.Should().BeFalse();
        }
        grid.Cell(AnnotationAnchorKind.DateHeader, W.D, 0)!.Preview.Should().Be(HeaderText, "the desk's date-header Free Text is projected too");
        foreach (var hidden in Hidden)
            grid.Cell(AnnotationAnchorKind.PersonDay, W.D, hidden).Should().BeNull($"nothing of user {hidden} is projected");
    }

    [Fact]
    public async Task TheGrid_OfTheViewersOwnDesk_OnTeam_IsReadOnly_WhereTheOverviewItselfIsWritable()
    {
        var overview = await GridAsync(DeskWriter, new AnnotationConfig { ScopeKey = Desk1.ScopeKey, CalendarKey = Desk1.CalendarKey });
        overview.Should().NotBeNull();
        overview!.HasWritableRow.Should().BeTrue("the control: the same viewer writes the same cells on the Overview");
        overview.HeaderWritable.Should().BeTrue();

        var team = await GridAsync(DeskWriter, TeamGridConfig());

        team.Should().NotBeNull();
        team!.Rows.Should().NotBeEmpty();
        team.Rows.Values.Should().OnlyContain(r => !r.Writable, "Team has no pencil, no Free Text mode and no Add note, for anyone");
        team.HeaderWritable.Should().BeFalse();
        team.HasWritableRow.Should().BeFalse();
        team.Cells.Values.Should().OnlyContain(c => !c.CanWrite && !c.CanAddNote);
        team.Cell(AnnotationAnchorKind.PersonDay, W.D, W.Alice)!.Preview.Should().Be(FreeTextOf(W.Alice), "the own desk's annotations are still projected");
    }

    [Theory]
    [InlineData(W.PP2Manager)]
    [InlineData(W.P2User)]
    [InlineData(W.POtherMoleculeAdmin)]
    public async Task TheGrid_OfADeskTheViewerCannotOpen_IsNull_NoSurfaceNoCounts(int viewer)
    {
        (await GridAsync(viewer, TeamGridConfig())).Should().BeNull("the resolver's answer for a desk the viewer may not open is the same as for a desk that does not exist");
        (await GridAsync(viewer, TeamGridConfig(987))).Should().BeNull();
    }

    // ---- the page: what the Team page itself builds ----------------------------------------------------------------------------

    [Fact]
    public async Task TheTeamPage_ProjectsAnAuthorizedDesk_IncludingLegacyC_ReadOnly()
    {
        using var page = new TeamPageKit(World, Director);

        var (result, model, config) = await page.RenderAsync();

        result.Should().BeOfType<PageResult>();
        config.Should().NotBeNull();
        config!.ScopeKey.Should().Be("team:" + W.Desk1, "the selector keeps Team's own mode key (FND-06)");
        var grid = model.CalendarData;
        grid.AnnotationConfig.Should().NotBeNull("the page hands its grid the Overview scope of the viewed desk");
        grid.AnnotationConfig!.ScopeKey.Should().Be("overview:" + W.Desk1);
        grid.AnnotationConfig.CalendarKey.Should().Be("team:" + W.Desk1);
        grid.AnnotationConfig.Enabled.Should().BeTrue();
        grid.LegacyNoteScopeKey.Should().Be("overview:" + W.Desk1);
        grid.Annotations.Should().NotBeNull();
        grid.Annotations!.HasWritableRow.Should().BeFalse();
        grid.Annotations.HeaderWritable.Should().BeFalse();
        grid.Annotations.Cell(AnnotationAnchorKind.PersonDay, W.D, W.Alice)!.Preview.Should().Be(FreeTextOf(W.Alice));
        grid.Annotations.Cell(AnnotationAnchorKind.DateHeader, W.D, 0)!.Preview.Should().Be(HeaderText);

        // The legacy C (RD-06): Desk1's note of Alice, shown on a Desk2 director's Team through the authorized cross-desk loader.
        var alice = grid.Rows.Single(r => r.Id == $"user-{W.Alice}");
        alice.Cells[W.D].Note.Should().Be(LegacyOf(W.Alice));
    }

    [Fact]
    public async Task TheTeamPage_LoadsLegacyC_OfTheRowPeopleOnly_NeverOfAPersonItDoesNotList()
    {
        // Both job types of the molecule: the union of the rows is the set the Team page lists (SEC-1).
        var everything = new System.Text.StringBuilder();
        var notes = new Dictionary<int, string?>();
        foreach (var jobType in new[] { W.Alhut, W.Text })
        {
            using var page = new TeamPageKit(World, Director, jobTypeId: jobType);
            var (_, model, _) = await page.RenderAsync();
            // The grid view model holds tuple-keyed dictionaries (not serializable): its rows and the annotation views separately.
            everything.Append(Serialize(model.CalendarData.Rows));
            if (model.CalendarData.Annotations is { } drawn)
                everything.Append(Serialize(drawn.Cells.Values.ToList())).Append(Serialize(drawn.Rows));
            foreach (var row in model.CalendarData.Rows)
                notes[int.Parse(row.Id["user-".Length..], CultureInfo.InvariantCulture)] = row.Cells.TryGetValue(W.D, out var cell) ? cell.Note : null;
        }

        notes.Keys.Should().Contain(Listed).And.NotContain(Hidden);
        notes[W.Alice].Should().Be(LegacyOf(W.Alice));
        notes[W.Carol].Should().Be(LegacyOf(W.Carol));
        var text = everything.ToString();
        foreach (var hidden in Hidden)
        {
            text.Should().NotContain(LegacyOf(hidden), $"the legacy note of user {hidden}")
                .And.NotContain(FreeTextOf(hidden), $"the Free Text of user {hidden}")
                .And.NotContain(NoteOf(hidden));
        }
    }

    [Fact]
    public async Task TheTeamPage_OfTheViewersOwnDesk_IsReadOnlyToo_AndStillShowsTheLegacyC()
    {
        using var page = new TeamPageKit(World, DeskWriter);

        var (result, model, _) = await page.RenderAsync();

        result.Should().BeOfType<PageResult>();
        model.CalendarData.Annotations.Should().NotBeNull();
        model.CalendarData.Annotations!.HasWritableRow.Should().BeFalse("a writer of the desk's Overview still has no write surface on Team");
        model.CalendarData.Annotations.HeaderWritable.Should().BeFalse();
        model.CalendarData.Annotations.Cell(AnnotationAnchorKind.PersonDay, W.D, W.Alice)!.Preview.Should().Be(FreeTextOf(W.Alice));
        model.CalendarData.Rows.Single(r => r.Id == $"user-{W.Alice}").Cells[W.D].Note.Should().Be(LegacyOf(W.Alice));
    }

    [Fact]
    public async Task TheTeamPage_WithTheSwitchOff_IsTodaysPage_NoSurface_NoCrossDeskLegacyNote()
    {
        var counter = new AnnotationQueryCounter();
        using var page = new TeamPageKit(World, Director, switchOn: false, interceptor: counter);

        var (result, model, config) = await page.RenderAsync();

        result.Should().BeOfType<PageResult>();
        config.Should().BeNull();
        model.CalendarData.AnnotationConfig.Should().BeNull();
        model.CalendarData.Annotations.Should().BeNull();
        model.CalendarData.LegacyNoteScopeKey.Should().BeNull("today's Team has no legacy-note scope");
        model.CalendarData.Rows.Should().NotBeEmpty();
        model.CalendarData.Rows.Single(r => r.Id == $"user-{W.Alice}").Cells.Values.Should().OnlyContain(c => c.Note == null,
            "the legacy C of another desk is shown only with the switch on (today: the tenant filter hides it)");
        foreach (var table in new[] { "CalendarFreeTexts", "CalendarCellNotes", "CalendarFreeTextRevisions", "CalendarCellNoteRevisions",
                     Preferences, Staged, Sessions })
            counter.CountFor(table).Should().Be(0, table);
    }

    [Theory]
    [InlineData(W.PP2Manager)]
    [InlineData(W.P2User)]
    public async Task TheTeamPage_OfADeskTheViewerCannotOpen_IsRefused_ProjectsNothing_AndReadsNoAnnotation(int viewer)
    {
        var counter = new AnnotationQueryCounter();
        using var page = new TeamPageKit(World, viewer, interceptor: counter);

        var (result, model, config) = await page.RenderAsync();

        result.Should().BeOfType<ForbidResult>("the picker never offers the desk: a crafted id is refused (anti-IDOR gate)");
        config.Should().BeNull();
        model.CalendarData.Rows.Should().BeEmpty();
        model.CalendarData.Annotations.Should().BeNull();
        counter.AnnotationContentCommands.Should().BeEmpty("no text, no marker, no count: not even a query");
    }

    // ---- the page query budget (05 §14): the Team page has one too --------------------------------------------------------------

    private static void ShouldBeTheBudget(AnnotationQueryCounter counter, string because)
    {
        counter.CountFor("CalendarFreeTexts").Should().Be(1, because);
        counter.CountFor("CalendarCellNotes").Should().Be(1, because);
        counter.CountFor("CalendarFreeTextRevisions").Should().Be(0, "a render never reads history");
        counter.CountFor("CalendarCellNoteRevisions").Should().Be(0, "a render never reads history");
        counter.AnnotationContentCommands.Should().HaveCount(2, because);
        counter.CountFor(Preferences).Should().Be(1, "the stored mode is one read of its own (not an annotation query)");
        counter.CountFor(Staged).Should().Be(0, "Team has no draft: nothing staged is read");
        counter.CountFor(Sessions).Should().Be(0, "Team has no draft: no draft session is looked for");
    }

    [Theory]
    [InlineData(Director, false)]
    [InlineData(DeskWriter, false)]
    [InlineData(Director, true)]
    public async Task OneRender_ReadsTheAnnotationTablesExactlyTwice(int persona, bool asARefreshFetch)
    {
        var counter = new AnnotationQueryCounter();
        using var page = new TeamPageKit(World, persona, interceptor: counter);
        if (asARefreshFetch)
            page.Http.Request.Headers["X-Requested-With"] = "XMLHttpRequest";

        var (_, model, _) = await page.RenderAsync();

        model.CalendarData.Rows.Should().NotBeEmpty();
        model.CalendarData.Annotations!.Cells.Should().NotBeEmpty("the render really drew stored annotations");
        ShouldBeTheBudget(counter, "one range read per table, whatever the person or the request kind");
    }

    [Fact]
    public async Task TheCount_DoesNotGrowWithTheData()
    {
        async Task<(int Content, int Total)> RenderAsync()
        {
            var counter = new AnnotationQueryCounter();
            using var page = new TeamPageKit(World, Director, interceptor: counter);
            await page.RenderAsync();
            ShouldBeTheBudget(counter, "the budget is a constant");
            return (counter.AnnotationContentCommands.Count, counter.Commands.Count);
        }

        var before = await RenderAsync();
        foreach (var person in new[] { W.Alice, W.Carol })
        {
            await _h.SaveFreeTextAsync(H.Person(Desk1, person), "more " + person, 1, DeskWriter);
            await _h.CreateNoteAsync(H.Person(Desk1, person), "another note " + person, DeskWriter);
        }
        var after = await RenderAsync();

        after.Content.Should().Be(before.Content).And.Be(2);
        after.Total.Should().Be(before.Total, "annotations add no command of any kind to the render");
    }

    /// <summary>The number of commands one Team page render sends with the switch OFF at BASE (<c>bb77bb0</c>): the pin of
    /// "no extra queries" — the switch-off page is today's page, command for command.</summary>
    private const int SwitchOffCommandCountAtBase = 33;

    [Fact]
    public async Task WithTheSwitchOff_TheRender_SendsExactlyTheCommandsItSentAtBase()
    {
        var counter = new AnnotationQueryCounter();
        using var page = new TeamPageKit(World, Director, switchOn: false, interceptor: counter);

        await page.RenderAsync();

        counter.Commands.Count.Should().Be(SwitchOffCommandCountAtBase,
            "the Team page with the switch off must not read anything more than it did before TM-01; commands: "
            + string.Join(" || ", counter.Commands.Select(c => c.Length > 70 ? c[..70] : c)));
    }

    // ---- chip details on a projection ---------------------------------------------------------------------------------------------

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

    private void Chore(int userId, string title)
    {
        World.Db.Chores.Add(new Chore
        {
            CompanyId = W.HomeDeskOf(userId), MoleculeId = W.Molecule1, UserId = userId, Date = W.D, Title = title, Notes = "secret chore note",
            CreatedBy = W.Owner, CreatedAt = DateTime.UtcNow
        });
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
    }

    private async Task<AssignmentDetailsResult> DetailsAsync(int viewer, int person, bool withRoster)
    {
        using var caller = World.As(viewer);
        var context = await W.Resolver(caller).ResolveAsync(Desk1.ScopeKey, viewer);
        var service = new AssignmentDetailsService(caller.Db, W.Validator(caller.Db), caller.Tenant, Names(), Localizer().Object,
            withRoster ? new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)) : null);
        return await service.GetAsync(AssignmentDetailsTypes.Chore, null, person, W.D, context);
    }

    [Fact]
    public async Task TheChipsOfATeamProjection_OpenTheirDetails_ForAListedPersonOnly()
    {
        Chore(W.Alice, "Sweep");
        Chore(W.Ina, "Mop");
        Chore(W.Rina, "Wax");

        var listed = await DetailsAsync(Director, W.Alice, withRoster: true);
        listed.Status.Should().Be(AssignmentDetailsStatus.Ok, "the chip of a listed person is in the cell the Team page draws");
        listed.Items.Should().ContainSingle().Which.Note.Should().BeNull("an Overview-level answer never carries the note of the source calendar");

        var unknown = await DetailsAsync(Director, Nobody, withRoster: true);
        unknown.Status.Should().Be(AssignmentDetailsStatus.NotFound);
        foreach (var hidden in new[] { W.Ina, W.Rina })
            (await DetailsAsync(Director, hidden, withRoster: true)).Should().BeEquivalentTo(unknown, $"user {hidden} is not listed: the answer is an unknown id's");

        // No roster gate handed in (a construction that predates TM-01): a projection answers nothing, as before.
        (await DetailsAsync(Director, W.Alice, withRoster: false)).Status.Should().Be(AssignmentDetailsStatus.NotFound);
    }

    [Fact]
    public async Task TheChipsOfTheViewersOwnDesk_AreUnchanged_WithOrWithoutTheRosterGate()
    {
        Chore(W.Alice, "Sweep");

        (await DetailsAsync(DeskWriter, W.Alice, withRoster: true)).Status.Should().Be(AssignmentDetailsStatus.Ok);
        (await DetailsAsync(DeskWriter, W.Alice, withRoster: false)).Status.Should().Be(AssignmentDetailsStatus.Ok);
    }

    // ---- writes against a Team-projected desk (AC 10, NT-48) --------------------------------------------------------------------------

    [Fact]
    public async Task WritesAgainstATeamProjectedDesk_Are403_AndStoreNothing()
    {
        var texts = await _h.FreeTextCountAsync();
        var notes = await _h.NoteCountAsync();

        var freeText = H.AnchorBody(H.Person(Desk1, W.Alice));
        freeText["text"] = "from team";
        freeText["baseVersion"] = 0;
        H.StatusOf(await _h.PostAsync(Director, freeText, s => new FreeTextModel(s), p => p.OnPostAsync())).Should().Be(403);

        var header = H.AnchorBody(H.Header(Desk1));
        header["text"] = "from team";
        header["baseVersion"] = 0;
        H.StatusOf(await _h.PostAsync(Director, header, s => new FreeTextModel(s), p => p.OnPostAsync())).Should().Be(403);

        var note = H.AnchorBody(H.Person(Desk1, W.Alice));
        note["text"] = "from team";
        H.StatusOf(await _h.PostAsync(Director, note, s => new NoteModel(s), p => p.OnPostAsync())).Should().Be(403);

        (await _h.FreeTextCountAsync()).Should().Be(texts);
        (await _h.NoteCountAsync()).Should().Be(notes);
    }

    [Fact]
    public async Task AViewerWhoCannotOpenTheDesk_GetsTheSame404_OnEveryRead_NoText_NoCount()
    {
        foreach (var viewer in new[] { W.PP2Manager, W.P2User })
        {
            var cell = await _h.GetAsync(viewer, H.CellQuery(H.Person(Desk1, W.Alice)), s => new CellModel(s), p => p.OnGetAsync());
            H.StatusOf(cell).Should().Be(404);
            var range = await _h.GetAsync(viewer, $"?scope=overview:{W.Desk1}&from=2026-12-13&to=2026-12-19", s => new RangeModel(s), p => p.OnGetAsync());
            H.StatusOf(range).Should().Be(404);
        }
    }

    // ---- "Open in Overview" and the read-only panel (GET Cell / the Notes page) ---------------------------------------------------

    private async Task<JsonElement> CellAsync(int viewer, int person, string extra = "")
    {
        var result = await _h.GetAsync(viewer, H.CellQuery(H.Person(Desk1, person)) + extra, s => new CellModel(s), p => p.OnGetAsync());
        H.StatusOf(result).Should().Be(200);
        return H.JsonOf(result);
    }

    [Fact]
    public async Task TheCellOfTheViewersOwnDesk_WithSurfaceTeam_OffersNoWrite_ButStillTheOverviewLink()
    {
        var plain = await CellAsync(DeskWriter, W.Alice);
        plain.GetProperty("permissions").GetProperty("canAddNote").GetBoolean().Should().BeTrue("the control: the same cell is writable on the Overview");
        plain.GetProperty("permissions").GetProperty("canWriteFreeText").GetBoolean().Should().BeTrue();

        var team = await CellAsync(DeskWriter, W.Alice, "&surface=team");

        var permissions = team.GetProperty("permissions");
        permissions.GetProperty("canWriteFreeText").GetBoolean().Should().BeFalse();
        permissions.GetProperty("canAddNote").GetBoolean().Should().BeFalse("Team offers no Add note");
        permissions.GetProperty("canNotify").GetBoolean().Should().BeFalse();
        permissions.GetProperty("canOpenSource").GetBoolean().Should().BeTrue("the viewer can open that desk's Overview (it is their active desk)");
        team.GetProperty("notes").EnumerateArray().Should().OnlyContain(n =>
            !n.GetProperty("canEdit").GetBoolean() && !n.GetProperty("canDelete").GetBoolean() && !n.GetProperty("canRestore").GetBoolean(),
            "the panel opened from Team is read-only: not even the author's own note is actionable there");
        team.GetProperty("freeText").GetProperty("text").GetString().Should().Be(FreeTextOf(W.Alice), "reading is unchanged");
    }

    [Fact]
    public async Task TheCellOfAProjectedDesk_HasNoWriteAndNoOverviewLink_WithOrWithoutSurfaceTeam()
    {
        foreach (var extra in new[] { "", "&surface=team" })
        {
            var cell = await CellAsync(Director, W.Alice, extra);
            var permissions = cell.GetProperty("permissions");
            permissions.GetProperty("canAddNote").GetBoolean().Should().BeFalse();
            permissions.GetProperty("canWriteFreeText").GetBoolean().Should().BeFalse();
            permissions.GetProperty("canOpenSource").GetBoolean().Should().BeFalse("the viewer cannot open that desk's Overview: no link");
        }
    }

    [Theory]
    [InlineData("&surface=overview")]
    [InlineData("&surface=")]
    [InlineData("&surface=team&surface=team")]
    public async Task AnUnknownSurface_IsIgnored_NeverWidensAnything(string extra)
    {
        var cell = await CellAsync(DeskWriter, W.Alice, extra);

        cell.GetProperty("permissions").GetProperty("canAddNote").GetBoolean().Should().BeTrue("only the exact value team narrows the answer; nothing ever widens it");
    }

    private static string AttributesOf(Microsoft.AspNetCore.Html.IHtmlContent content)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        content.WriteTo(writer, HtmlEncoder.Default);
        return writer.ToString();
    }

    private async Task<(IActionResult Result, NotesModel Model)> NotesPageAsync(int viewer, string extra)
    {
        using var caller = World.As(viewer);
        caller.Http.Request.Method = "GET";
        caller.Http.Request.QueryString = new QueryString(H.CellQuery(H.Person(Desk1, W.Alice)) + extra);
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(true);
        var labels = new CellLabelService(caller.Db, W.Validator(caller.Db), W.JobTypes(caller.Db), Names(), caller.Tenant, Localizer().Object);
        var model = new NotesModel(feature.Object, W.Resolver(caller), W.Authorizer(caller), labels)
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
        return (await model.OnGetAsync(), model);
    }

    [Fact]
    public async Task TheNotesPage_WithSurfaceTeam_IsReadOnly_AndSaysSo()
    {
        var (plain, plainModel) = await NotesPageAsync(DeskWriter, "");
        plain.Should().BeOfType<PageResult>();
        plainModel.ReadOnly.Should().BeFalse("the control: the writer's own page is not read-only");

        var (result, model) = await NotesPageAsync(DeskWriter, "&surface=team");

        result.Should().BeOfType<PageResult>();
        model.ReadOnly.Should().BeTrue("a narrow screen reaches the notes of a Team cell through this page: it must be read-only as well");
        AttributesOf(model.OptionalAttributes).Should().Contain("data-surface=\"team\"").And.Contain("data-read-only=\"1\"");
        model.SourceHref.Should().Be("/Calendar/Overview", "the viewer's own desk: the link stays");
        model.BackHref.Should().Be("/Calendar/Team?SelectedCompanyId=1", "back goes to the Team page of the desk the cell belongs to (the scope the page already resolved)");
    }

    [Fact]
    public async Task TheNotesPage_WithSurfaceTeam_BacksToTheViewedDesk_WithThePeriodAndJobTypeItWasGiven()
    {
        // Fix round 1 (review M-3): a cross-desk viewer coming back from the notes of desk 1 must land on desk 1's Team, in the week and
        // job type they were looking at, not on their own default desk. The desk is the one of the scope; the rest is what the Team
        // page itself passed along (the values of its own address), re-formatted by the server from the parsed values.
        var (result, model) = await NotesPageAsync(Director, "&surface=team&teamJobType=2&teamView=2weeks&teamStart=2026-12-06");

        result.Should().BeOfType<PageResult>();
        model.BackHref.Should().Be("/Calendar/Team?SelectedCompanyId=1&SelectedJobTypeId=2&ViewMode=2weeks&Start=2026-12-06");
    }

    [Fact]
    public async Task TheNotesPage_WithSurfaceTeam_WithoutAContext_BacksToTheViewedDeskOnly()
    {
        var (_, model) = await NotesPageAsync(Director, "&surface=team");

        model.BackHref.Should().Be("/Calendar/Team?SelectedCompanyId=1");
    }

    [Theory]
    [InlineData("&teamJobType=abc")]
    [InlineData("&teamJobType=0")]
    [InlineData("&teamJobType=-3")]
    [InlineData("&teamJobType=1&teamJobType=2")]
    [InlineData("&teamView=%3Cscript%3E")]
    [InlineData("&teamView=year")]
    [InlineData("&teamStart=2026-02-30")]
    [InlineData("&teamStart=12/06/2026")]
    [InlineData("&teamStart=%22%3E%3Cx")]
    public async Task TheNotesPage_WithSurfaceTeam_DropsAMalformedContext_NeverEchoesIt_AndStaysAPage(string context)
    {
        var (result, model) = await NotesPageAsync(Director, "&surface=team" + context);

        result.Should().BeOfType<PageResult>("the context is cosmetic: a bad value is dropped, it does not refuse the page");
        model.BackHref.Should().Be("/Calendar/Team?SelectedCompanyId=1");
    }

    [Fact]
    public async Task TheNotesPage_WithoutSurfaceTeam_IgnoresTheContext_AndKeepsItsOwnBackLink()
    {
        var (_, model) = await NotesPageAsync(DeskWriter, "&teamJobType=2&teamView=month&teamStart=2026-12-06");

        model.BackHref.Should().Be("/Calendar/Overview");
    }

    [Theory]
    [InlineData("&surface=overview")]
    [InlineData("&surface=team&surface=team")]
    public async Task TheNotesPage_WithAMalformedSurface_Is404(string extra)
    {
        (await NotesPageAsync(DeskWriter, extra)).Result.Should().BeOfType<NotFoundResult>();
    }

    [Fact]
    public async Task TheNotesPage_OfAProjectedDesk_WithSurfaceTeam_HasNoOverviewLink()
    {
        var (result, model) = await NotesPageAsync(Director, "&surface=team");

        result.Should().BeOfType<PageResult>();
        model.SourceHref.Should().BeNull("the viewer cannot open that desk's Overview");
        model.ReadOnly.Should().BeTrue();
    }
}
