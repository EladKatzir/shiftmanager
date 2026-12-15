using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using ShiftManager.Services;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 fix round 1 (review I-2, M-3, M-6) at the nightly service: a backup that fails its integrity check rotates
/// nothing; the old pre-purge folder is reported once at startup and never deleted; a copied (fallback) backup is
/// folded into one standalone file before it is zipped.
/// </summary>
public sealed class BackupFixRound1ServiceTests : IDisposable
{
    private readonly BackupTestFolder _f = new();

    public BackupFixRound1ServiceTests()
    {
        BackupTestFolder.CreateDatabase(_f.DbPath, rows: 250, tag: "live");
    }

    public void Dispose() => _f.Dispose();

    private sealed class TestLogger<T> : ILogger<T>
    {
        public ListLogger Inner { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Inner.Log(logLevel, eventId, state, exception, formatter);
    }

    private DatabaseBackupService NewService(TestLogger<DatabaseBackupService>? logger = null, string? legacyDirectory = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _f.ConnectionString,
            ["Backup:Directory"] = _f.BackupsDir,
        };
        return new DatabaseBackupService(
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), logger ?? new TestLogger<DatabaseBackupService>())
        {
            LegacyBackupDirectory = legacyDirectory ?? Path.Combine(_f.Root, "no-such-legacy-folder"),
        };
    }

    private IEnumerable<string> Names(string pattern = "*") =>
        Directory.GetFiles(_f.BackupsDir, pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    private static string NightlyZip(DateTime ts) => $"app.db.backup-{ts:yyyyMMdd-HHmmss}-scheduled.zip";

    // ---- I-2: an unverified nightly prunes nothing ----------------------------------------------------------------------

    [Fact]
    public async Task PerformBackup_WhenTheNewBackupFailsItsIntegrityCheck_ZipsItButRotatesNothing()
    {
        var now = DateTime.Now;
        var older = Enumerable.Range(1, 12).Select(i => NightlyZip(now.Date.AddDays(-i).AddHours(3))).ToList();
        foreach (var n in older) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddDays(-1));
        // Damage the live database's data pages: VACUUM INTO cannot read it, so the fallback copy is taken, and that copy fails integrity_check.
        BackupTestFolder.CorruptPages(_f.DbPath, 3, 10);

        var path = await NewService().PerformBackupAsync("scheduled");

        path.Should().NotBeNull("the backup is kept for inspection even though it did not verify");
        File.Exists(path).Should().BeTrue();
        older.Should().OnlyContain(n => File.Exists(_f.InBackups(n)), "no good backup may age out on the strength of a backup that did not verify");
        Names("*-wal").Concat(Names("*-shm")).Should().BeEmpty("no side file is left behind by the fallback copy");
    }

    [Fact]
    public async Task PerformBackup_WhenTheNewBackupVerifies_StillRotatesTheNightlyFiles()
    {
        var now = DateTime.Now;
        for (var i = 1; i <= 30; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, NightlyZip(now.Date.AddDays(-i).AddHours(3)), now.AddDays(-i));

        await NewService().PerformBackupAsync("scheduled");

        Names("app.db.backup-*").Count().Should().BeLessThanOrEqualTo(7 + 4 + 3);
    }

    // ---- M-3: old pre-purge folder is reported at startup, never deleted --------------------------------------------

    [Fact]
    public async Task Startup_ReportsTheOldPrePurgeFolderOnce_AndDeletesNothing()
    {
        var legacy = Path.Combine(_f.Root, "legacy", "Backups");
        Directory.CreateDirectory(legacy);
        var stamp = DateTime.Now.AddDays(-40);
        var orphan1 = BackupTestFolder.TouchFile(legacy, $"pre_purge_{stamp:yyyyMMdd_HHmmss}.db", stamp);
        var orphan2 = BackupTestFolder.TouchFile(legacy, $"pre_purge_{stamp.AddDays(1):yyyyMMdd_HHmmss}.db", stamp);
        var logger = new TestLogger<DatabaseBackupService>();
        var service = NewService(logger, legacy);

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        var entries = logger.Inner.Entries.Where(e => e.EventId == 18112).ToList();
        entries.Should().ContainSingle();
        entries[0].Level.Should().Be(LogLevel.Warning);
        entries[0].Message.Should().Contain(legacy).And.Contain("2");
        File.Exists(orphan1).Should().BeTrue("nothing outside the configured folder is ever deleted (decision D7)");
        File.Exists(orphan2).Should().BeTrue();
    }

    [Fact]
    public void OrphanReport_IsSilentWhenTheFoldersAreTheSame_Missing_OrHoldNoPrePurgeCopy()
    {
        var logger = new ListLogger();
        BackupTestFolder.TouchFile(_f.BackupsDir, $"pre_purge_{DateTime.Now:yyyyMMdd_HHmmss}.db", DateTime.Now);
        var other = Path.Combine(_f.Root, "other");
        Directory.CreateDirectory(other);
        BackupTestFolder.TouchFile(other, "backup_old.db", DateTime.Now);
        BackupTestFolder.TouchFile(other, "pre_purge_x.db", DateTime.Now);

        BackupOrphans.ReportOldPrePurgeFolder(logger, _f.BackupsDir, _f.BackupsDir).Should().Be(0);
        BackupOrphans.ReportOldPrePurgeFolder(logger, _f.BackupsDir, _f.BackupsDir.ToUpperInvariant() + Path.DirectorySeparatorChar).Should().Be(0, "the same folder spelled differently");
        BackupOrphans.ReportOldPrePurgeFolder(logger, _f.BackupsDir, Path.Combine(_f.Root, "missing")).Should().Be(0);
        BackupOrphans.ReportOldPrePurgeFolder(logger, _f.BackupsDir, other).Should().Be(0, "hand-placed names are not pre-purge copies");

        logger.Entries.Should().BeEmpty();
    }

    // ---- M-6: a copied (fallback) backup becomes one standalone file ----------------------------------------------------

    [Fact]
    public void MakeStandalone_FoldsTheWalIntoTheMainFile_AndRemovesTheSideFiles()
    {
        // A WAL-mode database whose latest commits live only in the -wal file (auto-checkpoint off, connection still open).
        var live = _f.InBackups("live-wal.db");
        var connectionString = new SqliteConnectionStringBuilder { DataSource = live, Pooling = false }.ToString();
        using var conn = new SqliteConnection(connectionString);
        conn.Open();
        Exec(conn, "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;");
        Exec(conn, "CREATE TABLE Meta(Tag TEXT NOT NULL); CREATE TABLE Rows(Id INTEGER PRIMARY KEY, Payload TEXT NOT NULL);");
        Exec(conn, "INSERT INTO Meta(Tag) VALUES ('from-wal');");
        for (var i = 1; i <= 50; i++) Exec(conn, $"INSERT INTO Rows(Id, Payload) VALUES ({i}, 'row {i}');");

        // What the fallback does: copy the main file and its side files (shared-read, the database is open).
        var copy = _f.InBackups("app.db.backup-20261215-030000-scheduled");
        CopyShared(live, copy);
        CopyShared(live + "-wal", copy + "-wal");
        CopyShared(live + "-shm", copy + "-shm");
        File.Exists(copy + "-wal").Should().BeTrue("the precondition: the copy has a WAL");

        BackupCopyCheckpoint.MakeStandalone(copy);

        File.Exists(copy + "-wal").Should().BeFalse();
        File.Exists(copy + "-shm").Should().BeFalse();
        BackupTestFolder.ReadTag(copy).Should().Be("from-wal", "the main file alone now holds the committed WAL tail");
        BackupTestFolder.RowCount(copy).Should().Be(50);
        BackupTestFolder.IntegrityCheck(copy).Should().Be("ok");
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static void CopyShared(string from, string to)
    {
        using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }
}
