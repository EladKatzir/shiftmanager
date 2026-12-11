using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// LEG-05 (PDR-07, NT-49): the personal-data export lists the Overview person-day Free Text and Cell Notes ABOUT the
/// user, in one additive section <c>calendarAnnotationsAboutUser</c>, and nothing else is changed.
///
/// <para>Two families of tests. The first pins what the export already emitted (<see cref="LegacyGolden"/>, captured from
/// the export BEFORE this task, RT-11): a user with no annotations about them gets exactly that text, byte for byte,
/// and so does a user whose only annotations are ones PDR-07 excludes. The second family states what the new section
/// holds and what it must never hold: Shifts/Chores person-day annotations, other people's days, notes the user wrote
/// about others, deleted notes, cleared Free Text, authors, revisions.</para>
///
/// <para>Everything runs on real SQLite (the production LINQ translator) with foreign keys off, as the sibling export
/// tests do. The export service gets a context whose tenant query filters are ON and pinned to a desk that none of the
/// subjects belong to, as a request by an Owner standing on another desk would: an annotation is not company data
/// (no <see cref="IBelongsToCompany"/>, no filter), so nothing may hide it.</para>
/// </summary>
public sealed class UserDataExportAnnotationTests : IDisposable
{
    // ---- people (fixture users; the subject of the export is Alice) ---------------------------------------------
    private const int Alice = 20;
    private const int Bob = 21;
    private const int Carol = 22;
    private const int Dan = 23;

    private const int Desk1 = 1, Desk2 = 2, Desk4 = 4;

    private const string Section = "calendarAnnotationsAboutUser";

    private static readonly DateOnly D = new(2026, 12, 13);

    /// <summary>The export page writes exactly this (ExportUserDataModel.DownloadSingleUserAsync and the batch path).</summary>
    private static readonly JsonSerializerOptions PageOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly Regex ExportedAtValue =
        new("\"exportedAt\": \"[^\"]*\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _seed;
    private readonly AppDbContext _exportDb;
    private readonly UserDataExportService _service;

    public UserDataExportAnnotationTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        _seed = new AppDbContext(options);
        _seed.Database.EnsureCreated();

        _exportDb = new AppDbContext(options, new PinnedTenant(Desk4));
        var roles = new Mock<IRoleService>();
        roles.Setup(r => r.GetUserRolesAsync(It.IsAny<int>())).ReturnsAsync(new List<UserRoleAssignment>());
        _service = new UserDataExportService(_exportDb, NullLogger<UserDataExportService>.Instance, roles.Object);

        AddUser(Alice, Desk1, "alice@leg05.test", "Alice A");
        AddUser(Bob, Desk2, "bob@leg05.test", "Bob B");
        AddUser(Carol, Desk1, "carol@leg05.test", "Carol C");
        AddUser(Dan, Desk2, "dan@leg05.test", "Dan D");
        Save();
    }

    public void Dispose()
    {
        _exportDb.Dispose();
        _seed.Dispose();
        _connection.Dispose();
    }

    // =====================================================================================================================
    // The existing output is unchanged (RT-11)
    // =====================================================================================================================

    [Fact]
    public async Task Export_UserWithoutAnnotations_IsExactlyTheExistingExport()
    {
        SeedLegacyRowsAbout(Alice);

        var json = await ExportJsonAsync(Alice);

        Normalize(json).Should().Be(Normalize(LegacyGolden),
            "PDR-07 is an additive change: a user with no annotations about them must get the export they always got");
        PropertyNames(json).Should().NotContain(Section);
    }

    [Fact]
    public async Task Export_UserWhoseOnlyAnnotationsAreExcludedOnes_IsExactlyTheExistingExport()
    {
        SeedLegacyRowsAbout(Alice);
        SeedEveryExcludedAnnotation();

        var json = await ExportJsonAsync(Alice);

        Normalize(json).Should().Be(Normalize(LegacyGolden),
            "Shifts/Chores person-day, header and duty annotations, other people's days, notes Alice wrote about others, " +
            "deleted notes and a cleared Free Text are not hers to export under PDR-07");
    }

