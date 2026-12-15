using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using ShiftManager.Services;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 re-review M-7: renaming a backup that failed its integrity check to the unverified kind is retried a few times
/// (a sharing violation from an antivirus scanner is transient); only when every attempt fails does the file keep its nightly
/// name, with nothing rotated on its account.
/// </summary>
public sealed class BackupUnverifiedRenameRetryTests : IDisposable
{
    private readonly BackupTestFolder _f = new();

    public BackupUnverifiedRenameRetryTests()
    {
        BackupTestFolder.CreateDatabase(_f.DbPath, rows: 250, tag: "live");
        BackupTestFolder.CorruptPages(_f.DbPath, 3, 10);   // the backup of this database fails its integrity check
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

    private DatabaseBackupService NewService(TestLogger<DatabaseBackupService> logger, Action<string, string> move) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = _f.ConnectionString,
                ["Backup:Directory"] = _f.BackupsDir,
            }).Build(), logger)
        {
            LegacyBackupDirectory = Path.Combine(_f.Root, "no-such-legacy-folder"),
            MoveFile = move,
            RenameRetryDelay = TimeSpan.Zero,
        };

    private IEnumerable<string> Names(string pattern = "*") =>
        Directory.GetFiles(_f.BackupsDir, pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    [Fact]
    public async Task Rename_ATransientFailure_IsRetried_AndTheBackupStillEndsUpUnverified()
    {
        var calls = 0;
        var logger = new TestLogger<DatabaseBackupService>();
        var service = NewService(logger, (from, to) =>
        {
            if (++calls <= 2)
                throw new IOException("The process cannot access the file because it is being used by another process.");
            File.Move(from, to);
        });

        var path = await service.PerformBackupAsync("scheduled");

        calls.Should().Be(3, "two failed attempts, then the third works");
        BackupFileNames.ClassOf(Path.GetFileName(path!)).Should().Be(BackupClass.Unverified);
        Names("app.db.backup-*").Should().BeEmpty();
        logger.Inner.Entries.Should().NotContain(e => e.EventId == 18115, "the rename succeeded in the end");
    }

    [Fact]
    public async Task Rename_EveryAttemptFailing_KeepsTheNightlyName_RotatesNothing_AndWarns()
    {
        var now = DateTime.Now;
        var older = Enumerable.Range(1, 12).Select(i => $"app.db.backup-{now.Date.AddDays(-i).AddHours(3):yyyyMMdd-HHmmss}-scheduled.zip").ToList();
        foreach (var n in older) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddDays(-1));
        var calls = 0;
        var logger = new TestLogger<DatabaseBackupService>();
        var service = NewService(logger, (_, _) =>
        {
            calls++;
            throw new IOException("locked");
        });

        var path = await service.PerformBackupAsync("scheduled");

        calls.Should().Be(5, "a bounded number of attempts");
        path.Should().NotBeNull("the backup is kept");
        Path.GetFileName(path!).Should().StartWith(BackupFileNames.NightlyPrefix);
        older.Should().OnlyContain(n => File.Exists(_f.InBackups(n)), "nothing is rotated on the strength of a backup that could not even be marked");
        logger.Inner.Entries.Should().Contain(e => e.EventId == 18115 && e.Level == LogLevel.Warning);
    }
}
