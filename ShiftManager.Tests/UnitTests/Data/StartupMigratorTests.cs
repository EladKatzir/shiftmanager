using System.Data.Common;
using System.Diagnostics;
using System.Text;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ShiftManager.Data;
using ShiftManager.Tests.Helpers;
using Xunit.Abstractions;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// <see cref="StartupMigrator"/> (P0-08 ruling R20): migrations run under an OS-level lock that the operating system
/// releases when its process dies, so an EF Core migration-lock row left by a killed start is provably stale and is
/// removed — while a row held by a LIVE process is never touched; that process is waited for.
///
/// The lock holders here are real child processes (Windows PowerShell, which every supported host has) holding the
/// lock file with <see cref="FileShare.None"/>, exactly as <see cref="StartupMigrator"/> does.
/// </summary>
[Collection(PreP008DatabaseTemplate.CollectionName)]
public sealed class StartupMigratorTests : IDisposable
{
    private static readonly string[] VacuumStatements = { "VACUUM;", "PRAGMA wal_checkpoint(TRUNCATE);" };

    private readonly PreP008DatabaseTemplate _template;
    private readonly ITestOutputHelper _output;
    private readonly string _dir;

    public StartupMigratorTests(PreP008DatabaseTemplate template, ITestOutputHelper output)
    {
        _template = template;
        _output = output;
        _dir = PreP008DatabaseTemplate.NewTempDirectory();
    }

