using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Services.Housekeeping;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Housekeeping;

/// <summary>
/// PT-28 (R170/R171): of the revisions of a Free Text or a cell note the newest 20 of each note stay, and so does everything edited within
/// the last 90 days; the rest is archived by the month of its edit (zip, verified) and then deleted. The current version is the newest and is
/// never archived. A revision made in a draft session that is still open is never archived. "Now" is 2026-12-15 10:00 UTC (line: 2026-09-16).
/// </summary>
public sealed class RevisionRetentionTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);

    private HousekeepingWorld _w = null!;

    public async Task InitializeAsync() => _w = await HousekeepingWorld.CreateAsync(Now);

    public async Task DisposeAsync() => await _w.DisposeAsync();

    private static DateTime March(int n) => new(2026, 3, 1 + (n % 20), 8, 0, 0, DateTimeKind.Utc);

    private static DateTime Recent(int n) => Now.AddDays(-(30 - n));

    /// <summary>Revisions 1..old are edited in March, the rest within the last 90 days.</summary>
    private static Func<int, DateTime> OldThenRecent(int old) => n => n <= old ? March(n) : Recent(n);

    private async Task<ArchiveMonthResult> ArchiveAsync(HousekeepingTable table, int year, int month, HousekeepingMode mode = HousekeepingMode.Apply) =>
        await _w.NewArchiver().ArchiveMonthAsync(table, year, month, mode);

    // ---- which revisions go ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TwentyFiveRevisions_ThreeRecent_TheNewest20AreKept_TheFiveOldestAreArchivedAndDeleted()
    {
        var note = await _w.AddFreeTextAsync(25, OldThenRecent(22));

        var result = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 3);

        result.Error.Should().BeNull();
        result.Rows.Should().Be(5);
        result.Deleted.Should().Be(5);
        _w.Versions("CalendarFreeTextRevisions", "FreeTextId", note).Should().Equal(Enumerable.Range(6, 20), "the newest 20 stay: v6..v25, the 3 recent ones among them");
        var rows = HousekeepingWorld.RowsOf(_w.ZipPath(HousekeepingTable.FreeTextRevisions, "2026-03"));
        rows.Select(r => r.RootElement.GetProperty("Version").GetInt32()).Should().Equal(1, 2, 3, 4, 5).And.HaveCount(5);
        rows.Select(r => r.RootElement.GetProperty("Text").GetString()).Should().Equal("v1", "v2", "v3", "v4", "v5");
    }

    [Fact]
    public async Task ARevisionEditedWithin90Days_IsKept_EvenWhenItIsNotAmongTheNewest20()
    {
        // 30 revisions: v1..v5 old, v6..v30 within the last 90 days. Rank alone would free v1..v10; the 90 days keep v6..v10.
        var note = await _w.AddFreeTextAsync(30, OldThenRecent(5));

        var result = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 3);

        result.Rows.Should().Be(5);
        _w.Versions("CalendarFreeTextRevisions", "FreeTextId", note).Should().Equal(Enumerable.Range(6, 25));
    }

    [Fact]
    public async Task ANoteWithFewerThan21Revisions_KeepsAll_HoweverOldTheyAre()
    {
        var note = await _w.AddFreeTextAsync(20, March);

        var result = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 3);

        result.Rows.Should().Be(0);
        _w.Versions("CalendarFreeTextRevisions", "FreeTextId", note).Should().HaveCount(20);
        _w.FilesOf(HousekeepingTable.FreeTextRevisions).Should().BeEmpty("nothing to archive means no zip");
    }

    [Fact]
    public async Task TheCurrentVersion_IsNeverArchived_EvenOfAnAncientNoteWithOneRevision()
    {
        var note = await _w.AddFreeTextAsync(1, March);

        var months = await _w.NewArchiver().GetArchivableMonthsAsync(HousekeepingTable.FreeTextRevisions);
        var result = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 3);

        months.Should().BeEmpty();
        result.Rows.Should().Be(0);
        _w.Versions("CalendarFreeTextRevisions", "FreeTextId", note).Should().Equal(1);
    }

    [Fact]
    public async Task ADeletedCellNote_KeepsItsTextInTheNoteRow_AndItsNewestRevisions_AfterApply()
    {
        // 25 old revisions; the newest is the author's soft delete (a tombstone). The deleted text must stay restorable.
        var note = await _w.AddCellNoteAsync(25, March);
        _w.Execute($"UPDATE \"CalendarCellNoteRevisions\" SET \"ChangeKind\" = {(int)AnnotationChangeKind.Deleted} WHERE \"CellNoteId\" = {note} AND \"Version\" = 25");

        var result = await ArchiveAsync(HousekeepingTable.CellNoteRevisions, 2026, 3);

        result.Rows.Should().Be(5);
        _w.Versions("CalendarCellNoteRevisions", "CellNoteId", note).Should().Equal(Enumerable.Range(6, 20), "the tombstone and the 19 before it stay");
        _w.Ids("CalendarCellNoteRevisions", $"\"CellNoteId\" = {note} AND \"Version\" = 25 AND \"ChangeKind\" = {(int)AnnotationChangeKind.Deleted} AND \"Text\" = 'v25'").Should().HaveCount(1);
        _w.Count("CalendarCellNotes", $"\"Id\" = {note} AND \"Text\" = 'v25' AND \"Version\" = 25").Should().Be(1, "the note row itself, with its text, is never touched");
    }

    [Fact]
    public async Task AVersionGap_IsRankedByTheNumberOfNewerRows_NotByTheVersionNumber()
    {
        var note = await _w.AddFreeTextAsync(25, March);
        _w.Execute($"UPDATE \"CalendarFreeTextRevisions\" SET \"Version\" = \"Version\" * 10 + 1000 WHERE \"FreeTextId\" = {note}");

        var result = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 3);

        result.Rows.Should().Be(5);
        _w.Versions("CalendarFreeTextRevisions", "FreeTextId", note).Should().Equal(Enumerable.Range(6, 20).Select(n => n * 10 + 1000));
    }

    [Fact]
    public async Task ADuplicateVersion_KeepsMoreRows_NeverFewer()
    {
        // The cell-note revision index is not unique: v1 is renumbered to 3, so versions 3 and 3 tie. A tie counts as NOT newer, so it keeps rows.
        var note = await _w.AddCellNoteAsync(22, March);
        _w.Execute($"UPDATE \"CalendarCellNoteRevisions\" SET \"Version\" = 3 WHERE \"CellNoteId\" = {note} AND \"Version\" = 1");

        var result = await ArchiveAsync(HousekeepingTable.CellNoteRevisions, 2026, 3);

        result.Rows.Should().Be(1, "only the row with version 2 has 20 or more rows above it; the two version-3 rows have 19");
        _w.Versions("CalendarCellNoteRevisions", "CellNoteId", note).Should().HaveCount(21);
    }

    [Fact]
    public async Task EveryNote_IsRankedOnItsOwn()
    {
        var big = await _w.AddFreeTextAsync(25, March, date: new DateOnly(2026, 12, 1));
        var small = await _w.AddFreeTextAsync(3, March, date: new DateOnly(2026, 12, 2));

        var result = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 3);

        result.Rows.Should().Be(5, "only the big note has revisions beyond its newest 20");
        _w.Versions("CalendarFreeTextRevisions", "FreeTextId", big).Should().Equal(Enumerable.Range(6, 20));
        _w.Versions("CalendarFreeTextRevisions", "FreeTextId", small).Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task CellNoteRevisions_FollowTheSameRule_InTheirOwnArchiveFolder()
    {
        var note = await _w.AddCellNoteAsync(22, March);

        var result = await ArchiveAsync(HousekeepingTable.CellNoteRevisions, 2026, 3);

        result.Rows.Should().Be(2);
        result.Deleted.Should().Be(2);
        _w.Versions("CalendarCellNoteRevisions", "CellNoteId", note).Should().Equal(Enumerable.Range(3, 20));
        File.Exists(_w.ZipPath(HousekeepingTable.CellNoteRevisions, "2026-03")).Should().BeTrue();
        _w.Count("CalendarCellNotes").Should().Be(1, "the note itself is untouched");
    }

    [Fact]
    public async Task TheRetention_AndTheKeptCount_AreConfigurable()
    {
        await using var world = await HousekeepingWorld.CreateAsync(Now, new Dictionary<string, string?> { ["Housekeeping:RevisionsKept"] = "5", ["Housekeeping:RevisionRetentionDays"] = "10" });
        var note = await world.AddFreeTextAsync(8, n => n <= 6 ? March(n) : Now.AddDays(-5));

        var result = await world.NewArchiver().ArchiveMonthAsync(HousekeepingTable.FreeTextRevisions, 2026, 3, HousekeepingMode.Apply);

        result.Rows.Should().Be(3, "v1..v3 are beyond the newest 5 and older than 10 days; v4..v6 are old but among the newest 5");
        world.Versions("CalendarFreeTextRevisions", "FreeTextId", note).Should().Equal(4, 5, 6, 7, 8);
    }

    // ---- open drafts -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ARevisionMadeInAnOpenDraftSession_IsNeverArchived_ThoseOfClosedSessionsAre()
    {
        var user = await _w.AddUserAsync();
        var open = await _w.AddDraftSessionAsync(user, DraftSessionStatus.Active, new DateOnly(2026, 12, 6));
        var committed = await _w.AddDraftSessionAsync(user, DraftSessionStatus.Committed, new DateOnly(2026, 11, 29));
        var discarded = await _w.AddDraftSessionAsync(user, DraftSessionStatus.Discarded, new DateOnly(2026, 11, 22));
        var note = await _w.AddFreeTextAsync(25, March, viaDraft: n => n switch { 1 => open, 2 => committed, 3 => discarded, _ => null });

        var result = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 3);

        result.Rows.Should().Be(4, "v2, v3, v4, v5 go; v1 belongs to a draft that is still open");
        _w.Versions("CalendarFreeTextRevisions", "FreeTextId", note).Should().Equal(new[] { 1 }.Concat(Enumerable.Range(6, 20)));
    }

    [Fact]
    public async Task OnceTheDraftIsClosed_ItsRevisionIsArchivedByTheNextRun()
    {
        var user = await _w.AddUserAsync();
        var open = await _w.AddDraftSessionAsync(user, DraftSessionStatus.Active);
        var note = await _w.AddCellNoteAsync(21, March, viaDraft: n => n == 1 ? open : null);
        (await ArchiveAsync(HousekeepingTable.CellNoteRevisions, 2026, 3)).Rows.Should().Be(0);

        _w.Execute($"UPDATE DraftSessions SET Status = 1 WHERE Id = {open}");
        var result = await ArchiveAsync(HousekeepingTable.CellNoteRevisions, 2026, 3);

        result.Rows.Should().Be(1);
        _w.Versions("CalendarCellNoteRevisions", "CellNoteId", note).Should().Equal(Enumerable.Range(2, 20));
    }

    // ---- months ----------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AMonthThatIsNotWhollyOlderThan90Days_IsNotArchived_AndNotListed()
    {
        // 2026-09-16 10:00 is the line: September still holds days inside the 90 days, so it waits (one zip per month, no later top-ups).
        var note = await _w.AddFreeTextAsync(25, n => new DateTime(2026, 9, 5, 8, 0, 0, DateTimeKind.Utc).AddMinutes(n));

        var months = await _w.NewArchiver().GetArchivableMonthsAsync(HousekeepingTable.FreeTextRevisions);
        var result = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 9);

        months.Should().BeEmpty();
        result.Error.Should().NotBeNullOrEmpty();
        result.Deleted.Should().Be(0);
        _w.Versions("CalendarFreeTextRevisions", "FreeTextId", note).Should().HaveCount(25);
    }

    [Fact]
    public async Task TheLastWhollyOldMonth_IsArchived_AndListedOnlyWhileItHoldsEligibleRows()
    {
        await _w.AddFreeTextAsync(25, n => new DateTime(2026, 8, 20, 8, 0, 0, DateTimeKind.Utc).AddMinutes(n));
        await _w.AddFreeTextAsync(2, n => new DateTime(2026, 7, 20, 8, 0, 0, DateTimeKind.Utc).AddMinutes(n), date: new DateOnly(2026, 12, 3));

        var months = await _w.NewArchiver().GetArchivableMonthsAsync(HousekeepingTable.FreeTextRevisions);
        var result = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 8);

        months.Should().Equal(new[] { "2026-08" }, "July holds only revisions among the newest 20 of their note");
        result.Rows.Should().Be(5);
    }

    [Fact]
    public async Task ARevisionOfAnEarlierMonth_GoesIntoItsOwnMonthsZip()
    {
        var note = await _w.AddFreeTextAsync(23, n => n <= 2 ? new DateTime(2026, 2, 10, 8, 0, 0, DateTimeKind.Utc) : n == 3 ? new DateTime(2026, 4, 10, 8, 0, 0, DateTimeKind.Utc) : March(n));

        var feb = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 2);
        var mar = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 3);
        var apr = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 4);

        feb.Rows.Should().Be(2);
        mar.Rows.Should().Be(0, "v4..v23 are the newest 20");
        apr.Rows.Should().Be(1);
        _w.FilesOf(HousekeepingTable.FreeTextRevisions, "*.zip").Should().Equal("2026-02.zip", "2026-04.zip");
        _w.Versions("CalendarFreeTextRevisions", "FreeTextId", note).Should().Equal(Enumerable.Range(4, 20));
    }

    // ---- DryRun and the nightly job --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task DryRun_WritesAndVerifiesTheZip_ButDeletesNothing()
    {
        var note = await _w.AddFreeTextAsync(25, March);

        var result = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 3, HousekeepingMode.DryRun);

        result.Rows.Should().Be(5);
        result.Deleted.Should().Be(0);
        result.Verified.Should().BeTrue();
        _w.Versions("CalendarFreeTextRevisions", "FreeTextId", note).Should().HaveCount(25);
    }

    [Fact]
    public async Task TheFirstWeekNightlyRun_ArchivesBothRevisionTables_AndSaysSoInItsAuditRow()
    {
        await using var world = await HousekeepingWorld.CreateAsync(new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc));
        var free = await world.AddFreeTextAsync(25, March);
        var cell = await world.AddCellNoteAsync(22, March);

        var report = await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        report.Errors.Should().BeEmpty();
        report.Archives.Where(a => a.Rows > 0).Select(a => (a.Table, a.Month, a.Rows, a.Deleted))
            .Should().BeEquivalentTo(new[]
            {
                (HousekeepingTable.FreeTextRevisions, "2026-03", 5, 5),
                (HousekeepingTable.CellNoteRevisions, "2026-03", 2, 2),
            });
        world.Versions("CalendarFreeTextRevisions", "FreeTextId", free).Should().HaveCount(20);
        world.Versions("CalendarCellNoteRevisions", "CellNoteId", cell).Should().HaveCount(20);
        var details = (await world.AuditRowsAsync("HousekeepingRun")).Single().Details;
        details.Should().Contain("FreeTextRevisions 2026-03: 5 row(s), 5 deleted").And.Contain("CellNoteRevisions 2026-03: 2 row(s), 2 deleted");
    }

    [Fact]
    public async Task TheNightlyRun_OutsideTheFirstWeek_LeavesTheRevisionsAlone()
    {
        var note = await _w.AddFreeTextAsync(25, March);

        var report = await _w.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        report.Archives.Should().BeEmpty();
        _w.Versions("CalendarFreeTextRevisions", "FreeTextId", note).Should().HaveCount(25);
    }

    // ---- what the app still does with the kept versions ------------------------------------------------------------------------------------

    [Fact]
    public async Task HistoryAndRestore_OfAKeptVersion_StillWork_AnArchivedOneIsGone_AndTheCurrentTextIsUntouched()
    {
        var user = await _w.AddUserAsync();
        await using var db = _w.Fixture.CreateContext();
        var service = new CalendarAnnotationService(db, _w.Time);
        var anchor = new CellAnchor(CalendarRef.Overview(_w.DeskId), AnnotationAnchorKind.DateHeader, new DateOnly(2026, 12, 10), 0);

        var baseVersion = 0;
        for (var n = 1; n <= 25; n++)
        {
            var saved = await service.SaveFreeTextAsync(anchor, "v" + n, baseVersion, user);
            baseVersion = saved.Should().BeOfType<SaveResult.Saved>().Subject.Version;
        }

        _w.Execute("UPDATE CalendarFreeTextRevisions SET EditedAt = '2026-03-10 08:00:00' WHERE Version <= 22");
        var archived = await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 3);
        archived.Rows.Should().Be(5);

        var history = await service.GetFreeTextHistoryAsync(anchor);
        history.Select(r => r.Version).Should().Equal(Enumerable.Range(6, 20).Reverse(), "the panel lists what is left, newest first");

        var restoreKept = await service.RestoreFreeTextAsync(anchor, 10, baseVersion, user);
        restoreKept.Should().BeOfType<SaveResult.Saved>("v10 is still there to restore");
        var restoreArchived = await service.RestoreFreeTextAsync(anchor, 2, baseVersion + 1, user);
        restoreArchived.Should().BeOfType<SaveResult.Invalid>().Which.ErrorKey.Should().Be(AnnotationErrorKeys.VersionNotFound);

        using var check = _w.Fixture.CreateContext();
        check.CalendarFreeTexts.Single().Text.Should().Be("v10", "only the restore changed the text; archiving never touched it");
    }

    [Fact]
    public async Task TheArchivedRows_KeepEveryColumn_WithUtcTimestamps()
    {
        await _w.AddFreeTextAsync(21, March);

        await ArchiveAsync(HousekeepingTable.FreeTextRevisions, 2026, 3);

        var row = HousekeepingWorld.RowsOf(_w.ZipPath(HousekeepingTable.FreeTextRevisions, "2026-03")).Single().RootElement;
        row.GetProperty("Version").GetInt32().Should().Be(1);
        row.GetProperty("Text").GetString().Should().Be("v1");
        row.GetProperty("ChangeKind").GetInt32().Should().Be((int)AnnotationChangeKind.Created);
        row.GetProperty("EditedAt").GetString().Should().EndWith("Z");
        HousekeepingWorld.ManifestOf(_w.ZipPath(HousekeepingTable.FreeTextRevisions, "2026-03")).RootElement.GetProperty("table").GetString().Should().Be("FreeTextRevisions");
    }

    [Fact]
    public async Task TheDescriptors_NameRealTablesAndColumns()
    {
        foreach (var table in new[] { HousekeepingTable.FreeTextRevisions, HousekeepingTable.CellNoteRevisions })
        {
            var spec = HousekeepingTables.Get(table);
            spec.Kind.Should().Be(HousekeepingTableKind.Revisions);
            _w.Count(spec.SqlTable).Should().Be(0, "the SQL table exists");
            HousekeepingTables.TryParse(table.ToString()).Should().Be(table);
        }

        (await _w.NewArchiver().GetStatsAsync()).Select(s => s.Table).Should().Contain(new[] { HousekeepingTable.FreeTextRevisions, HousekeepingTable.CellNoteRevisions });
    }
}
