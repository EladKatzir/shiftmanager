using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Models.Support;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// P0-06c: the "annotation queries per grid render = 2" line of the performance budget (05 §14), measured where it can be
/// measured — on the real SQLite engine, with a test-only <see cref="AnnotationQueryCounter"/> on the context (the browser
/// harness cannot see database commands, and no counter is added to the application: see the P0-06c report).
///
/// <para>A grid render reads its annotations with ONE call, <see cref="ICalendarAnnotationService.GetRangeAsync"/>, which
/// promises one query per annotation table (Free Texts, Cell Notes) no matter how many anchors, dates, tabs or rows the
/// calendar holds. <c>CalendarAnnotationServiceTests.Range_IsOneQueryPerTable</c> pins that on a handful of rows; the tests
/// here pin that the count is independent of the amount of data (an empty calendar, one row, ~2,300 anchors with 3 notes each
/// and tab levels, a 62-day span), for every calendar kind and level, and that the counter itself notices an N+1 read.
/// The first page-level render test (SH-01 onwards) attaches the same counter to the request's context.</para>
/// </summary>
public sealed class AnnotationQueryBudgetTests : IAsyncLifetime
{
    private SqliteDbContextFixture _fx = null!;
    private readonly List<AppDbContext> _contexts = new();

    private static readonly DateOnly First = new(2026, 12, 13);
    private const int Days = 14;
    private const int Area = 1, Molecule = 1, Desk = 1, DeskWithOneRow = 2, EmptyDesk = 3, JobType = 1, ShiftTypeMorning = 1;
    private const int TabGeo = 1, TabTacti = 2;
    private const int FirstSubject = 10, Subjects = 30, Author = 5;

    private static readonly CalendarRef All = CalendarRef.Shifts(Molecule, JobType);
    private static readonly CalendarRef Geo = CalendarRef.Shifts(Molecule, JobType, TabGeo);
    private static readonly CalendarRef Tacti = CalendarRef.Shifts(Molecule, JobType, TabTacti);
    private static readonly CalendarRef Chores = CalendarRef.Chores(Molecule);
    private static readonly CalendarRef OnDuty = CalendarRef.OnDuty(Area);
    private static readonly CalendarRef Overview = CalendarRef.Overview(Desk);

    public async Task InitializeAsync()
    {
        _fx = await SqliteDbContextFixture.CreateAsync();
        await SeedOrganisationAsync(_fx.Db);
        await SeedAnnotationsAsync(_fx.Db);
    }

    public async Task DisposeAsync()
    {
        foreach (var ctx in _contexts) await ctx.DisposeAsync();
        await _fx.DisposeAsync();
    }

    public static IEnumerable<object[]> Calendars() => new[]
    {
        new object[] { "shifts, All level (own rows + both tab levels inherited)", All },
        new object[] { "shifts, Geo tab level (own rows + the calendar level inherited)", Geo },
        new object[] { "shifts, Tacti tab level", Tacti },
        new object[] { "chores", Chores },
        new object[] { "on-duty", OnDuty },
        new object[] { "overview", Overview },
        new object[] { "overview of a desk holding one row", CalendarRef.Overview(DeskWithOneRow) },
        new object[] { "overview of a desk holding no row", CalendarRef.Overview(EmptyDesk) }
    };

    [Theory]
    [MemberData(nameof(Calendars))]
    public async Task GetRange_SendsExactlyTwoAnnotationQueries_OnEveryCalendarKindAndLevel(string _, CalendarRef calendar)
    {
        var (service, counter) = Service();

        await service.GetRangeAsync(calendar, First, First.AddDays(Days - 1));

        counter.Commands.Should().HaveCount(2, "the range read is one query per annotation table and nothing else");
        counter.AnnotationContentCommands.Should().HaveCount(2);
        counter.CountFor("CalendarFreeTexts").Should().Be(1);
        counter.CountFor("CalendarCellNotes").Should().Be(1);
    }