    public void Dispose()
    {
        PreP008DatabaseTemplate.ReleaseConnections(Path.Combine(_dir, "app.db"));
        PreP008DatabaseTemplate.DeleteDirectory(_dir);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Which data sources take the OS lock
    // ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("DataSource=:memory:;Foreign Keys=False")]
    [InlineData("Data Source=app.db;Mode=Memory")]
    [InlineData("DataSource=file:bootsmoke_0123?mode=memory&cache=shared")] // the boot fixture's data source
    [InlineData("Data Source=file::memory:?cache=shared")]
    [InlineData("Data Source=file:shared?vfs=memdb")]
    [InlineData("Data Source=")]                                             // SQLite's private temporary database
    public void ProcessPrivateDataSources_HaveNoDatabaseFile_SoNoOsLock(string connectionString)
    {
        StartupMigrator.GetDatabaseFilePath(connectionString).Should().BeNull();
    }

    [Theory]
    [InlineData("Data Source=app.db", "app.db")]
    [InlineData("Data Source=Data\\app.db;Cache=Shared", "Data\\app.db")]
    [InlineData("Data Source=file:app.db?cache=shared", "app.db")]
    public void RelativeFileDataSources_ResolveAgainstTheCurrentDirectory(string connectionString, string relative)
    {
        StartupMigrator.GetDatabaseFilePath(connectionString).Should().Be(Path.GetFullPath(relative));
    }

    [Theory]
    [InlineData("Data Source=C:\\ShiftManager\\Data\\app.db", "C:\\ShiftManager\\Data\\app.db")] // the production template
    [InlineData("Data Source=file:///C:/ShiftManager/Data/app.db", "C:\\ShiftManager\\Data\\app.db")]
    [InlineData("Data Source=file://localhost/C:/Data/my%20app.db?cache=shared", "C:\\Data\\my app.db")]
    public void AbsoluteFileDataSources_ResolveToThatFile(string connectionString, string expected)
    {
        StartupMigrator.GetDatabaseFilePath(connectionString).Should().Be(expected);
    }

    // ---------------------------------------------------------------------------------------------------------
    // In-memory: no OS lock, still migrates — the boot fixture's path. Also measures what the ApiKeyVacuum
    // migration adds to every such boot.
    // ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnInMemoryDataSource_MigratesEverythingWithoutTheOsLock()
    {
        var cs = $"DataSource=file:startupmigrator_{Guid.NewGuid():N}?mode=memory&cache=shared";
        await using var keepAlive = new SqliteConnection(cs); // as ServerBootSmokeTests.SmokeTestFactory holds one
        await keepAlive.OpenAsync();
        var logger = new ListLogger();
        var timer = new CommandTimer();
        var total = Stopwatch.StartNew();

        await using (var ctx = PreP008DatabaseTemplate.Context(cs, timer))
        {
            await StartupMigrator.MigrateAsync(ctx, logger);
            total.Stop();
            (await ctx.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        }

        logger.Has(19003).Should().BeTrue("the in-memory path is taken and logged");
        logger.Has(19000).Should().BeFalse("no OS lock is taken for a database no other process can open");
        timer.Durations.Keys.Should().Contain(VacuumStatements,
            "VACUUM runs on the shared-cache in-memory database next to an idle keep-alive connection, as at every test boot");
        _output.WriteLine($"All migrations: {total.ElapsedMilliseconds} ms; VACUUM: {timer.Durations["VACUUM;"].TotalMilliseconds:F1} ms; " +
                          $"wal_checkpoint(TRUNCATE): {timer.Durations["PRAGMA wal_checkpoint(TRUNCATE);"].TotalMilliseconds:F1} ms");
    }

    // ---------------------------------------------------------------------------------------------------------
    // File databases: a live holder is waited for; a dead holder's row is removed.
    // ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ALiveProcessHoldingTheLock_MakesTheStartWait_AndItsEfLockRowIsNotDeleted()
    {
        var dbPath = _template.CopyTo(_dir);
        var cs = PreP008DatabaseTemplate.ConnectionStringFor(dbPath);
        await InsertEfLockRowAsync(cs); // the live process's own EF lock, mid-migration
        using var holder = LockHolder.Start(dbPath + StartupMigrator.LockFileSuffix);
        var logger = new ListLogger();
        using var cancel = new CancellationTokenSource();

        try
        {
            await using var ctx = PreP008DatabaseTemplate.Context(cs);
            var start = StartupMigrator.MigrateAsync(ctx, logger, cancel.Token);

            await Task.Delay(TimeSpan.FromSeconds(3));
            start.IsCompleted.Should().BeFalse("a start must wait while another live process is migrating");
            (await EfLockRowsAsync(cs)).Should().Be(1, "a LIVE process's EF lock must never be deleted");
            logger.Has(19001).Should().BeTrue("the wait is logged");

            // The live process finishes: EF deletes its own row, then the process releases the file lock.
            await ExecuteAsync(cs, $"DELETE FROM \"{StartupMigrator.EfMigrationsLockTable}\";");
            holder.ReleaseAndExit();

            await start.WaitAsync(TimeSpan.FromSeconds(60));
        }
        finally
        {
            cancel.Cancel();
        }

        logger.Has(19002).Should().BeFalse("nothing stale was left behind");
        (await PendingAsync(cs)).Should().BeEmpty("the waiting start then applies its migrations");
    }

    [Fact]
    public async Task AProcessKilledWhileHoldingTheLock_LeavesAnEfLockRowThatTheNextStartRemoves()
    {
        var dbPath = _template.CopyTo(_dir);
        var cs = PreP008DatabaseTemplate.ConnectionStringFor(dbPath);
        await InsertEfLockRowAsync(cs);
        using var holder = LockHolder.Start(dbPath + StartupMigrator.LockFileSuffix);
        var logger = new ListLogger();
        using var cancel = new CancellationTokenSource();

        try
        {
            await using var ctx = PreP008DatabaseTemplate.Context(cs);
            var start = StartupMigrator.MigrateAsync(ctx, logger, cancel.Token);

            await Task.Delay(TimeSpan.FromSeconds(2));
            start.IsCompleted.Should().BeFalse("the holder is still alive");

            holder.Kill(); // a real kill: the OS releases the file lock, EF's row stays behind

            var finished = await Task.WhenAny(start, Task.Delay(TimeSpan.FromSeconds(60)));
            finished.Should().BeSameAs(start,
                "after the holder died the start must proceed; waiting forever is the EF Core 9 stale-lock hang");
            await start;
        }
        finally
        {
            cancel.Cancel();
        }

        logger.Has(19002).Should().BeTrue("the stale row is removed and logged");
        (await EfLockRowsAsync(cs)).Should().Be(0);
        (await PendingAsync(cs)).Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------

    private static async Task InsertEfLockRowAsync(string cs)
    {
        // EF Core's own DDL for the lock table (SqliteHistoryRepository); the template's migrations created it already.
        await ExecuteAsync(cs,
            $"CREATE TABLE IF NOT EXISTS \"{StartupMigrator.EfMigrationsLockTable}\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_{StartupMigrator.EfMigrationsLockTable}\" PRIMARY KEY, \"Timestamp\" TEXT NOT NULL);");
        await ExecuteAsync(cs,
            $"INSERT INTO \"{StartupMigrator.EfMigrationsLockTable}\" (\"Id\", \"Timestamp\") VALUES (1, '2026-10-21 08:00:00+00:00');");
    }

    private static async Task<long> EfLockRowsAsync(string cs)
    {
        await using var conn = new SqliteConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM \"{StartupMigrator.EfMigrationsLockTable}\";";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(string cs, string sql)
    {
        await using var conn = new SqliteConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<IReadOnlyList<string>> PendingAsync(string cs)
    {
        await using var ctx = PreP008DatabaseTemplate.Context(cs);
        return (await ctx.Database.GetPendingMigrationsAsync()).ToList();
    }

    /// <summary>A separate process that holds the lock file exactly like <see cref="StartupMigrator"/> does.</summary>
    private sealed class LockHolder : IDisposable
    {
        private readonly Process _process;

        private LockHolder(Process process) => _process = process;

        public static LockHolder Start(string lockFile)
        {
            var script =
                "$f = [System.IO.File]::Open('" + lockFile.Replace("'", "''", StringComparison.Ordinal) + "', 'OpenOrCreate', 'ReadWrite', 'None'); " +
                "[Console]::Out.WriteLine('LOCKED'); [Console]::Out.Flush(); " +
                "[void][Console]::In.ReadLine(); $f.Dispose()";
            var psi = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-EncodedCommand");
            psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));

            var process = Process.Start(psi) ?? throw new InvalidOperationException("powershell.exe did not start");
            var ready = process.StandardOutput.ReadLineAsync();
            if (!ready.Wait(TimeSpan.FromSeconds(30)) || ready.Result != "LOCKED")
            {
                process.Kill(entireProcessTree: true);
                throw new InvalidOperationException("The lock-holder process did not report that it holds the lock.");
            }
            return new LockHolder(process);
        }

        /// <summary>Lets the holder close the file and exit normally.</summary>
        public void ReleaseAndExit()
        {
            _process.StandardInput.WriteLine();
            _process.StandardInput.Flush();
            _process.WaitForExit(30_000).Should().BeTrue("the holder exits once released");
        }

        /// <summary>Kills the holder — the operating system closes its handles, which releases the lock.</summary>
        public void Kill()
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(30_000).Should().BeTrue();
        }

        public void Dispose()
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
            _process.Dispose();
        }
    }

    /// <summary>Measures each non-query command (migration statements run as non-queries).</summary>
    private sealed class CommandTimer : DbCommandInterceptor
    {
        private readonly Dictionary<string, TimeSpan> _durations = new();

        public IReadOnlyDictionary<string, TimeSpan> Durations
        {
            get { lock (_durations) return new Dictionary<string, TimeSpan>(_durations); }
        }

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            lock (_durations) _durations[command.CommandText.Trim()] = eventData.Duration;
            return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
        }
    }
}
