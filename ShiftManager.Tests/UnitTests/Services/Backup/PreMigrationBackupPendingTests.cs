using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// The copy of the database taken on start is written ONLY when a migration is pending (an IIS app-pool recycle, which restarts the
/// application with nothing to migrate, no longer copies the whole database). The rotation of the newest three is unchanged and runs when
/// a copy is taken. The decision is a predicate handed to <see cref="PreMigrationBackup.TakeAndRotate"/>; <c>Program.cs</c> passes
/// <see cref="PreMigrationBackup.HasPendingMigrations"/>.
/// </summary>
public sealed class PreMigrationBackupPendingTests : IDisposable
{
    private readonly BackupTestFolder _f = new();

    public PreMigrationBackupPendingTests()
    {
        BackupTestFolder.CreateDatabase(_f.DbPath, rows: 100, tag: "live");
        Directory.CreateDirectory(_f.BackupsDir);
    }

    public void Dispose() => _f.Dispose();

    private static IConfiguration Config(Dictionary<string, string?>? extra = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(extra ?? new Dictionary<string, string?>()).Build();

    private IEnumerable<string> Names(string pattern = "*") =>
        Directory.GetFiles(_f.BackupsDir, pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    [Fact]
    public void NothingPending_TakesNoCopy_AndSaysWhy()
    {
        var asked = 0;

        var result = PreMigrationBackup.TakeAndRotate(_f.DbPath, _f.BackupsDir, Config(), DateTime.Now, () => { asked++; return false; });

        asked.Should().Be(1);
        result.CopyPath.Should().BeNull();
        result.SkippedNoPendingMigrations.Should().BeTrue();
        result.PendingCheckError.Should().BeNull();
        Names().Should().BeEmpty("no copy of the database was written");
    }

    [Fact]
    public void NothingPending_RepeatedStarts_NeverWriteACopy()
    {
        for (var start = 1; start <= 5; start++)
            PreMigrationBackup.TakeAndRotate(_f.DbPath, _f.BackupsDir, Config(), DateTime.Now, () => false);

        Names().Should().BeEmpty("five IIS recycles with nothing to migrate copy nothing");
    }

    [Fact]
    public void NothingPending_LeavesTheCopiesFromEarlierMigrationsExactlyAsTheyAre()
    {
        var now = DateTime.Now;
        var existing = Enumerable.Range(1, 3).Select(i => $"app.db.pre-migration-{now.Date.AddDays(-i):yyyyMMdd}-030000").ToList();
        foreach (var n in existing) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddDays(-1));

        var result = PreMigrationBackup.TakeAndRotate(_f.DbPath, _f.BackupsDir, Config(), now, () => false);

        Names("app.db.pre-migration-*").Should().BeEquivalentTo(existing);
        result.Deleted.Should().BeEmpty();
    }

    [Fact]
    public void Pending_TakesTheCopy_AndStillKeepsTheNewestThree()
    {
        var now = DateTime.Now;
        var older = Enumerable.Range(1, 5).Select(i => $"app.db.pre-migration-{now.Date.AddDays(-i):yyyyMMdd}-030000").ToList();
        foreach (var n in older) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddDays(-1));

        var result = PreMigrationBackup.TakeAndRotate(_f.DbPath, _f.BackupsDir, Config(), now, () => true);

        result.CopyPath.Should().NotBeNull();
        result.SkippedNoPendingMigrations.Should().BeFalse();
        BackupTestFolder.Sha256Hex(result.CopyPath!).Should().Be(BackupTestFolder.Sha256Hex(_f.DbPath));
        Names("app.db.pre-migration-*").Should().HaveCount(3, "the rotation of the newest three is unchanged");
        File.Exists(result.CopyPath!).Should().BeTrue();
        result.Deleted.Should().BeEquivalentTo(older.Skip(2));
    }

    [Fact]
    public void TheCheckThrows_TheCopyIsTakenAnyway_AndTheErrorIsReported()
    {
        var failure = new InvalidOperationException("the history table could not be read");

        var result = PreMigrationBackup.TakeAndRotate(_f.DbPath, _f.BackupsDir, Config(), DateTime.Now, () => throw failure);

        result.CopyPath.Should().NotBeNull("when it is not known whether a migration is pending, the safe side is a copy");
        File.Exists(result.CopyPath!).Should().BeTrue();
        result.PendingCheckError.Should().BeSameAs(failure);
        result.SkippedNoPendingMigrations.Should().BeFalse();
    }

    [Fact]
    public void NoDatabaseFileYet_TheCheckIsNeverAsked_BecauseAskingWouldCreateAnEmptyDatabase()
    {
        var asked = 0;
        var missing = Path.Combine(_f.Root, "missing.db");

        var result = PreMigrationBackup.TakeAndRotate(missing, _f.BackupsDir, Config(), DateTime.Now, () => { asked++; return true; });

        asked.Should().Be(0);
        result.CopyPath.Should().BeNull();
        result.SkippedNoPendingMigrations.Should().BeFalse("there was nothing to skip: no database yet");
        File.Exists(missing).Should().BeFalse();
        Names().Should().BeEmpty();
    }

    [Fact]
    public void WithoutAPredicate_ItStillAlwaysCopies()
    {
        var result = PreMigrationBackup.TakeAndRotate(_f.DbPath, _f.BackupsDir, Config(), DateTime.Now);

        result.CopyPath.Should().NotBeNull();
    }

