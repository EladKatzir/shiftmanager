using System.Data.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Models.Support;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// FND-03: <see cref="CalendarAnnotationService"/> on a REAL SQLite database with foreign keys enforced (never the
/// InMemory provider). Every operation runs on a fresh context, as one request would; the race tests put a competing
/// writer between a service's read and its save with a <see cref="SaveChangesInterceptor"/>, and the range test counts
/// the SQL it sends with a <see cref="DbCommandInterceptor"/>.
/// </summary>
public sealed class CalendarAnnotationServiceTests : IAsyncLifetime
{
    private SqliteDbContextFixture _fx = null!;
    private readonly List<AppDbContext> _contexts = new();
    private readonly SettableClock _clock = new(new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero));

    private static readonly DateOnly Today = new(2026, 12, 11);
    private static readonly DateOnly D = new(2026, 12, 13);

    private const int Area = 1, Molecule = 1, Desk = 1, JobType = 1;
    private const int ShiftTypeMorning = 1;
    private const int TabGeo = 1, TabTacti = 2, TabOldInactive = 3, TabGone = 4;
    private const int Subject = 10, Author = 11, Editor = 12, Moderator = 13, Other = 14;

    private static readonly CalendarRef All = CalendarRef.Shifts(Molecule, JobType);
    private static readonly CalendarRef Geo = CalendarRef.Shifts(Molecule, JobType, TabGeo);
    private static readonly CalendarRef Tacti = CalendarRef.Shifts(Molecule, JobType, TabTacti);
    private static readonly CalendarRef Old = CalendarRef.Shifts(Molecule, JobType, TabOldInactive);
    private static readonly CalendarRef Gone = CalendarRef.Shifts(Molecule, JobType, TabGone);

    private static CellAnchor Header(CalendarRef cal, DateOnly? date = null) =>
        new(cal, AnnotationAnchorKind.DateHeader, date ?? D, 0);

    public async Task InitializeAsync()
    {
        _fx = await SqliteDbContextFixture.CreateAsync();
        await SeedAsync(_fx.Db);
    }

    public async Task DisposeAsync()
    {
        foreach (var ctx in _contexts) await ctx.DisposeAsync();
        await _fx.DisposeAsync();
    }

    // =============================================================================================================
    // Free Text: create, edit, conflict, no change, clear
    // =============================================================================================================

    [Fact]
    public async Task SaveFreeText_NoRowAndBaseZero_CreatesVersion1_WithACreatedRevision()
    {
        var result = await Svc().SaveFreeTextAsync(Header(All), "Big boss visiting", 0, Author);

        result.Should().BeOfType<SaveResult.Saved>().Which.Version.Should().Be(1);
        ((SaveResult.Saved)result).SavedAt.Should().Be(_clock.GetUtcNow().UtcDateTime);
        await using var read = _fx.CreateContext();
        var row = await read.CalendarFreeTexts.SingleAsync();
        row.Text.Should().Be("Big boss visiting");
        row.Version.Should().Be(1);
        row.ScopeKey.Should().Be("shifts:1:1");
        row.CalendarKey.Should().Be("shifts:1:1");
        row.CalendarKind.Should().Be(AnnotationCalendarKind.Shifts);
        row.MoleculeId.Should().Be(Molecule);
        row.JobTypeId.Should().Be(JobType);
        row.CreatedByUserId.Should().Be(Author);
        row.UpdatedByUserId.Should().Be(Author);
        row.CreatedAt.Should().Be(_clock.GetUtcNow().UtcDateTime);
        var revision = await read.CalendarFreeTextRevisions.SingleAsync();
        revision.Version.Should().Be(1);
        revision.ChangeKind.Should().Be(AnnotationChangeKind.Created);
        revision.Text.Should().Be("Big boss visiting");
        revision.EditorUserId.Should().Be(Author);
    }

    [Fact]
    public async Task SaveFreeText_WithTheCurrentBase_StoresVersion2_AndAnEditedRevision()
    {
        await Svc().SaveFreeTextAsync(Header(All), "v1", 0, Author);
        _clock.Advance(TimeSpan.FromMinutes(5));

        var result = await Svc().SaveFreeTextAsync(Header(All), "v2", 1, Editor);

        result.Should().BeOfType<SaveResult.Saved>().Which.Version.Should().Be(2);
        await using var read = _fx.CreateContext();
        var row = await read.CalendarFreeTexts.SingleAsync();
        (row.Text, row.Version, row.UpdatedByUserId, row.CreatedByUserId).Should().Be(("v2", 2, Editor, Author));
        row.UpdatedAt.Should().Be(_clock.GetUtcNow().UtcDateTime);
        row.CreatedAt.Should().Be(_clock.GetUtcNow().UtcDateTime.AddMinutes(-5));
        var revisions = await read.CalendarFreeTextRevisions.OrderBy(r => r.Version).ToListAsync();
        revisions.Select(r => (r.Version, r.Text, r.ChangeKind)).Should().Equal(
            (1, "v1", AnnotationChangeKind.Created), (2, "v2", AnnotationChangeKind.Edited));
    }

    [Fact]
    public async Task SaveFreeText_WithAStaleBase_IsAConflict_CarryingTheServerText_AndWritesNothing()
    {
        await Svc().SaveFreeTextAsync(Header(All), "v1", 0, Author);
        await Svc().SaveFreeTextAsync(Header(All), "v2 by editor", 1, Editor);

        var result = await Svc().SaveFreeTextAsync(Header(All), "mine", 1, Author);

        var server = result.Should().BeOfType<SaveResult.Conflict>().Which.Server;
        (server.Text, server.Version, server.UpdatedByUserId, server.UpdatedByName)
            .Should().Be(("v2 by editor", 2, Editor, "User 12"));
        await using var read = _fx.CreateContext();
        (await read.CalendarFreeTexts.SingleAsync()).Text.Should().Be("v2 by editor");
        (await read.CalendarFreeTextRevisions.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task SaveFreeText_BaseZeroOnAnExistingRow_OrABaseOnNoRow_IsAConflict()
    {
        await Svc().SaveFreeTextAsync(Header(All), "v1", 0, Author);

        var onExisting = await Svc().SaveFreeTextAsync(Header(All), "again", 0, Editor);
        onExisting.Should().BeOfType<SaveResult.Conflict>().Which.Server.Version.Should().Be(1);

        var onMissing = await Svc().SaveFreeTextAsync(Header(All, D.AddDays(1)), "x", 3, Editor);
        var server = onMissing.Should().BeOfType<SaveResult.Conflict>().Which.Server;
        (server.Text, server.Version).Should().Be(("", 0));
        await using var read = _fx.CreateContext();
        (await read.CalendarFreeTexts.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task SaveFreeText_IdenticalTextAfterNormalization_IsNoChange_AndAddsNoRevision()
    {
        await Svc().SaveFreeTextAsync(Header(All), "line one\nline two", 0, Author);

        var result = await Svc().SaveFreeTextAsync(Header(All), "  line one\r\nline two \u0007 ", 1, Editor);

        result.Should().BeOfType<SaveResult.NoChange>();
        await using var read = _fx.CreateContext();
        var row = await read.CalendarFreeTexts.SingleAsync();
        (row.Version, row.UpdatedByUserId).Should().Be((1, Author));
        (await read.CalendarFreeTextRevisions.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task SaveFreeText_EmptyOnNoRow_IsNoChange_AndCreatesNothing()
    {
        var result = await Svc().SaveFreeTextAsync(Header(All), "   ", 0, Author);

        result.Should().BeOfType<SaveResult.NoChange>();
        await using var read = _fx.CreateContext();
        (await read.CalendarFreeTexts.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ClearingFreeText_AddsAClearedRevision_KeepsTheRow_AndTheRangeOmitsIt()
    {
        await Svc().SaveFreeTextAsync(Header(All), "v1", 0, Author);

        var result = await Svc().SaveFreeTextAsync(Header(All), "", 1, Editor);

        result.Should().BeOfType<SaveResult.Saved>().Which.Version.Should().Be(2);
        await using (var read = _fx.CreateContext())
        {
            var row = await read.CalendarFreeTexts.SingleAsync();
            (row.Text, row.Version).Should().Be(("", 2));
            (await read.CalendarFreeTextRevisions.OrderBy(r => r.Version).Select(r => r.ChangeKind).ToListAsync())
                .Should().Equal(AnnotationChangeKind.Created, AnnotationChangeKind.Cleared);
        }

        var range = await Svc().GetRangeAsync(All, D, D);
        range.Cells.Should().BeEmpty();

        var cell = await Svc().GetCellAsync(Header(All));
        cell.FreeText.Should().NotBeNull();
        (cell.FreeText!.Text, cell.FreeText.Version).Should().Be(("", 2));
    }

    // =============================================================================================================
    // Free Text: history and restore
    // =============================================================================================================

    [Fact]
    public async Task HappyPath_V1ThenV2_HistoryShowsBoth_RestoreV1_IsV3CarryingV1sText()
    {
        await Svc().SaveFreeTextAsync(Header(All), "first", 0, Author);
        await Svc().SaveFreeTextAsync(Header(All), "second", 1, Editor);

        var before = await Svc().GetFreeTextHistoryAsync(Header(All));
        before.Select(r => (r.Version, r.Text)).Should().Equal((2, "second"), (1, "first"));
        before[0].EditorName.Should().Be("User 12");

        var restore = await Svc().RestoreFreeTextAsync(Header(All), 1, 2, Moderator);

        restore.Should().BeOfType<SaveResult.Saved>().Which.Version.Should().Be(3);
        var history = await Svc().GetFreeTextHistoryAsync(Header(All));
        history.Select(r => (r.Version, r.Text, r.ChangeKind, r.RestoredFromVersion)).Should().Equal(
            (3, "first", AnnotationChangeKind.Restored, (int?)1),
            (2, "second", AnnotationChangeKind.Edited, (int?)null),
            (1, "first", AnnotationChangeKind.Created, (int?)null));
        history[0].EditorUserId.Should().Be(Moderator);
        (await Svc().GetCellAsync(Header(All))).FreeText!.Text.Should().Be("first");
    }

    [Fact]
    public async Task RestoreFreeText_UnknownVersion_IsVersionNotFound_AndAStaleBase_IsAConflict()
    {
        await Svc().SaveFreeTextAsync(Header(All), "first", 0, Author);
        await Svc().SaveFreeTextAsync(Header(All), "second", 1, Author);

        (await Svc().RestoreFreeTextAsync(Header(All), 9, 2, Author))
            .Should().Be(new SaveResult.Invalid(AnnotationErrorKeys.VersionNotFound));
        (await Svc().RestoreFreeTextAsync(Header(All, D.AddDays(1)), 1, 0, Author))
            .Should().Be(new SaveResult.Invalid(AnnotationErrorKeys.VersionNotFound));
        (await Svc().RestoreFreeTextAsync(Header(All), 1, 1, Author))
            .Should().BeOfType<SaveResult.Conflict>().Which.Server.Text.Should().Be("second");
        (await Svc().RestoreFreeTextAsync(Header(All), 2, 2, Author))
            .Should().BeOfType<SaveResult.NoChange>();

        await using var read = _fx.CreateContext();
        (await read.CalendarFreeTextRevisions.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task FreeTextHistory_OfACellWithoutFreeText_IsEmpty()
    {
        (await Svc().GetFreeTextHistoryAsync(Header(All))).Should().BeEmpty();
    }

    // =============================================================================================================
    // Free Text: races
    // =============================================================================================================

    [Fact]
    public async Task ConcurrentInsertRace_TheLoserGetsAConflictWithTheWinner_AndOnlyOneRowExists()
    {
        var race = new BeforeFirstSave(async () =>
        {
            // Another request inserts the same anchor after the loser looked and found no row.
            var winner = await Svc().SaveFreeTextAsync(Header(All), "winner", 0, Editor);
            winner.Should().BeOfType<SaveResult.Saved>();
        });
        var loserContext = Context(race);
        var loser = new CalendarAnnotationService(loserContext, _clock);

        var result = await loser.SaveFreeTextAsync(Header(All), "loser", 0, Author);

        race.Fired.Should().BeTrue();
        var server = result.Should().BeOfType<SaveResult.Conflict>().Which.Server;
        (server.Text, server.Version, server.UpdatedByUserId).Should().Be(("winner", 1, Editor));
        await using (var read = _fx.CreateContext())
        {
            (await read.CalendarFreeTexts.Select(f => f.Text).ToListAsync()).Should().Equal("winner");
            (await read.CalendarFreeTextRevisions.CountAsync()).Should().Be(1);
        }

        // The loser's context is still usable: "Keep mine" resends with the server version.
        (await loser.SaveFreeTextAsync(Header(All), "loser", server.Version, Author))
            .Should().BeOfType<SaveResult.Saved>().Which.Version.Should().Be(2);
    }

    [Fact]
    public async Task ConcurrentEditRace_TheConcurrencyTokenTurnsTheLosingUpdateIntoAConflict()
    {
        await Svc().SaveFreeTextAsync(Header(All), "v1", 0, Author);
        var race = new BeforeFirstSave(async () =>
        {
            (await Svc().SaveFreeTextAsync(Header(All), "editor wins", 1, Editor))
                .Should().BeOfType<SaveResult.Saved>();
        });
        var loser = new CalendarAnnotationService(Context(race), _clock);

        var result = await loser.SaveFreeTextAsync(Header(All), "author loses", 1, Author);

        race.Fired.Should().BeTrue();
        var server = result.Should().BeOfType<SaveResult.Conflict>().Which.Server;
        (server.Text, server.Version).Should().Be(("editor wins", 2));
        await using var read = _fx.CreateContext();
        (await read.CalendarFreeTexts.SingleAsync()).Text.Should().Be("editor wins");
        (await read.CalendarFreeTextRevisions.CountAsync()).Should().Be(2);
    }

    // =============================================================================================================
    // Normalization, limits, anchor data rules
    // =============================================================================================================

    [Theory]
    [InlineData("a\r\nb", "a\nb")]
    [InlineData("a\rb", "a\nb")]
    [InlineData("  padded \t ", "padded")]
    [InlineData("tab\tinside", "tab\tinside")]
    [InlineData("bell\u0007null\u0000esc\u001b", "bellnullesc")]
    [InlineData("\u0001 leading control", "leading control")]
    [InlineData("\r\n\r\n", "")]
    [InlineData(null, "")]
    [InlineData("עברית\r\nשורה", "עברית\nשורה")]
    public void Normalize_TrimsUnifiesLineEndsAndDropsC0ControlsExceptLfAndTab(string? input, string expected)
    {
        AnnotationTextNormalizer.Normalize(input).Should().Be(expected);
    }

    [Fact]
    public async Task FreeText_AtTheLimitAfterNormalization_IsSaved_OneMoreCharacter_IsTooLong()
    {
        var atLimit = "  " + new string('a', AnnotationTextNormalizer.FreeTextMaxLength) + "\u0007  ";
        (await Svc().SaveFreeTextAsync(Header(All), atLimit, 0, Author)).Should().BeOfType<SaveResult.Saved>();

        var over = new string('b', AnnotationTextNormalizer.FreeTextMaxLength + 1);
        (await Svc().SaveFreeTextAsync(Header(All, D.AddDays(1)), over, 0, Author))
            .Should().Be(new SaveResult.Invalid(AnnotationErrorKeys.TooLong));
        AnnotationTextNormalizer.FreeTextMaxLength.Should().Be(1000);
        AnnotationTextNormalizer.CellNoteMaxLength.Should().Be(2000);
    }

    [Fact]
    public async Task CellNote_AtTheLimit_IsCreated_OneMoreCharacter_IsTooLong_AndEmptyIsRefused()
    {
        (await Svc().CreateNoteAsync(Header(All), new string('a', 2000), Author)).Should().BeOfType<NoteResult.Saved>();
        (await Svc().CreateNoteAsync(Header(All), new string('a', 2001), Author))
            .Should().Be(new NoteResult.Invalid(AnnotationErrorKeys.TooLong));
        (await Svc().CreateNoteAsync(Header(All), " \r\n\u0007 ", Author))
            .Should().Be(new NoteResult.Invalid(AnnotationErrorKeys.Empty));
        await using var read = _fx.CreateContext();
        (await read.CalendarCellNotes.CountAsync()).Should().Be(1);
    }

    public static TheoryData<string, string> BadAnchors() => new()
    {
        // case name (the anchor is built in the test), expected key
        { "header-target", AnnotationErrorKeys.InvalidAnchor },
        { "slot-on-chores", AnnotationErrorKeys.InvalidAnchor },
        { "duty-on-shifts", AnnotationErrorKeys.InvalidAnchor },
        { "person-on-onduty", AnnotationErrorKeys.InvalidAnchor },
        { "person-zero", AnnotationErrorKeys.InvalidAnchor },
        { "before-2000", AnnotationErrorKeys.DateOutOfRange },
        { "after-two-years", AnnotationErrorKeys.DateOutOfRange }
    };

    [Theory]
    [MemberData(nameof(BadAnchors))]
    public async Task WritesOnAnImpossibleAnchorOrDate_AreRefused_WithTheirErrorKey(string @case, string key)
    {
        var anchor = @case switch
        {
            "header-target" => new CellAnchor(All, AnnotationAnchorKind.DateHeader, D, 5),
            "slot-on-chores" => new CellAnchor(CalendarRef.Chores(Molecule), AnnotationAnchorKind.ShiftSlot, D, ShiftTypeMorning),
            "duty-on-shifts" => new CellAnchor(All, AnnotationAnchorKind.DutySlot, D, 0),
            "person-on-onduty" => new CellAnchor(CalendarRef.OnDuty(Area), AnnotationAnchorKind.PersonDay, D, Subject),
            "person-zero" => new CellAnchor(All, AnnotationAnchorKind.PersonDay, D, 0),
            "before-2000" => Header(All, new DateOnly(1999, 12, 31)),
            _ => Header(All, Today.AddYears(2).AddDays(1))
        };

        (await Svc().SaveFreeTextAsync(anchor, "x", 0, Author)).Should().Be(new SaveResult.Invalid(key));
        (await Svc().CreateNoteAsync(anchor, "x", Author)).Should().Be(new NoteResult.Invalid(key));
        await using var read = _fx.CreateContext();
        (await read.CalendarFreeTexts.CountAsync()).Should().Be(0);
        (await read.CalendarCellNotes.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task TheDateWindowEdges_AndADutySlotWithTypeValueZero_AreAccepted()
    {
        (await Svc().SaveFreeTextAsync(Header(All, new DateOnly(2000, 1, 1)), "old", 0, Author))
            .Should().BeOfType<SaveResult.Saved>();
        (await Svc().SaveFreeTextAsync(Header(All, Today.AddYears(2)), "far", 0, Author))
            .Should().BeOfType<SaveResult.Saved>();
        (await Svc().SaveFreeTextAsync(new CellAnchor(CalendarRef.OnDuty(Area), AnnotationAnchorKind.DutySlot, D, 0),
            "hakam", 0, Author)).Should().BeOfType<SaveResult.Saved>();
    }

    [Fact]
    public async Task WritesFillTheTypedAnchorColumns_AndSnapshotTheTabName()
    {
        await Svc().SaveFreeTextAsync(new CellAnchor(Geo, AnnotationAnchorKind.PersonDay, D, Subject), "p", 0, Author);
        await Svc().CreateNoteAsync(new CellAnchor(Geo, AnnotationAnchorKind.ShiftSlot, D, ShiftTypeMorning), "s", Author);
        await Svc().SaveFreeTextAsync(new CellAnchor(CalendarRef.Overview(Desk), AnnotationAnchorKind.PersonDay, D, Subject), "o", 0, Author);

        await using var read = _fx.CreateContext();
        var person = await read.CalendarFreeTexts.SingleAsync(f => f.ScopeKey == "shifts:1:1:tab1");
        (person.CalendarKey, person.TabId, person.TabNameEn, person.TabNameHe, person.SubjectUserId, person.ShiftTypeId)
            .Should().Be(("shifts:1:1", (int?)TabGeo, "Geo", "גאו", (int?)Subject, (int?)null));
        var slot = await read.CalendarCellNotes.SingleAsync();
        (slot.ShiftTypeId, slot.SubjectUserId, slot.TabNameEn, slot.AuthorUserId).Should().Be(((int?)ShiftTypeMorning, (int?)null, "Geo", (int?)Author));
        var overview = await read.CalendarFreeTexts.SingleAsync(f => f.ScopeKey == "overview:1");
        (overview.DeskCompanyId, overview.CalendarKind, overview.MoleculeId, overview.TabId)
            .Should().Be(((int?)Desk, AnnotationCalendarKind.Overview, (int?)null, (int?)null));
    }

    // =============================================================================================================
    // Preview
    // =============================================================================================================

    [Fact]
    public void Preview_ShortTextIsWhole_LongTextIsCutOnAWordBoundary_AndFlagsHasMore()
    {
        AnnotationTextNormalizer.BuildPreview("short").Should().Be(("short", false));

        var words = string.Join(' ', Enumerable.Repeat("word", 60)); // 299 characters
        var (preview, hasMore) = AnnotationTextNormalizer.BuildPreview(words);
        hasMore.Should().BeTrue();
        preview.Length.Should().BeLessThanOrEqualTo(AnnotationTextNormalizer.PreviewMaxLength);
        preview.Should().EndWith("word").And.NotEndWith(" ");
        words.Should().StartWith(preview);
        words[preview.Length].Should().Be(' ');

        var exact = new string('x', 200);
        AnnotationTextNormalizer.BuildPreview(exact).Should().Be((exact, false));
    }

    [Fact]
    public void Preview_ASingleOverlongWord_IsCutHard_AndMoreThanTwoLines_IsHasMoreEvenWhenShort()
    {
        var (hard, hardMore) = AnnotationTextNormalizer.BuildPreview(new string('y', 300));
        (hard.Length, hardMore).Should().Be((200, true));

        AnnotationTextNormalizer.BuildPreview("one\ntwo").Should().Be(("one\ntwo", false));
        AnnotationTextNormalizer.BuildPreview("one\ntwo\nthree").Should().Be(("one\ntwo\nthree", true));
    }

    [Fact]
    public async Task Range_ReturnsThePreviewAndVersionOfTheViewedLevel()
    {
        var longText = string.Join(' ', Enumerable.Repeat("visit", 50));
        await Svc().SaveFreeTextAsync(Header(All), longText, 0, Author);
        await Svc().SaveFreeTextAsync(Header(All), "edit " + longText, 1, Author);

        var range = await Svc().GetRangeAsync(All, D, D);

        var cell = range.Cells[(AnnotationAnchorKind.DateHeader, D, 0)];
        cell.FreeTextVersion.Should().Be(2);
        cell.FreeTextHasMore.Should().BeTrue();
        cell.FreeTextPreview.Should().StartWith("edit visit").And.HaveLength(AnnotationTextNormalizer.BuildPreview("edit " + longText).Preview.Length);
        cell.Inherited.Should().BeEmpty();
        cell.NoteCount.Should().Be(0);
    }

    // =============================================================================================================
    // Range: inherited levels (PDR-01), filtering, one query per table
    // =============================================================================================================

    [Fact]
    public async Task Range_OnATab_ShowsTheCalendarLevelAsInherited_AndNotTheOtherTabs()
    {
        await Svc().SaveFreeTextAsync(Header(All), "All: closed", 0, Author);
        await Svc().CreateNoteAsync(Header(All), "all note", Author);
        await Svc().SaveFreeTextAsync(Header(Tacti), "Tacti only", 0, Author);
        await Svc().SaveFreeTextAsync(Header(Geo), "Geo: open", 0, Author);

        var range = await Svc().GetRangeAsync(Geo, D, D);

        var cell = range.Cells.Should().ContainSingle().Which.Value;
        (cell.FreeTextPreview, cell.FreeTextVersion, cell.NoteCount).Should().Be(("Geo: open", 1, 0));
        var inherited = cell.Inherited.Should().ContainSingle().Which;
        inherited.Should().Be(new InheritedLevelSummary("calendar", null, null, null, false, "All: closed", false, 1));
    }

    [Fact]
    public async Task Range_OnAll_ShowsEveryTabLevel_IncludingInactiveAndDeletedTabs_WithNoteCountsPerLevel()
    {
        await Svc().SaveFreeTextAsync(Header(All), "All value", 0, Author);
        await Svc().SaveFreeTextAsync(Header(Geo), "Geo value", 0, Author);
        await Svc().CreateNoteAsync(Header(Geo), "geo note 1", Author);
        await Svc().CreateNoteAsync(Header(Geo), "geo note 2", Editor);
        await Svc().CreateNoteAsync(Header(Tacti), "tacti note", Author);   // a level with notes and no Free Text
        await Svc().SaveFreeTextAsync(Header(Gone), "Gone value", 0, Author);
        await using (var ctx = _fx.CreateContext())
        {
            // Old became inactive after it was written; Gone is hard-deleted (TabId → NULL by the FK's SetNull).
            await ctx.ShiftTabs.Where(t => t.Id == TabOldInactive).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, true));
        }
        await Svc().SaveFreeTextAsync(Header(Old), "Old value", 0, Author);
        await using (var ctx = _fx.CreateContext())
        {
            await ctx.ShiftTabs.Where(t => t.Id == TabOldInactive).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, false));
            await ctx.ShiftTabs.Where(t => t.Id == TabGone).ExecuteDeleteAsync();
            (await ctx.CalendarFreeTexts.SingleAsync(f => f.ScopeKey == "shifts:1:1:tab4")).TabId.Should().BeNull();
        }

        var range = await Svc().GetRangeAsync(All, D, D);

        var cell = range.Cells.Should().ContainSingle().Which.Value;
        (cell.FreeTextPreview, cell.NoteCount).Should().Be(("All value", 0));
        cell.Inherited.Should().Equal(
            new InheritedLevelSummary("tab", TabGeo, "Geo", "גאו", false, "Geo value", false, 2),
            new InheritedLevelSummary("tab", TabTacti, "Tacti", "טקטי", false, null, false, 1),
            new InheritedLevelSummary("tab", TabOldInactive, "Old", "ישן", true, "Old value", false, 0),
            new InheritedLevelSummary("tab", TabGone, "Gone", "נמחק", true, "Gone value", false, 0));
    }

    [Fact]
    public async Task Range_ACellWithOnlyInheritedContent_IsPresent_WithNoOwnValue()
    {
        await Svc().SaveFreeTextAsync(Header(Geo), "Geo only", 0, Author);

        var range = await Svc().GetRangeAsync(All, D, D);

        var cell = range.Cells[(AnnotationAnchorKind.DateHeader, D, 0)];
        (cell.FreeTextPreview, cell.FreeTextVersion, cell.NoteCount).Should().Be(((string?)null, 0, 0));
        cell.Inherited.Should().ContainSingle().Which.Preview.Should().Be("Geo only");
    }

    [Fact]
    public async Task Range_KeepsToItsCalendarAndDates_AndKeysCellsByKindDateAndTarget()
    {
        await Svc().SaveFreeTextAsync(Header(All, D), "in", 0, Author);
        await Svc().SaveFreeTextAsync(Header(All, D.AddDays(7)), "after", 0, Author);
        await Svc().SaveFreeTextAsync(Header(All, D.AddDays(-1)), "before", 0, Author);
        await Svc().SaveFreeTextAsync(new CellAnchor(All, AnnotationAnchorKind.PersonDay, D.AddDays(6), Subject), "person", 0, Author);
        await Svc().SaveFreeTextAsync(Header(CalendarRef.Chores(Molecule)), "chores", 0, Author);
        await Svc().SaveFreeTextAsync(Header(CalendarRef.Shifts(Molecule, 2)), "other job type", 0, Author);

        var range = await Svc().GetRangeAsync(All, D, D.AddDays(6));

        range.Cells.Keys.Should().BeEquivalentTo(new[]
        {
            (AnnotationAnchorKind.DateHeader, D, 0),
            (AnnotationAnchorKind.PersonDay, D.AddDays(6), Subject)
        });
        var chores = await Svc().GetRangeAsync(CalendarRef.Chores(Molecule), D, D);
        chores.Cells.Values.Should().ContainSingle().Which.Should().Match<CellAnnotationSummary>(c =>
            c.FreeTextPreview == "chores" && c.Inherited.Count == 0);
    }

    [Fact]
    public async Task Range_RejectsAnInvertedSpan()
    {
        var act = () => Svc().GetRangeAsync(All, D, D.AddDays(-1));
        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Range_IsOneQueryPerTable()
    {
        await Svc().SaveFreeTextAsync(Header(All), "a", 0, Author);
        await Svc().SaveFreeTextAsync(Header(Geo), "g", 0, Author);
        await Svc().CreateNoteAsync(Header(Geo), "n", Author);
        await Svc().CreateNoteAsync(new CellAnchor(All, AnnotationAnchorKind.PersonDay, D, Subject), "p", Author);
        var log = new CommandLog();
        var svc = new CalendarAnnotationService(Context(log), _clock);

        var range = await svc.GetRangeAsync(All, D.AddDays(-30), D.AddDays(30));

        range.Cells.Should().HaveCount(2);
        log.Commands.Should().HaveCount(2);
        log.Commands.Should().ContainSingle(sql => sql.Contains("\"CalendarFreeTexts\"") && !sql.Contains("\"CalendarCellNotes\""));
        log.Commands.Should().ContainSingle(sql => sql.Contains("\"CalendarCellNotes\"") && !sql.Contains("\"CalendarFreeTexts\""));
    }

    // =============================================================================================================
    // Cell detail
    // =============================================================================================================

    [Fact]
    public async Task GetCell_ReturnsTheOwnLevelInFull_AndTheOtherLevelReadOnly()
    {
        await Svc().SaveFreeTextAsync(Header(Geo), "Geo text", 0, Author);
        await Svc().CreateNoteAsync(Header(Geo), "first", Author);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await Svc().CreateNoteAsync(Header(Geo), "second", Editor);
        var deleted = (NoteResult.Saved)await Svc().CreateNoteAsync(Header(Geo), "gone", Author);
        await Svc().DeleteNoteAsync(deleted.Note.Id, Author, asModerator: false);
        await Svc().SaveFreeTextAsync(Header(All), "All text", 0, Editor);
        await Svc().CreateNoteAsync(Header(All), "all note", Other);

        var cell = await Svc().GetCellAsync(Header(Geo));

        cell.Anchor.Should().Be(Header(Geo));
        (cell.FreeText!.Text, cell.FreeText.Version, cell.FreeText.UpdatedByName).Should().Be(("Geo text", 1, "User 11"));
        // R106: the own level lists its deleted note too (flagged, text withheld), in creation order.
        cell.Notes.Select(n => (n.Text, n.AuthorName, n.Deleted)).Should().Equal(
            ("first", "User 11", false), ("second", "User 12", false), ("", "User 11", true));
        var inherited = cell.Inherited.Should().ContainSingle().Which;
        (inherited.Level, inherited.TabId, inherited.Removed).Should().Be(("calendar", (int?)null, false));
        inherited.FreeText!.Text.Should().Be("All text");
        inherited.Notes.Select(n => n.Text).Should().Equal("all note");
    }

    [Fact]
    public async Task GetCell_ListsAModeratorDeletedNoteOfTheOwnLevel_WithEmptyText_UncountedUntilRestored()
    {
        // R106 (review I1): 05 §6 GET Cell carries a per-note "deleted" flag, so the panel can open the history of a
        // deleted note and its author can restore it; the text stays reachable only through the history.
        var kept = await NewNoteAsync(Header(All), "kept");
        _clock.Advance(TimeSpan.FromMinutes(1));
        var gone = await NewNoteAsync(Header(All), "author's words");
        _clock.Advance(TimeSpan.FromMinutes(1));
        var later = await NewNoteAsync(Header(All), "later");
        await Svc().DeleteNoteAsync(gone, Moderator, asModerator: true);

        var cell = await Svc().GetCellAsync(Header(All));

        cell.Notes.Select(n => n.Id).Should().Equal(kept, gone, later); // the live-note order: creation time, then id
        var deleted = cell.Notes.Single(n => n.Id == gone);
        (deleted.Deleted, deleted.Text, deleted.DeletionKind, deleted.DeletedByUserId, deleted.AuthorUserId, deleted.Version)
            .Should().Be((true, "", (NoteDeletionKind?)NoteDeletionKind.Moderator, (int?)Moderator, (int?)Author, 2));
        cell.Notes.Where(n => n.Id != gone).Should().OnlyContain(n => !n.Deleted && n.DeletionKind == null && n.Text != "");
        (await Svc().GetRangeAsync(All, D, D)).Cells[(AnnotationAnchorKind.DateHeader, D, 0)].NoteCount.Should().Be(2);

        (await Svc().RestoreNoteAsync(gone, 1, Author)).Should().BeOfType<NoteResult.Saved>();

        var restored = (await Svc().GetCellAsync(Header(All))).Notes.Single(n => n.Id == gone);
        (restored.Deleted, restored.Text, restored.DeletionKind, restored.DeletedByUserId)
            .Should().Be((false, "author's words", (NoteDeletionKind?)null, (int?)null));
        (await Svc().GetRangeAsync(All, D, D)).Cells[(AnnotationAnchorKind.DateHeader, D, 0)].NoteCount.Should().Be(3);
    }

    [Fact]
    public async Task GetCell_InheritedLevels_ListLiveNotesOnly_AndACellWithOnlyADeletedNoteIsNotCounted()
    {
        // R106: inherited levels are read-only (no restore, no history from there) and 05 §6 does not give them a
        // deleted flag, so they stay live-only.
        await NewNoteAsync(Header(All), "all live");
        var allGone = await NewNoteAsync(Header(All), "all gone");
        await Svc().DeleteNoteAsync(allGone, Author, asModerator: false);
        var geoGone = await NewNoteAsync(Header(Geo), "geo gone");
        await Svc().DeleteNoteAsync(geoGone, Author, asModerator: false);

        var onGeo = await Svc().GetCellAsync(Header(Geo));
        onGeo.Notes.Should().ContainSingle().Which.Should().Match<CellNoteView>(n => n.Id == geoGone && n.Deleted && n.Text == "");
        onGeo.Inherited.Should().ContainSingle().Which.Notes.Select(n => n.Text).Should().Equal("all live");

        var onAll = await Svc().GetCellAsync(Header(All));
        onAll.Inherited.Should().BeEmpty(); // Geo's only note is deleted: nothing to show on the inherited level
        (await Svc().GetRangeAsync(Geo, D, D)).Cells[(AnnotationAnchorKind.DateHeader, D, 0)].NoteCount.Should().Be(0);
    }

    [Fact]
    public async Task GetCell_OfAnEmptyCell_HasNoFreeTextAndNoNotes()
    {
        var cell = await Svc().GetCellAsync(Header(All));

        cell.FreeText.Should().BeNull();
        cell.Notes.Should().BeEmpty();
        cell.Inherited.Should().BeEmpty();
    }

    // =============================================================================================================
    // Cell Notes
    // =============================================================================================================

    [Fact]
    public async Task CreateNote_StoresVersion1_WithACreatedRevision_AndNeverConflicts()
    {
        var first = await Svc().CreateNoteAsync(Header(All), "  hello\r\nworld ", Author);
        var second = await Svc().CreateNoteAsync(Header(All), "hello\nworld", Editor);

        var note = first.Should().BeOfType<NoteResult.Saved>().Which.Note;
        (note.Text, note.Version, note.AuthorUserId, note.AuthorName, note.Deleted).Should().Be(("hello\nworld", 1, (int?)Author, "User 11", false));
        note.CreatedAt.Should().Be(_clock.GetUtcNow().UtcDateTime);
        second.Should().BeOfType<NoteResult.Saved>();
        await using var read = _fx.CreateContext();
        (await read.CalendarCellNotes.CountAsync()).Should().Be(2);
        var revision = await read.CalendarCellNoteRevisions.FirstAsync(r => r.CellNoteId == note.Id);
        (revision.Version, revision.Text, revision.ChangeKind, revision.EditorUserId).Should().Be((1, "hello\nworld", AnnotationChangeKind.Created, (int?)Author));
    }

    [Fact]
    public async Task EditNote_WithTheCurrentBase_IsVersion2_AStaleBase_IsAConflict_SameText_IsNoChange()
    {
        var id = await NewNoteAsync(Header(All), "v1");
        _clock.Advance(TimeSpan.FromMinutes(2));

        var edited = await Svc().EditNoteAsync(id, "v2", 1, Author);
        edited.Should().BeOfType<NoteResult.Saved>().Which.Note.Should().Match<CellNoteView>(n =>
            n.Version == 2 && n.Text == "v2" && n.UpdatedAt == _clock.GetUtcNow().UtcDateTime);

        var stale = await Svc().EditNoteAsync(id, "mine", 1, Author);
        stale.Should().BeOfType<NoteResult.Conflict>().Which.Server.Should().Match<CellNoteView>(n => n.Version == 2 && n.Text == "v2");

        (await Svc().EditNoteAsync(id, " v2 ", 2, Author)).Should().BeOfType<NoteResult.NoChange>();
        (await Svc().EditNoteAsync(id, "  ", 2, Author)).Should().Be(new NoteResult.Invalid(AnnotationErrorKeys.Empty));
        (await Svc().EditNoteAsync(id, new string('z', 2001), 2, Author)).Should().Be(new NoteResult.Invalid(AnnotationErrorKeys.TooLong));
        (await Svc().EditNoteAsync(9999, "x", 1, Author)).Should().Be(new NoteResult.Invalid(AnnotationErrorKeys.NoteNotFound));

        await using var read = _fx.CreateContext();
        (await read.CalendarCellNoteRevisions.Where(r => r.CellNoteId == id).OrderBy(r => r.Version)
            .Select(r => r.ChangeKind).ToListAsync()).Should().Equal(AnnotationChangeKind.Created, AnnotationChangeKind.Edited);
    }

    [Fact]
    public async Task EditNote_ConcurrentEditRace_IsAConflict()
    {
        var id = await NewNoteAsync(Header(All), "v1");
        var race = new BeforeFirstSave(async () =>
            (await Svc().EditNoteAsync(id, "other tab", 1, Author)).Should().BeOfType<NoteResult.Saved>());
        var loser = new CalendarAnnotationService(Context(race), _clock);

        var result = await loser.EditNoteAsync(id, "this tab", 1, Author);

        race.Fired.Should().BeTrue();
        result.Should().BeOfType<NoteResult.Conflict>().Which.Server.Text.Should().Be("other tab");
    }

    [Fact]
    public async Task SoftDeletedNotes_AreExcludedFromCounts_ListedFlaggedInTheCell_TheirTextAndRevisionStay()
    {
        var kept = await NewNoteAsync(Header(All), "kept");
        var gone = await NewNoteAsync(Header(All), "gone");

        var result = await Svc().DeleteNoteAsync(gone, Author, asModerator: false);

        var view = result.Should().BeOfType<NoteResult.Saved>().Which.Note;
        (view.Deleted, view.DeletionKind, view.DeletedByUserId, view.Version).Should().Be((true, (NoteDeletionKind?)NoteDeletionKind.Author, (int?)Author, 2));
        (await Svc().GetRangeAsync(All, D, D)).Cells[(AnnotationAnchorKind.DateHeader, D, 0)].NoteCount.Should().Be(1);
        (await Svc().GetCellAsync(Header(All))).Notes.Select(n => (n.Id, n.Deleted)).Should().Equal((kept, false), (gone, true));
        await using (var read = _fx.CreateContext())
        {
            var row = await read.CalendarCellNotes.SingleAsync(n => n.Id == gone);
            (row.Text, row.DeletedAt, row.DeletionKind).Should().Be(("gone", (DateTime?)_clock.GetUtcNow().UtcDateTime, (NoteDeletionKind?)NoteDeletionKind.Author));
            var last = await read.CalendarCellNoteRevisions.Where(r => r.CellNoteId == gone).OrderByDescending(r => r.Version).FirstAsync();
            (last.Version, last.Text, last.ChangeKind).Should().Be((2, "gone", AnnotationChangeKind.Deleted));
        }

        (await Svc().DeleteNoteAsync(gone, Author, asModerator: false)).Should().BeOfType<NoteResult.NoChange>();
        (await Svc().DeleteNoteAsync(9999, Author, asModerator: false)).Should().Be(new NoteResult.Invalid(AnnotationErrorKeys.NoteNotFound));
        (await Svc().EditNoteAsync(gone, "edit after delete", 2, Author)).Should().Be(new NoteResult.Invalid(AnnotationErrorKeys.NoteNotFound));
    }

    [Fact]
    public async Task ModeratorDelete_RecordsTheModerator_AndNeverAltersTheText()
    {
        var id = await NewNoteAsync(Header(All), "author's words");

        var result = await Svc().DeleteNoteAsync(id, Moderator, asModerator: true);

        result.Should().BeOfType<NoteResult.Saved>().Which.Note.DeletionKind.Should().Be(NoteDeletionKind.Moderator);
        await using var read = _fx.CreateContext();
        var row = await read.CalendarCellNotes.SingleAsync();
        (row.Text, row.AuthorUserId, row.DeletedByUserId, row.DeletionKind)
            .Should().Be(("author's words", (int?)Author, (int?)Moderator, (NoteDeletionKind?)NoteDeletionKind.Moderator));
        var last = await read.CalendarCellNoteRevisions.OrderByDescending(r => r.Version).FirstAsync();
        (last.Text, last.ChangeKind, last.EditorUserId).Should().Be(("author's words", AnnotationChangeKind.ModeratorDeleted, (int?)Moderator));
    }

    [Fact]
    public async Task RestoreNote_ByTheAuthor_UndeletesADeletedNote_OrBringsBackAnEarlierText()
    {
        var id = await NewNoteAsync(Header(All), "original");
        await Svc().EditNoteAsync(id, "changed", 1, Author);
        await Svc().DeleteNoteAsync(id, Author, asModerator: false);   // v3

        var restored = await Svc().RestoreNoteAsync(id, 1, Author);

        var note = restored.Should().BeOfType<NoteResult.Saved>().Which.Note;
        (note.Text, note.Version, note.Deleted, note.DeletionKind, note.DeletedByUserId).Should().Be(("original", 4, false, (NoteDeletionKind?)null, (int?)null));
        (await Svc().GetCellAsync(Header(All))).Notes.Should().ContainSingle();
        var history = await Svc().GetNoteHistoryAsync(id, includeDeletedText: false);
        history!.Select(r => (r.Version, r.ChangeKind, r.Text)).Should().Equal(
            (4, AnnotationChangeKind.Restored, "original"), (3, AnnotationChangeKind.Deleted, "changed"),
            (2, AnnotationChangeKind.Edited, "changed"), (1, AnnotationChangeKind.Created, "original"));

        (await Svc().RestoreNoteAsync(id, 4, Author)).Should().BeOfType<NoteResult.NoChange>();
        (await Svc().RestoreNoteAsync(id, 42, Author)).Should().Be(new NoteResult.Invalid(AnnotationErrorKeys.VersionNotFound));
        (await Svc().RestoreNoteAsync(9999, 1, Author)).Should().Be(new NoteResult.Invalid(AnnotationErrorKeys.NoteNotFound));
    }

    [Fact]
    public async Task R110_ANonAuthorUndelete_RefusesAnOlderVersion_AndWritesNothing()
    {
        // R110 (re-review N1): a moderator who may undo a moderator deletion (R107) must not bring back an older text of
        // someone else's note (05 §7, NT-44).
        var id = await NewNoteAsync(Header(All), "original");
        await Svc().EditNoteAsync(id, "edited", 1, Author);                // v2
        await Svc().DeleteNoteAsync(id, Moderator, asModerator: true);     // v3, the deletion revision keeps "edited"

        foreach (var older in new[] { 1, 2 })
            (await Svc().RestoreNoteAsync(id, older, Moderator)).Should().Be(new NoteResult.Invalid(AnnotationErrorKeys.VersionNotFound));
        (await Svc().RestoreNoteAsync(id, 1, Other)).Should().Be(new NoteResult.Invalid(AnnotationErrorKeys.VersionNotFound));

        await using var read = _fx.CreateContext();
        var row = await read.CalendarCellNotes.SingleAsync(n => n.Id == id);
        (row.Version, row.Text, row.DeletionKind).Should().Be((3, "edited", (NoteDeletionKind?)NoteDeletionKind.Moderator));
        row.DeletedAt.Should().NotBeNull();
        (await read.CalendarCellNoteRevisions.CountAsync(r => r.CellNoteId == id)).Should().Be(3);
    }

    [Fact]
    public async Task R110_ANonAuthorUndelete_WithTheCurrentVersion_BringsBackExactlyTheDeletedText()
    {
        var id = await NewNoteAsync(Header(All), "original");
        await Svc().EditNoteAsync(id, "edited", 1, Author);
        await Svc().DeleteNoteAsync(id, Moderator, asModerator: true);     // v3

        var result = await Svc().RestoreNoteAsync(id, 3, Moderator);

        result.Should().BeOfType<NoteResult.Saved>().Which.Note.Should().Match<CellNoteView>(n =>
            !n.Deleted && n.Text == "edited" && n.Version == 4 && n.AuthorUserId == Author);
        var history = await Svc().GetNoteHistoryAsync(id, includeDeletedText: false);
        history![0].Should().Match<NoteRevisionView>(r => r.ChangeKind == AnnotationChangeKind.Restored && r.Text == "edited" && r.EditorUserId == Moderator);
    }

    [Fact]
    public async Task R110_TheAuthor_MayStillRestoreAnOlderVersionOfTheirDeletedNote()
    {
        var id = await NewNoteAsync(Header(All), "original");
        await Svc().EditNoteAsync(id, "edited", 1, Author);
        await Svc().DeleteNoteAsync(id, Author, asModerator: false);

        (await Svc().RestoreNoteAsync(id, 1, Author)).Should().BeOfType<NoteResult.Saved>()
            .Which.Note.Text.Should().Be("original");
    }

    [Fact]
    public async Task RestoreNote_OfADeletedNoteToItsCurrentText_Undeletes()
    {
        var id = await NewNoteAsync(Header(All), "same");
        await Svc().DeleteNoteAsync(id, Author, asModerator: false);

        var restored = await Svc().RestoreNoteAsync(id, 1, Author);

        restored.Should().BeOfType<NoteResult.Saved>().Which.Note.Should().Match<CellNoteView>(n => !n.Deleted && n.Version == 3 && n.Text == "same");
    }

    [Fact]
    public async Task DeletedNoteHistory_HidesEveryRevisionsText_UnlessDeletedTextIsRequested()
    {
        var id = await NewNoteAsync(Header(All), "secret v1");
        await Svc().EditNoteAsync(id, "secret v2", 1, Author);
        var live = await Svc().GetNoteHistoryAsync(id, includeDeletedText: false);
        live!.Select(r => r.Text).Should().Equal("secret v2", "secret v1");

        await Svc().DeleteNoteAsync(id, Moderator, asModerator: true);

        var hidden = await Svc().GetNoteHistoryAsync(id, includeDeletedText: false);
        hidden!.Should().HaveCount(3);
        hidden!.Should().OnlyContain(r => r.Text == null);
        hidden![0].Should().Match<NoteRevisionView>(r => r.ChangeKind == AnnotationChangeKind.ModeratorDeleted && r.EditorName == "User 13");
        var shown = await Svc().GetNoteHistoryAsync(id, includeDeletedText: true);
        shown!.Select(r => r.Text).Should().Equal("secret v2", "secret v2", "secret v1");
        (await Svc().GetNoteHistoryAsync(9999, includeDeletedText: true)).Should().BeNull();
    }

    [Fact]
    public async Task NoteFacts_DeriveTheAnchorFromTheStoredRow()
    {
        var anchor = new CellAnchor(Geo, AnnotationAnchorKind.PersonDay, D, Subject);
        var id = await NewNoteAsync(anchor, "x");

        var facts = await Svc().GetNoteFactsAsync(id);

        facts.Should().Be(new NoteFacts(id, Author, false, anchor));
        facts!.Anchor.AnchorKey.Should().Be(anchor.AnchorKey);
        await Svc().DeleteNoteAsync(id, Author, asModerator: false);
        (await Svc().GetNoteFactsAsync(id)).Should().Be(new NoteFacts(id, Author, true, anchor, NoteDeletionKind.Author));
        var moderated = await NewNoteAsync(anchor, "y");
        await Svc().DeleteNoteAsync(moderated, Moderator, asModerator: true);
        (await Svc().GetNoteFactsAsync(moderated))!.DeletionKind.Should().Be(NoteDeletionKind.Moderator, "R107 needs the deletion kind");
        (await Svc().RestoreNoteAsync(moderated, 2, Moderator)).Should().BeOfType<NoteResult.Saved>(); // R110: a non-author undeletes with the current version
        (await Svc().GetNoteFactsAsync(moderated))!.Should().Match<NoteFacts>(f => !f.IsDeleted && f.DeletionKind == null);
        (await Svc().GetNoteFactsAsync(9999)).Should().BeNull();
    }

    // =============================================================================================================
    // Helpers
    // =============================================================================================================

    private CalendarAnnotationService Svc()
    {
        var ctx = _fx.CreateContext();
        _contexts.Add(ctx);
        return new CalendarAnnotationService(ctx, _clock);
    }

    private AppDbContext Context(IInterceptor interceptor)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_fx.Db.Database.GetDbConnection())
            .AddInterceptors(interceptor)
            .Options;
        var ctx = new AppDbContext(options, null);
        _contexts.Add(ctx);
        return ctx;
    }

    private async Task<int> NewNoteAsync(CellAnchor anchor, string text) =>
        ((NoteResult.Saved)await Svc().CreateNoteAsync(anchor, text, Author)).Note.Id;

    private static async Task SeedAsync(AppDbContext db)
    {
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = Area, ProjectId = 1, Name = "A1", DisplayName = "A1" });
        db.Molecules.Add(new Molecule { Id = Molecule, AreaId = Area, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce });
        db.Companies.Add(new Company { Id = Desk, MoleculeId = Molecule, Name = "Desk1", Slug = "desk1", DisplayName = "Desk1" });
        db.JobTypes.AddRange(
            new JobType { Id = JobType, AreaId = Area, Name = "J1", DisplayName = "J1" },
            new JobType { Id = 2, AreaId = Area, Name = "J2", DisplayName = "J2" });
        db.ShiftTypes.Add(new ShiftType { Id = ShiftTypeMorning, Key = "FND03_MORNING", Scope = ShiftScope.Molecule, MoleculeId = Molecule });
        db.ShiftTabs.AddRange(
            new ShiftTab { Id = TabGeo, MoleculeId = Molecule, JobTypeId = JobType, NameEn = "Geo", NameHe = "גאו", SortOrder = 1 },
            new ShiftTab { Id = TabTacti, MoleculeId = Molecule, JobTypeId = JobType, NameEn = "Tacti", NameHe = "טקטי", SortOrder = 2 },
            new ShiftTab { Id = TabOldInactive, MoleculeId = Molecule, JobTypeId = JobType, NameEn = "Old", NameHe = "ישן", SortOrder = 3, IsActive = false },
            new ShiftTab { Id = TabGone, MoleculeId = Molecule, JobTypeId = JobType, NameEn = "Gone", NameHe = "נמחק", SortOrder = 4 });
        foreach (var id in new[] { Subject, Author, Editor, Moderator, Other })
        {
            db.Users.Add(new AppUser
            {
                Id = id,
                Email = $"user{id}@test.local",
                DisplayName = $"User {id}",
                CompanyId = Desk,
                IsActive = true
            });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    /// <summary>Runs one competing write just before the intercepted context's first SaveChanges — after the service
    /// has read the current state and before it writes, exactly where a real concurrent request would land.</summary>
    private sealed class BeforeFirstSave : SaveChangesInterceptor
    {
        private Func<Task>? _competitor;

        public BeforeFirstSave(Func<Task> competitor) => _competitor = competitor;

        public bool Fired { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var competitor = Interlocked.Exchange(ref _competitor, null);
            if (competitor != null)
            {
                Fired = true;
                await competitor();
            }
            return result;
        }
    }

    /// <summary>Records the SQL of every query the intercepted context sends.</summary>
    private sealed class CommandLog : DbCommandInterceptor
    {
        public List<string> Commands { get; } = new();

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Commands.Add(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>A clock the test moves forward; the local zone is UTC.</summary>
    private sealed class SettableClock : TimeProvider
    {
        private DateTimeOffset _now;

        public SettableClock(DateTimeOffset now) => _now = now;

        public void Advance(TimeSpan by) => _now = _now.Add(by);

        public override DateTimeOffset GetUtcNow() => _now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