    [Fact]
    public async Task GetRange_CountDoesNotGrowWithTheAmountOfData()
    {
        var empty = Service();
        var one = Service();
        var big = Service();

        var emptyRange = await empty.Service.GetRangeAsync(CalendarRef.Overview(EmptyDesk), First, First.AddDays(Days - 1));
        var oneRange = await one.Service.GetRangeAsync(CalendarRef.Overview(DeskWithOneRow), First, First.AddDays(Days - 1));
        var bigRange = await big.Service.GetRangeAsync(All, First, First.AddDays(Days - 1));

        // The three reads really were of different size ...
        emptyRange.Cells.Should().BeEmpty();
        oneRange.Cells.Should().HaveCount(1);
        bigRange.Cells.Count.Should().BeGreaterThan(400, "the Shifts calendar holds a header, a person-day and a slot anchor per day");
        // ... and cost the same two queries.
        empty.Counter.AnnotationContentCommands.Should().HaveCount(2);
        one.Counter.AnnotationContentCommands.Should().HaveCount(2);
        big.Counter.AnnotationContentCommands.Should().HaveCount(2);
    }

    [Fact]
    public async Task GetRange_AtTheLongestAllowedSpan_StillSendsTwoAnnotationQueries()
    {
        var (service, counter) = Service();

        // The Range endpoint spans at most 62 days (P0-06 constraints); the data sits in the first 14.
        var range = await service.GetRangeAsync(All, First, First.AddDays(61));

        range.Cells.Count.Should().BeGreaterThan(400);
        counter.AnnotationContentCommands.Should().HaveCount(2);
        counter.Commands.Should().HaveCount(2);
    }

    [Fact]
    public async Task Counter_SeesAnNPlusOneRead_AndIgnoresOtherTables()
    {
        var counter = new AnnotationQueryCounter();
        var ctx = ContextWith(counter);

        // A deliberate N+1: one query per day instead of one for the range. The counter must report all five.
        for (var i = 0; i < 5; i++)
        {
            var day = First.AddDays(i);
            await ctx.CalendarFreeTexts.AsNoTracking().Where(f => f.CalendarKey == "shifts:1:1" && f.Date == day).ToListAsync();
        }
        await ctx.CalendarCellNotes.AsNoTracking().Where(n => n.CalendarKey == "shifts:1:1").CountAsync();
        // Other tables are not annotation queries ...
        await ctx.Users.AsNoTracking().ToListAsync();
        await ctx.ShiftTabs.AsNoTracking().ToListAsync();
        // ... and a revision table is (a render must never read history).
        await ctx.CalendarFreeTextRevisions.AsNoTracking().Take(1).ToListAsync();

        counter.Commands.Should().HaveCount(9);
        counter.CountFor("CalendarFreeTexts").Should().Be(5, "the quoted-identifier match must not also count CalendarFreeTextRevisions");
        counter.CountFor("CalendarFreeTextRevisions").Should().Be(1);
        counter.CountFor("CalendarCellNotes").Should().Be(1);
        counter.AnnotationContentCommands.Should().HaveCount(7);

        counter.Reset();
        counter.Commands.Should().BeEmpty();
    }

    // =================================================================================================================

    private (CalendarAnnotationService Service, AnnotationQueryCounter Counter) Service()
    {
        var counter = new AnnotationQueryCounter();
        return (new CalendarAnnotationService(ContextWith(counter), TimeProvider.System), counter);
    }