    [Fact]
    public void ProgramCs_AsksWhetherMigrationsArePending_BeforeItCopiesTheDatabase()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Program.cs")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the repository root holds Program.cs");

        var source = File.ReadAllText(Path.Combine(dir!.FullName, "Program.cs"));
        var call = source.IndexOf("PreMigrationBackup.TakeAndRotate(", StringComparison.Ordinal);

        call.Should().BeGreaterThan(0);
        var statement = source.Substring(call, source.IndexOf(';', call) - call);
        statement.Should().Contain("PreMigrationBackup.HasPendingMigrations(", "the copy is taken only when a migration is pending");
        source.Should().Contain("LogPreMigrationBackupSkipped(", "a start that copies nothing says so in the log");
    }
}

/// <summary>The real predicate against the app's real migrations (a database built by them, one start after another).</summary>
[Collection(PreP008DatabaseTemplate.CollectionName)]
public sealed class PreMigrationBackupRealMigrationsTests : IDisposable
{
    private readonly string _dir = PreP008DatabaseTemplate.NewTempDirectory();
    private readonly string _db;
    private readonly string _backups;

    public PreMigrationBackupRealMigrationsTests(PreP008DatabaseTemplate template)
    {
        _db = template.CopyTo(_dir);
        _backups = Path.Combine(_dir, "Backups");
    }

    public void Dispose()
    {
        PreP008DatabaseTemplate.ReleaseConnections(_db);
        PreP008DatabaseTemplate.DeleteDirectory(_dir);
    }

    private static IConfiguration Config() => new ConfigurationBuilder().Build();

    private string ConnectionString => PreP008DatabaseTemplate.ConnectionStringFor(_db);

    private int CopyCount() => Directory.Exists(_backups) ? Directory.GetFiles(_backups, "app.db.pre-migration-*").Length : 0;

    private async Task MigrateToTheNewestAsync()
    {
        await using var ctx = PreP008DatabaseTemplate.Context(ConnectionString);
        await StartupMigrator.MigrateAsync(ctx, NullLogger.Instance);
    }

    private bool Pending()
    {
        using var ctx = PreP008DatabaseTemplate.Context(ConnectionString);
        return PreMigrationBackup.HasPendingMigrations(ctx);
    }

    [Fact]
    public void ADatabaseBehindTheNewestMigration_HasPendingMigrations()
    {
        Pending().Should().BeTrue();
    }

    [Fact]
    public void TheCheck_LeavesNoOpenConnectionToTheDatabase_SoTheCopyIsTakenWithTheFileClosedAsBeforeTheCheckExisted()
    {
        using var ctx = PreP008DatabaseTemplate.Context(ConnectionString);

        PreMigrationBackup.HasPendingMigrations(ctx);

        // SQLite opens its files without delete-sharing, so a connection left in the pool makes the move fail (Windows).
        var moved = _db + ".moved";
        File.Move(_db, moved);
        File.Move(moved, _db);
    }

    [Fact]
    public async Task ADatabaseAtTheNewestMigration_HasNone()
    {
        await MigrateToTheNewestAsync();

        Pending().Should().BeFalse();
    }

    [Fact]
    public async Task AStart_CopiesOnlyWhenAMigrationIsPending_AndAnUpToDateRestartCopiesNothing()
    {
        // The start before the upgrade: the new build has migrations the database does not have yet -> one copy, then it migrates.
        using (var ctx = PreP008DatabaseTemplate.Context(ConnectionString))
        {
            var first = PreMigrationBackup.TakeAndRotate(_db, _backups, Config(), DateTime.Now, () => PreMigrationBackup.HasPendingMigrations(ctx));
            first.CopyPath.Should().NotBeNull();
            CopyCount().Should().Be(1);
        }

        await MigrateToTheNewestAsync();

        // Every later start (IIS recycle) finds nothing to migrate and copies nothing.
        for (var recycle = 1; recycle <= 3; recycle++)
        {
            using var ctx = PreP008DatabaseTemplate.Context(ConnectionString);
            var result = PreMigrationBackup.TakeAndRotate(_db, _backups, Config(), DateTime.Now, () => PreMigrationBackup.HasPendingMigrations(ctx));
            result.CopyPath.Should().BeNull();
            result.SkippedNoPendingMigrations.Should().BeTrue();
        }

        CopyCount().Should().Be(1, "the recycles added no copy");
    }

    [Fact]
    public async Task AMigrationThatWasNotAppliedIsPendingAgain_SoTheNextStartCopiesAgain()
    {
        await MigrateToTheNewestAsync();
        PreP008DatabaseTemplate.ReleaseConnections(_db);
        await using (var conn = new SqliteConnection(ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = (SELECT MAX(\"MigrationId\") FROM \"__EFMigrationsHistory\");";
            await cmd.ExecuteNonQueryAsync();
        }
        PreP008DatabaseTemplate.ReleaseConnections(_db);

        using var ctx = PreP008DatabaseTemplate.Context(ConnectionString);
        var result = PreMigrationBackup.TakeAndRotate(_db, _backups, Config(), DateTime.Now, () => PreMigrationBackup.HasPendingMigrations(ctx));

        result.CopyPath.Should().NotBeNull();
        BackupTestFolder.Sha256Hex(result.CopyPath!).Should().NotBeNullOrEmpty();
        CopyCount().Should().Be(1);
    }
}