    [Fact]
    public async Task Export_WithAnnotations_IsTheExistingExportPlusTheSectionAtTheEnd()
    {
        SeedLegacyRowsAbout(Alice);
        SeedIncludedAnnotations();
        var with = await ExportJsonAsync(Alice);

        // The same user, the same legacy rows, and no annotation rows at all.
        _seed.CalendarFreeTexts.RemoveRange(_seed.CalendarFreeTexts.ToList());
        _seed.CalendarFreeTextRevisions.RemoveRange(_seed.CalendarFreeTextRevisions.ToList());
        _seed.CalendarCellNotes.RemoveRange(_seed.CalendarCellNotes.ToList());
        _seed.CalendarCellNoteRevisions.RemoveRange(_seed.CalendarCellNoteRevisions.ToList());
        Save();
        var without = await ExportJsonAsync(Alice);

        Normalize(without).Should().Be(Normalize(LegacyGolden));
        var withProperties = TopLevel(with);
        var withoutProperties = TopLevel(without);
        withProperties.Select(p => p.Name).Should().Equal(withoutProperties.Select(p => p.Name).Append(Section),
            "the section is appended after Friendships; no existing field moves");
        withProperties.Where(p => p.Name != Section).Select(p => (p.Name, p.Raw)).Should()
            .Equal(withoutProperties.Select(p => (p.Name, p.Raw)),
                "every existing section (profile, legacy day notes C, on-duty entries, ...) is untouched when annotations exist");
    }

    [Fact]
    public async Task Export_ExistingSectionNames_AreStillAllThere()
    {
        var names = PropertyNames(await ExportJsonAsync(Alice));

        names.Should().Equal("exportedAt", "exportVersion", "profile", "shiftAssignments", "chores", "onDutyEntries",
            "timeOffRequests", "swapRequests", "notifications", "gameScores", "auditLogEntries", "grants", "roleAssignments",
            "dayNotes", "friendships");
    }

    // =====================================================================================================================
    // NT-49: what the section holds
    // =====================================================================================================================

    [Fact]
    public async Task Export_ListsTheOverviewPersonDayFreeTextAndCellNotesAboutTheUser()
    {
        SeedLegacyRowsAbout(Alice);
        SeedIncludedAnnotations();
        // The premise of the cross-desk claim: the export's own context really filters company data (Alice's legacy
        // rows are on Desk1, the context stands on Desk4), so only the unfiltered annotation tables are reachable.
        (await _seed.CalendarTextEntries.CountAsync()).Should().Be(2);
        (await _exportDb.CalendarTextEntries.CountAsync()).Should().Be(0);

        var section = SectionOf(await ExportJsonAsync(Alice));

        var freeTexts = section.GetProperty("freeTexts").EnumerateArray().ToList();
        freeTexts.Select(f => f.GetProperty("text").GetString()).Should()
            .Equal("alice-free-desk2 שלום", "alice-free-desk1\nsecond line");
        freeTexts.Select(f => f.GetProperty("date").GetString()).Should().Equal("2026-12-16", "2026-12-13");
        freeTexts.Select(f => f.GetProperty("updatedAt").GetDateTime()).Should().Equal(At(6), At(5));
        freeTexts.Select(FieldNames).Should().OnlyContain(names => names == "date,text,updatedAt");

        var notes = section.GetProperty("cellNotes").EnumerateArray().ToList();
        notes.Select(n => n.GetProperty("text").GetString()).Should().Equal(
            "carol-next-day", "bob-on-alice-day", "alice-on-own-day", "edited-current-text");
        notes.Select(n => n.GetProperty("date").GetString()).Should().Equal("2026-12-14", "2026-12-13", "2026-12-13", "2026-12-13");
        notes.Select(n => n.GetProperty("createdAt").GetDateTime()).Should().Equal(At(7), At(2), At(3), At(9));
        notes.Select(n => n.GetProperty("updatedAt").GetDateTime()).Should().Equal(At(8), At(2), At(4), At(10));
        notes.Select(FieldNames).Should().OnlyContain(names => names == "date,text,createdAt,updatedAt");
    }

    [Fact]
    public async Task Export_Section_HoldsNothingButTheCurrentTextsAndTheirDates()
    {
        SeedIncludedAnnotations();

        var section = SectionOf(await ExportJsonAsync(Alice));

        // No id, scope key, desk, author, editor, deleter, version, revision or deletion field at any depth.
        AllPropertyNames(section).Distinct().Should().BeEquivalentTo(
            "freeTexts", "cellNotes", "date", "text", "updatedAt", "createdAt");
    }

    [Fact]
    public async Task Export_NeverLeaksAnExcludedAnnotationOrARevisionText()
    {
        SeedIncludedAnnotations();
        SeedEveryExcludedAnnotation();

        var json = await ExportJsonAsync(Alice);

        // Sanity of the arrangement: the section is there and holds Alice's real ones.
        json.Should().Contain("alice-free-desk1");
        foreach (var marker in ExcludedMarkers.Concat(RevisionMarkers))
            json.Should().NotContain(marker, $"'{marker}' must not appear in the personal-data export of Alice");
    }

