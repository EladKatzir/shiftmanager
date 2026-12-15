using System.IO.Compression;
using System.Text;
using FluentAssertions;
using ShiftManager.Services.Housekeeping;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Housekeeping;

/// <summary>
/// PT-27, Review Focus 4: archive-then-delete is all-or-nothing. A crash between zip and delete, a zip that fails verification, or a
/// month that is already archived never deletes an unarchived row and never writes a second, different zip for the same rows.
/// </summary>
public sealed class MonthlyArchiverCrashSafetyTests : IAsyncLifetime
{
    private static readonly HousekeepingTable Table = HousekeepingTable.AuditLogs;

    private HousekeepingWorld _w = null!;
    private MonthlyArchiver _a = null!;

    public async Task InitializeAsync()
    {
        _w = await HousekeepingWorld.CreateAsync();
        _a = _w.NewArchiver();
    }

    public async Task DisposeAsync() => await _w.DisposeAsync();

    private static DateTime D(int month, int day, int hour = 8) => new(2026, month, day, hour, 0, 0, DateTimeKind.Utc);

    private Task<List<int>> SeedSeptemberAsync(int count = 5) =>
        _w.AddAuditAsync("Seed", Enumerable.Range(0, count).Select(i => D(9, 1 + i)).ToArray());

    private string Zip(string id = "2026-09") => _w.ZipPath(Table, id);

    // ---- a zip that fails verification ---------------------------------------------------------------------------------------

    [Fact]
    public async Task AZipThatFailsVerification_DeletesNothing_AndIsSetAsideAsBad()
    {
        var ids = await SeedSeptemberAsync();
        _a.AfterZipWrittenForTests = path =>
        {
            // Tamper with the finished zip: rewrite rows.jsonl so that it no longer matches the manifest.
            var bytes = File.ReadAllBytes(path);
            File.Delete(path);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            var rows = zip.CreateEntry("rows.jsonl");
            using (var w = new StreamWriter(rows.Open(), new UTF8Encoding(false))) w.Write("{\"Id\":1}\n");
            var manifest = zip.CreateEntry("manifest.json");
            using (var w = new StreamWriter(manifest.Open(), new UTF8Encoding(false))) w.Write("{\"table\":\"AuditLogs\",\"month\":\"2026-09\",\"rowCount\":5,\"minId\":1,\"maxId\":5,\"sha256\":\"00\"}");
            bytes.Should().NotBeEmpty();
        };

        var result = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);