    private AppDbContext ContextWith(AnnotationQueryCounter counter)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_fx.Db.Database.GetDbConnection())
            .AddInterceptors(counter)
            .Options;
        var ctx = new AppDbContext(options, null);
        _contexts.Add(ctx);
        return ctx;
    }

    private static async Task SeedOrganisationAsync(AppDbContext db)
    {
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = Area, ProjectId = 1, Name = "A1", DisplayName = "A1" });
        db.Molecules.Add(new Molecule { Id = Molecule, AreaId = Area, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce });
        db.Companies.AddRange(
            new Company { Id = Desk, MoleculeId = Molecule, Name = "Desk1", Slug = "desk1", DisplayName = "Desk1" },
            new Company { Id = DeskWithOneRow, MoleculeId = Molecule, Name = "Desk2", Slug = "desk2", DisplayName = "Desk2" },
            new Company { Id = EmptyDesk, MoleculeId = Molecule, Name = "Desk3", Slug = "desk3", DisplayName = "Desk3" });
        db.JobTypes.Add(new JobType { Id = JobType, AreaId = Area, Name = "J1", DisplayName = "J1" });
        db.ShiftTypes.Add(new ShiftType { Id = ShiftTypeMorning, Key = "P006C_MORNING", Scope = ShiftScope.Molecule, MoleculeId = Molecule });
        db.ShiftTabs.AddRange(
            new ShiftTab { Id = TabGeo, MoleculeId = Molecule, JobTypeId = JobType, NameEn = "Geo", NameHe = "גאו", SortOrder = 1 },
            new ShiftTab { Id = TabTacti, MoleculeId = Molecule, JobTypeId = JobType, NameEn = "Tacti", NameHe = "טקטי", SortOrder = 2 });
        db.Users.Add(new AppUser { Id = Author, Email = "author@test.local", DisplayName = "Author", CompanyId = Desk, IsActive = true });
        for (var i = 0; i < Subjects; i++)
        {
            var id = FirstSubject + i;
            db.Users.Add(new AppUser { Id = id, Email = $"subject{id}@test.local", DisplayName = $"Subject {id}", CompanyId = Desk, IsActive = true });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    /// <summary>A dense calendar set: on every level a Free Text and three Cell Notes per anchor, over <see cref="Days"/> days.</summary>
    private static async Task SeedAnnotationsAsync(AppDbContext db)
    {
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        for (var d = 0; d < Days; d++)
        {
            var date = First.AddDays(d);
            AddAnchor(db, new CellAnchor(All, AnnotationAnchorKind.DateHeader, date, 0));
            AddAnchor(db, new CellAnchor(All, AnnotationAnchorKind.ShiftSlot, date, ShiftTypeMorning));
            AddAnchor(db, new CellAnchor(Geo, AnnotationAnchorKind.DateHeader, date, 0));
            AddAnchor(db, new CellAnchor(Tacti, AnnotationAnchorKind.DateHeader, date, 0));
            AddAnchor(db, new CellAnchor(Chores, AnnotationAnchorKind.DateHeader, date, 0));
            AddAnchor(db, new CellAnchor(OnDuty, AnnotationAnchorKind.DateHeader, date, 0));
            AddAnchor(db, new CellAnchor(OnDuty, AnnotationAnchorKind.DutySlot, date, 0));
            AddAnchor(db, new CellAnchor(OnDuty, AnnotationAnchorKind.DutySlot, date, 1));
            AddAnchor(db, new CellAnchor(Overview, AnnotationAnchorKind.DateHeader, date, 0));
            for (var s = 0; s < Subjects; s++)
            {
                var subject = FirstSubject + s;
                AddAnchor(db, new CellAnchor(All, AnnotationAnchorKind.PersonDay, date, subject));
                AddAnchor(db, new CellAnchor(Chores, AnnotationAnchorKind.PersonDay, date, subject));
                AddAnchor(db, new CellAnchor(Overview, AnnotationAnchorKind.PersonDay, date, subject));
            }
        }
        // One row on a second desk's Overview: the "one row" calendar of the tests.
        AddAnchor(db, new CellAnchor(CalendarRef.Overview(DeskWithOneRow), AnnotationAnchorKind.DateHeader, First, 0), notes: 0);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        db.ChangeTracker.AutoDetectChangesEnabled = true;
    }

    private static void AddAnchor(AppDbContext db, CellAnchor anchor, int notes = 3)
    {
        var text = $"P0-06c {anchor.AnchorKey}";
        var freeText = AnnotationRows.FreeText(anchor, text, createdBy: Author, updatedBy: Author);
        db.CalendarFreeTexts.Add(freeText);
        db.CalendarFreeTextRevisions.Add(AnnotationRows.FreeTextRevision(freeText, 1, text, editor: Author));
        for (var n = 0; n < notes; n++)
        {
            var note = AnnotationRows.Note(anchor, $"{text} note {n}", author: Author);
            db.CalendarCellNotes.Add(note);
            db.CalendarCellNoteRevisions.Add(AnnotationRows.NoteRevision(note, 1, note.Text, editor: Author));
        }
    }
}