    [Fact]
    public async Task Export_AnotherAuthorsNoteOnTheUsersDay_IsListedWithoutItsAuthor()
    {
        var anchor = Overview(Desk1, D, Alice);
        AddNote(anchor, "from-bob", author: Bob, createdAt: At(1));
        AddNote(anchor, "from-alice", author: Alice, createdAt: At(2));
        Save();

        var section = SectionOf(await ExportJsonAsync(Alice));

        section.GetProperty("cellNotes").EnumerateArray().Select(n => n.GetProperty("text").GetString()).Should()
            .Equal("from-bob", "from-alice");
        AllPropertyNames(section).Should().NotContain(n => n.Contains("author", StringComparison.OrdinalIgnoreCase)
            || n.Contains("user", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Export_UserWithOnlyNotes_StillCarriesBothListsOfTheSection()
    {
        AddNote(Overview(Desk1, D, Alice), "only-a-note", author: Bob, createdAt: At(1));
        Save();

        var section = SectionOf(await ExportJsonAsync(Alice));

        section.GetProperty("freeTexts").GetArrayLength().Should().Be(0);
        section.GetProperty("cellNotes").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Export_UserWithOnlyFreeText_StillCarriesBothListsOfTheSection()
    {
        AddFreeText(Overview(Desk1, D, Alice), "only-free-text", updatedAt: At(1));
        Save();

        var section = SectionOf(await ExportJsonAsync(Alice));

        section.GetProperty("freeTexts").GetArrayLength().Should().Be(1);
        section.GetProperty("cellNotes").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Export_AnnotationsAboutOtherPeople_AreNotInTheirNeighboursExport()
    {
        SeedIncludedAnnotations();
        AddFreeText(Overview(Desk2, D, Bob), "bob-own-free", updatedAt: At(1));
        AddNote(Overview(Desk2, D, Bob), "bob-own-note", author: Carol, createdAt: At(1));
        Save();

        var bob = SectionOf(await ExportJsonAsync(Bob)).GetRawText();

        bob.Should().Contain("bob-own-free").And.Contain("bob-own-note");
        bob.Should().NotContain("alice-").And.NotContain("carol-next-day");
        // Carol wrote notes about Alice but nothing is about Carol.
        PropertyNames(await ExportJsonAsync(Carol)).Should().NotContain(Section);
        PropertyNames(await ExportJsonAsync(Dan)).Should().NotContain(Section);
    }

    // =====================================================================================================================
    // NT-49 sad paths: no section
    // =====================================================================================================================

    [Fact]
    public async Task Export_NoAnnotationsAtAll_HasNoSection()
    {
        PropertyNames(await ExportJsonAsync(Alice)).Should().NotContain(Section);
    }

    [Fact]
    public async Task Export_OnlyAClearedFreeText_HasNoSection()
    {
        var cleared = AddFreeText(Overview(Desk1, D, Alice), string.Empty, updatedAt: At(5), version: 2);
        _seed.CalendarFreeTextRevisions.AddRange(
            AnnotationRows.FreeTextRevision(cleared, 1, "REV-WAS-HERE"),
            AnnotationRows.FreeTextRevision(cleared, 2, string.Empty, AnnotationChangeKind.Cleared));
        Save();

        var json = await ExportJsonAsync(Alice);

        PropertyNames(json).Should().NotContain(Section, "an empty Free Text says nothing about the person");
        json.Should().NotContain("REV-WAS-HERE");
    }

    [Fact]
    public async Task Export_OnlyDeletedNotes_HasNoSection()
    {
        var anchor = Overview(Desk1, D, Alice);
        AddDeletedNote(anchor, "DELETED-BY-AUTHOR", author: Bob, NoteDeletionKind.Author, deletedBy: Bob);
        AddDeletedNote(anchor, "DELETED-BY-MODERATOR", author: Carol, NoteDeletionKind.Moderator, deletedBy: Dan);
        Save();

        var json = await ExportJsonAsync(Alice);

        PropertyNames(json).Should().NotContain(Section);
        json.Should().NotContain("DELETED-BY");
    }

    [Fact]
    public async Task Export_OnlyNotesTheUserWroteAboutOthers_HasNoSection()
    {
        AddNote(Overview(Desk1, D, Bob), "ALICE-WROTE-ABOUT-BOB", author: Alice, createdAt: At(1));
        AddFreeText(Overview(Desk1, D, Carol), "ALICE-EDITED-CAROL", updatedAt: At(2), by: Alice);
        Save();

        var json = await ExportJsonAsync(Alice);

        PropertyNames(json).Should().NotContain(Section);
        json.Should().NotContain("ALICE-");
    }

    [Fact]
    public async Task Export_OnlyShiftsAndChoresPersonDayAnnotations_HasNoSection()
    {
        SeedShiftsAndChoresAnnotationsAbout(Alice);

        var json = await ExportJsonAsync(Alice);

        PropertyNames(json).Should().NotContain(Section);
        json.Should().NotContain("SHIFTS-").And.NotContain("CHORES-").And.NotContain("TECH-");
    }

    [Fact]
    public async Task Export_OnlyOverviewAnnotationsOnTheDateHeader_HasNoSection()
    {
        AddFreeText(OverviewHeader(Desk1, D), "HEADER-FREE", updatedAt: At(1));
        AddNote(OverviewHeader(Desk1, D), "HEADER-NOTE", author: Bob, createdAt: At(1));
        Save();

        PropertyNames(await ExportJsonAsync(Alice)).Should().NotContain(Section);
    }

    [Fact]
    public async Task Export_OnlyPersonDayAnchorsCount_EvenWhenASubjectIsRecordedOnAnotherAnchorKind()
    {
        // The export filters on the anchor kind itself, not only on the subject column: a stray subject on a date header
        // (which the annotation service never writes) must not turn a calendar-wide text into "personal data".
        var header = AddFreeText(OverviewHeader(Desk1, D), "HEADER-FREE", updatedAt: At(1));
        header.SubjectUserId = Alice;
        var headerNote = AddNote(OverviewHeader(Desk1, D), "HEADER-NOTE", author: Bob, createdAt: At(1));
        headerNote.SubjectUserId = Alice;
        Save();

        var json = await ExportJsonAsync(Alice);

        PropertyNames(json).Should().NotContain(Section);
        json.Should().NotContain("HEADER-");
    }

    // =====================================================================================================================
    // The switch, the batch
    // =====================================================================================================================

    [Fact]
    public async Task Export_IgnoresTheAnnotationSwitch()
    {
        // The export takes no switch at all: a rollback must never hide stored personal data (documented exception).
        typeof(UserDataExportService).GetConstructors().Single().GetParameters().Select(p => p.ParameterType)
            .Should().NotContain(new[] { typeof(IAnnotationFeature), typeof(IFeatureFlagService) });

        // And the premise made concrete: the global switch row exists and is OFF, yet the section is there.
        _seed.FeatureFlags.Add(new FeatureFlag
        {
            Name = FeatureFlagSeed.Flags.CalendarAnnotations,
            IsEnabled = false,
            CreatedAt = At(1),
            UpdatedAt = At(1)
        });
        AddNote(Overview(Desk1, D, Alice), "kept-after-rollback", author: Bob, createdAt: At(1));
        Save();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns((string k) => new LocalizedString(k, k));
        var feature = new AnnotationFeature(
            new FeatureFlagService(_seed, cache, NullLogger<FeatureFlagService>.Instance, localizer.Object));
        (await feature.IsEnabledAsync()).Should().BeFalse("the switch is off in this arrangement");

        var section = SectionOf(await ExportJsonAsync(Alice));

        section.GetProperty("cellNotes").EnumerateArray().Select(n => n.GetProperty("text").GetString()).Should()
            .Equal("kept-after-rollback");
    }

    [Fact]
    public async Task Export_InABatch_CarriesTheSectionOnlyForTheUsersWhoHaveAnnotations()
    {
        AddNote(Overview(Desk1, D, Alice), "alice-in-batch", author: Bob, createdAt: At(1));
        Save();
        var results = new List<object>
        {
            (await _service.ExportUserDataAsync(Alice))!,
            (await _service.ExportUserDataAsync(Carol))!
        };

        // Exactly what ExportUserDataModel.OnPostExportBatchAsync serializes.
        var json = JsonSerializer.Serialize(new
        {
            ExportedAt = DateTime.UtcNow,
            ExportVersion = "1.0",
            TotalUsers = results.Count,
            Users = results
        }, PageOptions);

        using var doc = JsonDocument.Parse(json);
        var users = doc.RootElement.GetProperty("users").EnumerateArray().ToList();
        users[0].TryGetProperty(Section, out _).Should().BeTrue();
        users[1].TryGetProperty(Section, out _).Should().BeFalse();
    }

    [Fact]
    public async Task Export_UnknownUser_IsStillNull()
    {
        AddNote(Overview(Desk1, D, 999), "orphan", author: Bob, createdAt: At(1));
        Save();

        (await _service.ExportUserDataAsync(999)).Should().BeNull();
    }

    // =====================================================================================================================
    // Arrangement
    // =====================================================================================================================

    /// <summary>The markers of every annotation PDR-07 excludes (never included in <see cref="SeedIncludedAnnotations"/>).</summary>
    private static readonly string[] ExcludedMarkers =
    {
        "DELETED-BY-AUTHOR", "DELETED-BY-MODERATOR", "SHIFTS-FREE", "SHIFTS-NOTE", "SHIFTS-TAB-NOTE",
        "TECH-FREE", "CHORES-FREE", "CHORES-NOTE", "HEADER-FREE", "HEADER-NOTE", "DUTY-FREE", "BOB-DAY-FREE",
        "BOB-DAY-NOTE", "DAN-DAY-FREE", "ALICE-WROTE-ABOUT-BOB", "ALICE-EDITED-CAROL"
    };

    /// <summary>Older revision texts: history is not exported.</summary>
    private static readonly string[] RevisionMarkers = { "REV-ORIGINAL-TEXT", "REV-SECOND-TEXT", "REV-WAS-HERE", "REV-BEFORE-CLEAR" };

    /// <summary>Alice's own annotations on the Overview calendar: two desks, a Free Text each, notes by three authors (one
    /// of them Alice herself), one edited note with history. Texts are lower case; excluded ones are upper case.</summary>
    private void SeedIncludedAnnotations()
    {
        AddFreeText(Overview(Desk1, D, Alice), "alice-free-desk1\nsecond line", updatedAt: At(5), createdAt: At(1), by: Carol);
        AddFreeText(Overview(Desk2, D.AddDays(3), Alice), "alice-free-desk2 שלום", updatedAt: At(6));

        var day = Overview(Desk1, D, Alice);
        AddNote(day, "bob-on-alice-day", author: Bob, createdAt: At(2));
        AddNote(day, "alice-on-own-day", author: Alice, createdAt: At(3), updatedAt: At(4));
        AddNote(Overview(Desk1, D.AddDays(1), Alice), "carol-next-day", author: Carol, createdAt: At(7), updatedAt: At(8));

        var edited = AddNote(Overview(Desk2, D, Alice), "edited-current-text", author: Bob, createdAt: At(9), updatedAt: At(10), version: 3);
        _seed.CalendarCellNoteRevisions.AddRange(
            AnnotationRows.NoteRevision(edited, 1, "REV-ORIGINAL-TEXT"),
            AnnotationRows.NoteRevision(edited, 2, "REV-SECOND-TEXT", AnnotationChangeKind.Edited, editor: Bob),
            AnnotationRows.NoteRevision(edited, 3, "edited-current-text", AnnotationChangeKind.Edited, editor: Bob));
        Save();
    }

    /// <summary>One of every annotation kind PDR-07 leaves out, several of them about or by Alice.</summary>
    private void SeedEveryExcludedAnnotation()
    {
        // Cleared Free Text (the row and its history are kept, the text is empty).
        var cleared = AddFreeText(Overview(Desk1, D.AddDays(2), Alice), string.Empty, updatedAt: At(5), version: 2);
        _seed.CalendarFreeTextRevisions.AddRange(
            AnnotationRows.FreeTextRevision(cleared, 1, "REV-BEFORE-CLEAR"),
            AnnotationRows.FreeTextRevision(cleared, 2, string.Empty, AnnotationChangeKind.Cleared));

        // Deleted notes about her, by the author and by a moderator.
        var day = Overview(Desk1, D, Alice);
        AddDeletedNote(day, "DELETED-BY-AUTHOR", author: Bob, NoteDeletionKind.Author, deletedBy: Bob);
        AddDeletedNote(day, "DELETED-BY-MODERATOR", author: Carol, NoteDeletionKind.Moderator, deletedBy: Dan);

        SeedShiftsAndChoresAnnotationsAbout(Alice);

        // Date header and duty row of other calendars: no subject.
        AddFreeText(OverviewHeader(Desk1, D), "HEADER-FREE", updatedAt: At(1));
        AddNote(OverviewHeader(Desk1, D), "HEADER-NOTE", author: Bob, createdAt: At(1));
        AddFreeText(new CellAnchor(CalendarRef.OnDuty(1), AnnotationAnchorKind.DutySlot, D, 5), "DUTY-FREE", updatedAt: At(1));

        // Other people's days.
        AddFreeText(Overview(Desk1, D, Bob), "BOB-DAY-FREE", updatedAt: At(1), by: Alice);
        AddNote(Overview(Desk1, D, Bob), "BOB-DAY-NOTE", author: Carol, createdAt: At(1));
        AddFreeText(Overview(Desk2, D, Dan), "DAN-DAY-FREE", updatedAt: At(1));

        // Notes Alice wrote (and Free Text she edited) about others.
        AddNote(Overview(Desk1, D, Bob), "ALICE-WROTE-ABOUT-BOB", author: Alice, createdAt: At(1));
        AddFreeText(Overview(Desk1, D, Carol), "ALICE-EDITED-CAROL", updatedAt: At(2), by: Alice);

        Save();

        // A marker nobody seeds would make the "never leaks" test vacuous: every one must really be in the database.
        var seeded = _seed.CalendarFreeTexts.Select(f => f.Text).ToList()
            .Concat(_seed.CalendarCellNotes.Select(n => n.Text).ToList()).ToHashSet();
        foreach (var marker in ExcludedMarkers)
            seeded.Should().Contain(marker);
    }

    private void SeedShiftsAndChoresAnnotationsAbout(int person)
    {
        AddFreeText(new CellAnchor(CalendarRef.Shifts(1, 1), AnnotationAnchorKind.PersonDay, D, person), "SHIFTS-FREE", updatedAt: At(1));
        AddNote(new CellAnchor(CalendarRef.Shifts(1, 1), AnnotationAnchorKind.PersonDay, D, person), "SHIFTS-NOTE", author: Bob, createdAt: At(1));
        AddNote(new CellAnchor(CalendarRef.Shifts(1, 1, tabId: 1), AnnotationAnchorKind.PersonDay, D, person), "SHIFTS-TAB-NOTE", author: Bob, createdAt: At(1));
        AddFreeText(new CellAnchor(CalendarRef.Shifts(6, null), AnnotationAnchorKind.PersonDay, D, person), "TECH-FREE", updatedAt: At(1));
        AddFreeText(new CellAnchor(CalendarRef.Chores(1), AnnotationAnchorKind.PersonDay, D, person), "CHORES-FREE", updatedAt: At(1));
        AddNote(new CellAnchor(CalendarRef.Chores(1), AnnotationAnchorKind.PersonDay, D, person), "CHORES-NOTE", author: Bob, createdAt: At(1));
        Save();
    }

    /// <summary>The legacy rows of <paramref name="person"/> that <see cref="LegacyGolden"/> was captured from: an Overview
    /// day note (C, exported), a Quick Entry (never exported), an on-duty entry with notes (exported), and one row each in
    /// the shift assignment, chore, time-off, notification, game score, audit log and friendship sections. Every timestamp
    /// is explicit, so the golden is deterministic.</summary>
    private void SeedLegacyRowsAbout(int person)
    {
        _seed.CalendarTextEntries.AddRange(
            new CalendarTextEntry
            {
                Id = 1, UserId = person, Date = D, Text = "legacy overview note", CompanyId = Desk1, CreatedByUserId = Bob,
                CreatedAt = At(3), EntryType = CalendarTextEntryType.OverviewNote
            },
            new CalendarTextEntry
            {
                Id = 2, UserId = person, Date = D, Text = "legacy quick entry", CompanyId = Desk1, CreatedByUserId = Bob,
                CreatedAt = At(4), EntryType = CalendarTextEntryType.QuickEntry
            });
        _seed.OnDuties.Add(new OnDuty
        {
            Id = 1, UserId = person, Date = D, Type = 0, Notes = "legacy on-duty note", CreatedBy = Bob, CreatedAt = At(5)
        });

        // One row in most of the other existing sections, so the pin covers their field names, order and format too.
        _seed.ShiftTypes.Add(new ShiftType
        {
            Id = 1, Name = "Morning", Key = ShiftType.KEY_MORNING, MoleculeId = 1, Start = new TimeOnly(7, 0), End = new TimeOnly(15, 0)
        });
        _seed.ShiftInstances.Add(new ShiftInstance { Id = 1, CompanyId = Desk1, ShiftTypeId = 1, WorkDate = D });
        _seed.ShiftAssignments.Add(new ShiftAssignment
        {
            Id = 1, CompanyId = Desk1, ShiftInstanceId = 1, UserId = person, CreatedAt = At(6)
        });
        _seed.Chores.Add(new Chore
        {
            Id = 1, CompanyId = Desk1, UserId = person, Date = D, Title = "Guard Duty", CreatedBy = Bob, CreatedAt = At(7)
        });
        _seed.TimeOffRequests.Add(new TimeOffRequest
        {
            Id = 1, CompanyId = Desk1, UserId = person, StartDate = D, EndDate = D.AddDays(2), Type = TimeOffType.Vacation,
            Reason = "legacy reason", Status = RequestStatus.Pending, CreatedAt = At(8)
        });
        _seed.UserNotifications.Add(new UserNotification
        {
            Id = 1, CompanyId = Desk1, UserId = person, Type = NotificationType.ShiftAdded, Title = "legacy title",
            Message = "legacy notification", CreatedAt = At(9)
        });
        _seed.GameScores.Add(new GameScore
        {
            Id = 1, CompanyId = Desk1, UserId = person, Score = 42, PlayedAt = At(10), CurrentMonth = "2026-12"
        });
        _seed.AuditLogs.Add(new AuditLog
        {
            Id = 1, CompanyId = Desk1, UserId = person, UserEmail = "alice@leg05.test", UserDisplayName = "Alice A",
            Action = "Login", EntityType = "User", EntityId = person, Description = "legacy audit", Timestamp = At(11)
        });
        _seed.UserFriendships.Add(new UserFriendship
        {
            Id = 1, UserId = person, FriendId = Bob, Status = FriendshipStatus.Accepted, RequestedAt = At(12)
        });
        Save();
    }

    private void AddUser(int id, int desk, string email, string displayName) => _seed.Users.Add(new AppUser
    {
        Id = id,
        CompanyId = desk,
        Email = email,
        DisplayName = displayName,
        Role = UserRole.Employee,
        IsActive = true,
        Phone = "050-0000000",
        City = "Haifa"
    });

    private static CellAnchor Overview(int desk, DateOnly date, int person) =>
        new(CalendarRef.Overview(desk), AnnotationAnchorKind.PersonDay, date, person);

    private static CellAnchor OverviewHeader(int desk, DateOnly date) =>
        new(CalendarRef.Overview(desk), AnnotationAnchorKind.DateHeader, date, 0);

    private static DateTime At(int hour) => new(2026, 12, 1, hour, 0, 0, DateTimeKind.Utc);

    private CalendarFreeText AddFreeText(CellAnchor anchor, string text, DateTime updatedAt, int? by = null,
        DateTime? createdAt = null, int version = 1)
    {
        var row = AnnotationRows.FreeText(anchor, text, version, createdBy: by, updatedBy: by);
        row.CreatedAt = createdAt ?? updatedAt;
        row.UpdatedAt = updatedAt;
        _seed.CalendarFreeTexts.Add(row);
        return row;
    }

    private CalendarCellNote AddNote(CellAnchor anchor, string text, int author, DateTime createdAt,
        DateTime? updatedAt = null, int version = 1)
    {
        var row = AnnotationRows.Note(anchor, text, version, author);
        row.CreatedAt = createdAt;
        row.UpdatedAt = updatedAt ?? createdAt;
        _seed.CalendarCellNotes.Add(row);
        return row;
    }

    private CalendarCellNote AddDeletedNote(CellAnchor anchor, string text, int author, NoteDeletionKind kind, int deletedBy)
    {
        var row = AddNote(anchor, text, author, At(1));
        row.DeletedAt = At(11);
        row.DeletedByUserId = deletedBy;
        row.DeletionKind = kind;
        return row;
    }

    private void Save()
    {
        _seed.SaveChanges();
        _seed.ChangeTracker.Clear();
    }

    // ---- reading the export ---------------------------------------------------------------------------------------------

    private async Task<string> ExportJsonAsync(int userId) =>
        JsonSerializer.Serialize(await _service.ExportUserDataAsync(userId), PageOptions);

    /// <summary>Line endings and the one value that is "now" are normalized; nothing else is.</summary>
    private static string Normalize(string json) =>
        ExportedAtValue.Replace(json.Replace("\r\n", "\n"), "\"exportedAt\": \"<exportedAt>\"");

    private static JsonElement SectionOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.TryGetProperty(Section, out var section).Should().BeTrue($"the export must carry '{Section}'");
        return section.Clone();
    }

    private static List<string> PropertyNames(string json) => TopLevel(json).Select(p => p.Name).ToList();

    private static List<(string Name, string Raw)> TopLevel(string json)
    {
        using var doc = JsonDocument.Parse(json);
        // exportedAt is "now": its name and position count, its value does not.
        return doc.RootElement.EnumerateObject()
            .Select(p => (p.Name, Raw: p.Name == "exportedAt" ? string.Empty : p.Value.GetRawText()))
            .ToList();
    }

    private static string FieldNames(JsonElement element) => string.Join(",", element.EnumerateObject().Select(p => p.Name));

    private static IEnumerable<string> AllPropertyNames(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                yield return property.Name;
                foreach (var inner in AllPropertyNames(property.Value))
                    yield return inner;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                foreach (var inner in AllPropertyNames(item))
                    yield return inner;
        }
    }

    private sealed class PinnedTenant : ITenantResolver
    {
        private int _companyId;

        public PinnedTenant(int companyId) => _companyId = companyId;

        public int GetCurrentTenantId() => _companyId;

        public void SetCurrentTenantId(int companyId) => _companyId = companyId;

        public bool HasTenant() => _companyId > 0;

        public int? GetDirectorSelectedMoleculeId() => null;
    }

    // =====================================================================================================================
    // Golden: the personal-data export of Alice with the legacy rows of SeedLegacyRowsAbout, as the export produced it
    // BEFORE LEG-05 (base commit 6e229bf), serialized with the export page's options.
    // =====================================================================================================================

    private const string LegacyGolden = """
        {
          "exportedAt": "<exportedAt>",
          "exportVersion": "1.0",
          "profile": {
            "id": 20,
            "companyId": 1,
            "email": "alice@leg05.test",
            "displayName": "Alice A",
            "preferredName": null,
            "role": 2,
            "isActive": true,
            "phone": "050-0000000",
            "city": "Haifa",
            "dateOfBirth": null,
            "jobTitle": null,
            "hireDate": null,
            "skills": null,
            "certifications": null,
            "rank": 0,
            "emergencyContactName": null,
            "emergencyContactPhone": null,
            "emergencyContactRelation": null,
            "avatarFileName": null,
            "profileLastUpdated": null,
            "jobTypeId": null,
            "departmentId": null,
            "failedLoginAttempts": 0,
            "lockoutEnd": null,
            "lastLoginAttempt": null
          },
          "shiftAssignments": [
            {
              "id": 1,
              "shiftInstanceId": 1,
              "shiftDate": "2026-12-13",
              "shiftType": "Morning Shift",
              "createdAt": "2026-12-01T06:00:00"
            }
          ],
          "chores": [
            {
              "id": 1,
              "date": "2026-12-13",
              "choreType": "Unknown",
              "canceledAt": null,
              "canceledBy": null,
              "createdAt": "2026-12-01T07:00:00"
            }
          ],
          "onDutyEntries": [
            {
              "id": 1,
              "date": "2026-12-13",
              "type": 0,
              "notes": "legacy on-duty note",
              "createdAt": "2026-12-01T05:00:00"
            }
          ],
          "timeOffRequests": [
            {
              "id": 1,
              "startDate": "2026-12-13",
              "endDate": "2026-12-15",
              "type": 0,
              "reason": "legacy reason",
              "status": 0,
              "createdAt": "2026-12-01T08:00:00",
              "approverId": null
            }
          ],
          "swapRequests": [],
          "notifications": [
            {
              "id": 1,
              "type": 0,
              "message": "legacy notification",
              "createdAt": "2026-12-01T09:00:00",
              "readAt": null
            }
          ],
          "gameScores": [
            {
              "id": 1,
              "score": 42,
              "playedAt": "2026-12-01T10:00:00"
            }
          ],
          "auditLogEntries": [
            {
              "id": 1,
              "action": "Login",
              "entityType": "User",
              "entityId": 20,
              "description": "legacy audit",
              "timestamp": "2026-12-01T11:00:00"
            }
          ],
          "grants": [],
          "roleAssignments": [],
          "dayNotes": [
            {
              "id": 1,
              "date": "2026-12-13",
              "text": "legacy overview note",
              "createdAt": "2026-12-01T03:00:00"
            }
          ],
          "friendships": [
            {
              "id": 1,
              "userId": 20,
              "friendId": 21,
              "status": 1,
              "requestedAt": "2026-12-01T12:00:00"
            }
          ]
        }
        """;
}
