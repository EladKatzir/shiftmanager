using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Services.Housekeeping;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Housekeeping;

/// <summary>
/// PT-30 (Q28 = A + C): after a nightly Apply run that deleted rows, the database is vacuumed once a month (inside the window, when the
/// drive has twice the database size free), and the Owner can do it by hand. The mechanics run on a real database file in a temp folder;
/// the scheduling runs on a <see cref="HousekeepingWorld"/> with a vacuum double.
/// </summary>
public sealed class VacuumStepTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pts9", "vac-" + Guid.NewGuid().ToString("N"));

    public VacuumStepTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- the mechanics on a real file ------------------------------------------------------------------------------------------------------

    /// <summary>A database file with 3,000 rows of 2 KB of which 90 % are then deleted: lots of free pages in a file that has not shrunk.</summary>
    private string NewDatabase(bool wal = false, string name = "app.db")
    {
        var path = Path.Combine(_dir, name);
        using var conn = new SqliteConnection($"Data Source={path};Pooling=False");
        conn.Open();
        Exec(conn, wal ? "PRAGMA journal_mode=WAL;" : "PRAGMA journal_mode=DELETE;");
        Exec(conn, "CREATE TABLE T (Id INTEGER PRIMARY KEY, Payload BLOB NOT NULL);");
        Exec(conn, "WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c WHERE x < 3000) INSERT INTO T (Payload) SELECT zeroblob(2000) FROM c;");
        Exec(conn, "DELETE FROM T WHERE Id % 10 <> 0;");
        Exec(conn, "PRAGMA wal_checkpoint(TRUNCATE);");
        return path;
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static long RowCount(string path)
    {
        using var conn = new SqliteConnection($"Data Source={path};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM T";
        return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static SqliteDatabaseVacuum NewVacuum(string connectionString, long? freeBytes, int? busyMs = null, Action? onDiskRead = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = connectionString }).Build();
        var disk = new Mock<IDiskSpace>();
        disk.Setup(d => d.GetFreeBytes(It.IsAny<string>())).Returns(() =>
        {
            onDiskRead?.Invoke();
            return freeBytes;
        });
        var vacuum = new SqliteDatabaseVacuum(configuration, disk.Object, NullLogger<SqliteDatabaseVacuum>.Instance);
        if (busyMs.HasValue)
            vacuum.BusyTimeoutMilliseconds = busyMs.Value;
        return vacuum;
    }

    private static string Fingerprint(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    [Fact]
    public async Task Vacuum_GivesTheFreedPagesBackToTheDisk_AndKeepsEveryRemainingRow()
    {
        var path = NewDatabase();
        var before = new FileInfo(path).Length;

        var result = await NewVacuum($"Data Source={path}", freeBytes: before * 2).VacuumAsync();

        result.Outcome.Should().Be(VacuumOutcome.Done);
        result.BytesBefore.Should().Be(before);
        result.BytesAfter.Should().Be(new FileInfo(path).Length).And.BeLessThan(before / 2, "90 % of the rows were deleted");
        result.Duration.Should().BeGreaterThan(TimeSpan.Zero);
        RowCount(path).Should().Be(300);
    }

    [Fact]
    public async Task Vacuum_InWalMode_CheckpointsTheLog_SoTheMainFileShrinksToo()
    {
        var path = NewDatabase(wal: true);
        var before = new FileInfo(path).Length;

        var result = await NewVacuum($"Data Source={path}", freeBytes: before * 2).VacuumAsync();

        result.Outcome.Should().Be(VacuumOutcome.Done);
        result.BytesAfter.Should().Be(new FileInfo(path).Length).And.BeLessThan(before / 2);
        RowCount(path).Should().Be(300);
    }

    [Fact]
    public async Task LessThanTwiceTheDatabaseSizeFree_Skips_AndTheFileIsNotTouched()
    {
        var path = NewDatabase();
        var size = new FileInfo(path).Length;
        var fingerprint = Fingerprint(path);

        var result = await NewVacuum($"Data Source={path}", freeBytes: 2 * size - 1).VacuumAsync();

        result.Outcome.Should().Be(VacuumOutcome.Skipped);
        result.Skip.Should().Be(VacuumSkipReason.NotEnoughDiskSpace);
        result.BytesBefore.Should().Be(size);
        result.Detail.Should().NotBeNullOrEmpty();
        Fingerprint(path).Should().Be(fingerprint);
    }

    [Fact]
    public async Task Exactly_TwiceTheDatabaseSizeFree_IsEnough()
    {
        var path = NewDatabase();
        var size = new FileInfo(path).Length;

        var result = await NewVacuum($"Data Source={path}", freeBytes: 2 * size).VacuumAsync();

        result.Outcome.Should().Be(VacuumOutcome.Done);
    }

    [Fact]
    public async Task AnUnreadableDrive_Skips_BecauseTheRuleCannotBeChecked()
    {
        var path = NewDatabase();
        var fingerprint = Fingerprint(path);

        var result = await NewVacuum($"Data Source={path}", freeBytes: null).VacuumAsync();

        result.Skip.Should().Be(VacuumSkipReason.DiskSpaceUnknown);
        Fingerprint(path).Should().Be(fingerprint);
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=does-not-exist-pts9.db")]
    public async Task ADatabaseThatIsNotAFileOnDisk_Skips_AndCreatesNothing(string connectionString)
    {
        var result = await NewVacuum(connectionString, freeBytes: long.MaxValue).VacuumAsync();

        result.Outcome.Should().Be(VacuumOutcome.Skipped);
        result.Skip.Should().Be(VacuumSkipReason.NotAFile);
        File.Exists("does-not-exist-pts9.db").Should().BeFalse("opening the connection must not create an empty database");
    }

    [Fact]
    public async Task WhenAnotherConnectionHoldsTheDatabase_VacuumGivesUpAfterTheBusyTimeout_AndNothingChanges()
    {
        var path = NewDatabase();
        var size = new FileInfo(path).Length;
        var fingerprint = Fingerprint(path);
        var vacuum = NewVacuum($"Data Source={path}", freeBytes: size * 2, busyMs: 200);

        using (var blocker = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            blocker.Open();
            Exec(blocker, "BEGIN IMMEDIATE;");
            var result = await vacuum.VacuumAsync();

            result.Outcome.Should().Be(VacuumOutcome.Failed);
            result.Detail.Should().NotBeNullOrEmpty();
            result.BytesAfter.Should().Be(size);
        }

        Fingerprint(path).Should().Be(fingerprint, "a refused VACUUM changes nothing");
        (await vacuum.VacuumAsync()).Outcome.Should().Be(VacuumOutcome.Done, "once the other connection let go it works");
    }

    [Fact]
    public void TheBusyTimeout_IsThirtySeconds_ByDefault()
    {
        SqliteDatabaseVacuum.DefaultBusyTimeoutMilliseconds.Should().Be(30_000);
        NewVacuum("Data Source=x.db", 0).BusyTimeoutMilliseconds.Should().Be(30_000);
        SqliteDatabaseVacuum.RequiredFreeSpaceFactor.Should().Be(2);
    }

    [Fact]
    public async Task TwoVacuumsAtOnce_OnlyTheFirstRuns()
    {
        var path = NewDatabase();
        var size = new FileInfo(path).Length;
        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var vacuum = NewVacuum($"Data Source={path}", size * 2, onDiskRead: () =>
        {
            inside.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        });

        var first = Task.Run(() => vacuum.VacuumAsync());
        inside.Wait(TimeSpan.FromSeconds(20)).Should().BeTrue();
        var second = await vacuum.VacuumAsync();
        release.Set();

        second.Skip.Should().Be(VacuumSkipReason.AlreadyRunning);
        (await first).Outcome.Should().Be(VacuumOutcome.Done);
    }

    // ---- the monthly decision in the nightly run -------------------------------------------------------------------------------------------

    private static readonly DateTime Sep = new(2026, 9, 5, 8, 0, 0, DateTimeKind.Utc);

    private static async Task<HousekeepingWorld> NightAsync(int day, int hour, int minute, Dictionary<string, string?>? config = null, bool withRowsToArchive = true)
    {
        var world = await HousekeepingWorld.CreateAsync(HousekeepingWorld.LocalToUtc(2026, 12, day, hour, minute), config);
        if (withRowsToArchive)
            await world.AddAuditAsync("Seed", Sep, Sep.AddDays(1));
        return world;
    }

    private static int VacuumRows(HousekeepingWorld world, string action = "HousekeepingVacuum") => (int)world.Count("AuditLogs", $"Action = '{action}'");

    [Fact]
    public async Task AfterADeletingApplyRun_InsideTheWindow_TheDatabaseIsVacuumed_AndTheMonthIsRecorded()
    {
        await using var world = await NightAsync(3, 4, 0);

        var report = await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        report.RowsDeleted.Should().Be(2);
        world.Vacuum.Verify(v => v.VacuumAsync(It.IsAny<CancellationToken>()), Times.Once);
        report.Vacuum!.Outcome.Should().Be(VacuumOutcome.Done);
        var row = (await world.AuditRowsAsync("HousekeepingVacuum")).Should().ContainSingle().Subject;
        row.Description.Should().Contain("1000000 -> 600000 bytes");
        (await world.AuditRowsAsync("HousekeepingRun")).Single().Details.Should().Contain("Vacuum: done");
    }

    [Fact]
    public async Task TheVacuum_RunsAfterTheArchivedRowsWereDeleted()
    {
        await using var world = await NightAsync(3, 4, 0);
        long seedRowsWhenVacuumRan = -1;
        world.Vacuum.Setup(v => v.VacuumAsync(It.IsAny<CancellationToken>())).Returns(() =>
        {
            seedRowsWhenVacuumRan = world.Count("AuditLogs", "Action = 'Seed'");
            return Task.FromResult(VacuumResult.Done(10, 5, TimeSpan.FromSeconds(1)));
        });

        await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        seedRowsWhenVacuumRan.Should().Be(0, "VACUUM can only give back the pages the delete freed");
    }

    [Fact]
    public async Task ARunThatDeletedNothing_DoesNotVacuum()
    {
        await using var world = await NightAsync(3, 4, 0, withRowsToArchive: false);

        var report = await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        report.Vacuum.Should().BeNull();
        world.Vacuum.Verify(v => v.VacuumAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeletedNotificationsAlone_AreADeletingRun()
    {
        await using var world = await NightAsync(20, 4, 0, withRowsToArchive: false);
        var user = await world.AddUserAsync();
        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await world.AddNotificationsAsync(user, (true, old, old));

        await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        world.Vacuum.Verify(v => v.VacuumAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("DryRun", "Monthly")]
    [InlineData("Apply", "Off")]
    public async Task InDryRun_OrWithTheVacuumOff_NothingIsVacuumed(string mode, string vacuumSetting)
    {
        await using var world = await NightAsync(3, 4, 0, new Dictionary<string, string?> { ["Housekeeping:Mode"] = mode, ["Housekeeping:Vacuum"] = vacuumSetting });

        await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        world.Vacuum.Verify(v => v.VacuumAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TheManualDryRun_NeverVacuums()
    {
        await using var world = await NightAsync(3, 4, 0);

        await world.NewJob().RunAsync(HousekeepingRunKind.ManualDryRun);

        world.Vacuum.Verify(v => v.VacuumAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(3, 30, true)]
    [InlineData(4, 0, true)]
    [InlineData(4, 59, true)]
    [InlineData(3, 29, false)]
    [InlineData(5, 0, false)]
    [InlineData(10, 0, false)]
    [InlineData(23, 30, false)]
    public async Task OnlyInsideTheWindow_ThirtyThirtyToFiveOClock_IsTheDatabaseVacuumed(int hour, int minute, bool vacuumed)
    {
        await using var world = await NightAsync(3, hour, minute);

        await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        world.Vacuum.Verify(v => v.VacuumAsync(It.IsAny<CancellationToken>()), vacuumed ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task TheWindow_IsConfigurable()
    {
        await using var world = await NightAsync(3, 22, 30, new Dictionary<string, string?> { ["Housekeeping:VacuumWindow"] = "22:00-23:00" });

        await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        world.Vacuum.Verify(v => v.VacuumAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OncePerMonth_ASecondDeletingRunDoesNotVacuumAgain_TheNextMonthDoes()
    {
        await using var world = await NightAsync(3, 4, 0);
        var job = world.NewJob();
        await job.RunAsync(HousekeepingRunKind.Scheduled);

        world.Time.Set(HousekeepingWorld.LocalToUtc(2026, 12, 4, 4, 0));
        await world.AddAuditAsync("Seed2", Sep.AddDays(2));
        await job.RunAsync(HousekeepingRunKind.Scheduled);
        world.Vacuum.Verify(v => v.VacuumAsync(It.IsAny<CancellationToken>()), Times.Once);

        world.Time.Set(HousekeepingWorld.LocalToUtc(2027, 1, 3, 4, 0));
        await world.AddAuditAsync("Seed3", new DateTime(2026, 10, 5, 8, 0, 0, DateTimeKind.Utc));
        await job.RunAsync(HousekeepingRunKind.Scheduled);
        world.Vacuum.Verify(v => v.VacuumAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task ASkippedVacuum_IsReported_ButDoesNotCountAsTheMonthsVacuum_SoTheNextNightTriesAgain()
    {
        await using var world = await NightAsync(3, 4, 0);
        world.Vacuum.Setup(v => v.VacuumAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(VacuumResult.Skipped(VacuumSkipReason.NotEnoughDiskSpace, 5_000_000, "Free space is less than twice the database size."));
        var job = world.NewJob();

        var first = await job.RunAsync(HousekeepingRunKind.Scheduled);

        first.Vacuum!.Skip.Should().Be(VacuumSkipReason.NotEnoughDiskSpace);
        first.Errors.Should().BeEmpty("a skip for lack of space is not a failure of the run");
        VacuumRows(world).Should().Be(0);
        (await world.AuditRowsAsync("HousekeepingRun")).Single().Details.Should().Contain("Vacuum: skipped");

        world.Time.Set(HousekeepingWorld.LocalToUtc(2026, 12, 4, 4, 0));
        await world.AddAuditAsync("Seed2", Sep.AddDays(2));
        await job.RunAsync(HousekeepingRunKind.Scheduled);

        world.Vacuum.Verify(v => v.VacuumAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task AFailedVacuum_IsAProblemOfTheRun_AuditedOnItsOwn_AndTheRunStillFinishes()
    {
        await using var world = await NightAsync(3, 4, 0);
        world.Vacuum.Setup(v => v.VacuumAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(VacuumResult.Failed(5_000_000, TimeSpan.FromSeconds(31), "database is locked"));

        var report = await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        report.ShouldFinishWithProblem("vacuum");
        VacuumRows(world, "HousekeepingVacuumFailed").Should().Be(1);
        VacuumRows(world).Should().Be(0, "only a vacuum that worked marks the month");
        world.Telemetry.Verify(t => t.CleanupOldDataAsync(30), Times.Once);
    }

    [Fact]
    public async Task AVacuumThatThrows_IsReported_AndDoesNotStopTheRun()
    {
        await using var world = await NightAsync(3, 4, 0);
        world.Vacuum.Setup(v => v.VacuumAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("boom"));

        var report = await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        report.ShouldFinishWithProblem("vacuum");
        (await world.AuditRowsAsync("HousekeepingRun")).Should().ContainSingle();
    }

    // ---- the manual button ---------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Off", "Off")]
    [InlineData("DryRun", "Monthly")]
    public async Task VacuumNow_RunsWhateverTheModeTheWindowOrTheDeletions(string mode, string vacuumSetting)
    {
        await using var world = await NightAsync(20, 10, 0, new Dictionary<string, string?> { ["Housekeeping:Mode"] = mode, ["Housekeeping:Vacuum"] = vacuumSetting }, withRowsToArchive: false);

        var result = await world.NewJob().VacuumNowAsync();

        result.Outcome.Should().Be(VacuumOutcome.Done);
        world.Vacuum.Verify(v => v.VacuumAsync(It.IsAny<CancellationToken>()), Times.Once);
        var row = (await world.AuditRowsAsync("HousekeepingVacuum")).Should().ContainSingle().Subject;
        row.Description.Should().Contain("manual");
    }

    [Fact]
    public async Task VacuumNow_WhileAHousekeepingRunIsInProgress_IsSkipped_AndStartsNothing()
    {
        await using var world = await NightAsync(3, 4, 0, withRowsToArchive: false);
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        world.Telemetry.Setup(t => t.CleanupOldDataAsync(It.IsAny<int>())).Returns(async () =>
        {
            entered.TrySetResult();
            await release.Task;
            return (0, 0, 0);
        });
        var job = world.NewJob();
        var running = job.RunAsync(HousekeepingRunKind.Scheduled);
        await entered.Task;

        var result = await job.VacuumNowAsync();
        release.SetResult();
        await running;

        result.Skip.Should().Be(VacuumSkipReason.AlreadyRunning);
        world.Vacuum.Verify(v => v.VacuumAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ASkippedManualVacuum_WritesNoVacuumRow_AndReturnsTheReason()
    {
        await using var world = await NightAsync(20, 10, 0, withRowsToArchive: false);
        world.Vacuum.Setup(v => v.VacuumAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(VacuumResult.Skipped(VacuumSkipReason.NotEnoughDiskSpace, 5_000_000, "Free space is less than twice the database size."));

        var result = await world.NewJob().VacuumNowAsync();

        result.Skip.Should().Be(VacuumSkipReason.NotEnoughDiskSpace);
        VacuumRows(world).Should().Be(0);
    }
}

internal static class VacuumReportAssertions
{
    /// <summary>The run finished and one of its problems is about the vacuum.</summary>
    public static void ShouldFinishWithProblem(this HousekeepingRunReport report, string word)
    {
        report.Ran.Should().BeTrue();
        report.Errors.Should().ContainSingle(e => e.Contains(word, StringComparison.OrdinalIgnoreCase));
    }
}