        result.Verified.Should().BeFalse();
        result.Deleted.Should().Be(0);
        result.Error.Should().NotBeNullOrEmpty();
        _w.Ids("AuditLogs").Should().Equal(ids, "not one row is deleted on the strength of a zip that did not verify");
        File.Exists(Zip()).Should().BeFalse("the bad zip no longer has the archive's name");
        _w.FilesOf(Table, "2026-09.zip.bad-*").Should().HaveCount(1);
    }

    [Fact]
    public async Task ACorruptZipAlreadyAtTheArchiveName_IsSetAsideAsBad_AndTheMonthIsArchivedAgain()
    {
        var ids = await SeedSeptemberAsync();
        Directory.CreateDirectory(Path.GetDirectoryName(Zip())!);
        File.WriteAllText(Zip(), "this is not a zip file");

        var result = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);

        result.Error.Should().BeNull();
        result.Verified.Should().BeTrue();
        result.Deleted.Should().Be(ids.Count);
        _w.FilesOf(Table, "2026-09.zip.bad-*").Should().HaveCount(1);
        HousekeepingWorld.RowsOf(Zip()).Should().HaveCount(ids.Count);
    }

    // ---- a crash between zip and delete -----------------------------------------------------------------------------------------

    [Fact]
    public async Task ACrashBetweenZipAndDelete_ReusesTheVerifiedZip_AndDeletesOnce()
    {
        var ids = await SeedSeptemberAsync();
        await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.DryRun);   // what a crashed run leaves: a verified zip, no delete
        var zipBytes = File.ReadAllBytes(Zip());
        var written = File.GetLastWriteTimeUtc(Zip());

        var result = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);

        result.Error.Should().BeNull();
        result.Verified.Should().BeTrue();
        result.Deleted.Should().Be(ids.Count);
        File.ReadAllBytes(Zip()).Should().Equal(zipBytes, "the verified zip is reused, not rewritten");
        File.GetLastWriteTimeUtc(Zip()).Should().Be(written);
        _w.FilesOf(Table).Should().Equal("2026-09.zip");
        _w.Count("AuditLogs").Should().Be(0);

        var again = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);
        again.Rows.Should().Be(0);
        again.Deleted.Should().Be(0);
        File.ReadAllBytes(Zip()).Should().Equal(zipBytes, "a month that is archived and gone is left alone");
    }

    [Fact]
    public async Task ACrashInTheMiddleOfTheDelete_IsFinishedByTheNextRun_FromTheSameZip()
    {
        var ids = await SeedSeptemberAsync();
        await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.DryRun);
        var zipBytes = File.ReadAllBytes(Zip());
        _w.Execute($"DELETE FROM AuditLogs WHERE Id IN ({ids[0]}, {ids[1]})");   // the first batch was committed, then the process died

        var result = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);

        result.Error.Should().BeNull();
        result.Rows.Should().Be(3);
        result.Deleted.Should().Be(3);
        result.Verified.Should().BeTrue();
        File.ReadAllBytes(Zip()).Should().Equal(zipBytes, "the zip still holds all five rows, including the two that were already deleted");
        HousekeepingWorld.RowsOf(Zip()).Should().HaveCount(5);
    }

    // ---- rows that arrive after the zip --------------------------------------------------------------------------------------------

    [Fact]
    public async Task RowsAddedToTheMonthSinceAnUnappliedZip_RewriteTheZip_NeverMixTwo()
    {
        var ids = await SeedSeptemberAsync();
        await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.DryRun);
        var extra = await _w.AddAuditAsync("Seed", D(9, 28));

        var result = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);

        result.Error.Should().BeNull();
        result.Rows.Should().Be(6);
        result.Deleted.Should().Be(6);
        _w.FilesOf(Table).Should().Equal(new[] { "2026-09.zip" }, "one zip holds the whole month: no second zip, no .bad file");
        HousekeepingWorld.RowsOf(Zip()).Select(r => r.RootElement.GetProperty("Id").GetInt32()).Should().Equal(ids.Concat(extra).OrderBy(i => i));
        HousekeepingWorld.ManifestOf(Zip()).RootElement.GetProperty("rowCount").GetInt32().Should().Be(6);
    }

    [Fact]
    public async Task ARowInsertedWhileTheRunIsInProgress_IsNeitherZippedNorDeleted_UntilALaterRun()
    {
        var ids = await SeedSeptemberAsync();
        List<int>? late = null;
        _a.AfterExportForTests = async () => late = await _w.AddAuditAsync("Late", D(9, 29));

        var result = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);

        result.Rows.Should().Be(5);
        result.Deleted.Should().Be(5);
        _w.Ids("AuditLogs").Should().Equal(late!, "the row that arrived after the export is not touched");
        HousekeepingWorld.RowsOf(Zip()).Select(r => r.RootElement.GetProperty("Id").GetInt32()).Should().Equal(ids);
    }

    [Fact]
    public async Task ALateRowForAMonthThatIsAlreadyArchivedAndDeleted_GetsASupplement_NeverARewriteOfTheFirstZip()
    {
        await SeedSeptemberAsync();
        await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);
        var firstBytes = File.ReadAllBytes(Zip());
        var late = await _w.AddAuditAsync("Late", D(9, 29));

        var result = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);

        result.Error.Should().BeNull();
        result.Rows.Should().Be(1);
        result.Deleted.Should().Be(1);
        result.ZipPath.Should().Be(Zip("2026-09-2"));
        File.ReadAllBytes(Zip()).Should().Equal(firstBytes, "the first zip holds rows that are no longer in the database: it is never rewritten");
        HousekeepingWorld.RowsOf(Zip("2026-09-2")).Select(r => r.RootElement.GetProperty("Id").GetInt32()).Should().Equal(late);
        _w.Count("AuditLogs").Should().Be(0);
    }

    [Fact]
    public async Task ALateRowForAnArchivedMonth_InDryRun_IsReportedAndNoTwoRunsPileUpFiles()
    {
        await SeedSeptemberAsync();
        await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);
        await _w.AddAuditAsync("Late", D(9, 29));

        await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.DryRun);
        await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.DryRun);
        await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.DryRun);

        _w.FilesOf(Table).Should().Equal("2026-09-2.zip", "2026-09.zip");
        _w.Count("AuditLogs").Should().Be(1, "a dry run deletes nothing");
    }

    // ---- scratch files ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task NoScratchFileIsLeftBehind_WhateverTheOutcome()
    {
        await SeedSeptemberAsync();

        await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);
        await _a.ArchiveMonthAsync(Table, 2026, 12, HousekeepingMode.Apply);

        _w.FilesOf(Table).Should().Equal("2026-09.zip");
    }

    [Fact]
    public async Task AStaleScratchFileOfOurOwn_IsSweptButAHandPlacedOneNever()
    {
        await SeedSeptemberAsync();
        var folder = Path.Combine(_w.ArchiveRoot, Table.ToString());
        Directory.CreateDirectory(folder);
        var ours = Path.Combine(folder, "rows-0123456789abcdef.tmp");
        var zipScratch = Path.Combine(folder, "2026-08.zip.0123456789abcdef.tmp");
        var handPlaced = Path.Combine(folder, "notes.tmp");
        foreach (var p in new[] { ours, zipScratch, handPlaced })
        {
            File.WriteAllText(p, "x");
            File.SetLastWriteTimeUtc(p, _w.Time.GetUtcNow().UtcDateTime.AddDays(-3));
        }

        await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.DryRun);

        File.Exists(ours).Should().BeFalse();
        File.Exists(zipScratch).Should().BeFalse();
        File.Exists(handPlaced).Should().BeTrue();
    }
}
