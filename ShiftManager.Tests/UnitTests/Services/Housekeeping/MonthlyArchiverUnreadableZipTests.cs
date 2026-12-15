using FluentAssertions;
using ShiftManager.Services.Housekeeping;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Housekeeping;

/// <summary>
/// Batch-2 review M-1: a zip that cannot be OPENED right now (a scanner or a backup job holds it, a permission problem) is not a zip that
/// is CORRUPT. The first is read again a few times and, if it stays unreadable, the month is left alone (nothing written, nothing
/// deleted, the zip stays where it is, the next run tries again); only a zip that opens and is wrong is set aside as <c>.bad-*</c>.
/// (The zip can be the only copy of rows already deleted from the database.) The tests hold the zip with a handle that denies readers but
/// allows a rename (<see cref="FileShare.Delete"/>): the case where "set aside" would succeed on a file that merely could not be read.
/// </summary>
public sealed class MonthlyArchiverUnreadableZipTests : IAsyncLifetime
{
    private static readonly HousekeepingTable Table = HousekeepingTable.AuditLogs;

    private HousekeepingWorld _w = null!;
    private MonthlyArchiver _a = null!;

    public async Task InitializeAsync()
    {
        _w = await HousekeepingWorld.CreateAsync();
        _a = _w.NewArchiver();
        _a.ReadRetryDelay = TimeSpan.FromMilliseconds(20);
    }

    public async Task DisposeAsync() => await _w.DisposeAsync();

    private static DateTime D(int day) => new(2026, 9, day, 8, 0, 0, DateTimeKind.Utc);

    private string Zip => _w.ZipPath(Table, "2026-09");

    /// <summary>Seeds September and writes (and keeps) its zip with a DryRun, so that the next run has a zip to read.</summary>
    private async Task<List<int>> SeedAndZipAsync()
    {
        var ids = await _w.AddAuditAsync("Seed", D(1), D(2), D(3), D(4), D(5));
        var first = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.DryRun);
        first.Verified.Should().BeTrue();
        File.Exists(Zip).Should().BeTrue();
        return ids;
    }

    [Fact]
    public async Task AZipThatStaysLocked_IsNotSetAside_NothingIsWrittenOrDeleted_AndTheMonthIsReported()
    {
        var ids = await SeedAndZipAsync();
        var before = File.ReadAllBytes(Zip);

        ArchiveMonthResult result;
        using (new FileStream(Zip, FileMode.Open, FileAccess.Read, FileShare.Delete))
            result = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);

        result.Verified.Should().BeFalse();
        result.Deleted.Should().Be(0);
        result.Error.Should().NotBeNullOrEmpty();
        _w.Ids("AuditLogs").Should().Equal(ids, "no row is deleted on the strength of a zip that could not even be read");
        File.Exists(Zip).Should().BeTrue("a zip that could not be opened is not set aside");
        _w.FilesOf(Table, "2026-09.zip.bad-*").Should().BeEmpty();
        _w.FilesOf(Table, "2026-09*.zip").Should().HaveCount(1, "no second zip was written for the same rows");
        File.ReadAllBytes(Zip).Should().Equal(before, "the zip was not touched");
    }

    [Fact]
    public async Task AfterTheLockIsGone_TheNextRunUsesTheSameZip_AndDeletesTheRows()
    {
        var ids = await SeedAndZipAsync();
        using (new FileStream(Zip, FileMode.Open, FileAccess.Read, FileShare.Delete))
            await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);

        var result = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);

        result.Error.Should().BeNull();
        result.Verified.Should().BeTrue();
        result.Deleted.Should().Be(ids.Count);
        _w.FilesOf(Table, "2026-09*.zip").Should().HaveCount(1);
        _w.FilesOf(Table, "*.bad-*").Should().BeEmpty();
    }

    [Fact]
    public async Task AZipThatIsLockedForAMoment_IsReadAgain_AndTheMonthIsArchivedAsUsual()
    {
        var ids = await SeedAndZipAsync();
        _a.ReadRetryDelay = TimeSpan.FromMilliseconds(400);
        var hold = new FileStream(Zip, FileMode.Open, FileAccess.Read, FileShare.Delete);
        var release = Task.Run(async () =>
        {
            await Task.Delay(100);
            hold.Dispose();
        });

        var result = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);
        await release;

        result.Error.Should().BeNull("the second look found the zip readable");
        result.Verified.Should().BeTrue();
        result.Deleted.Should().Be(ids.Count);
        _w.FilesOf(Table, "*.bad-*").Should().BeEmpty();
    }

    [Fact]
    public async Task ATruncatedZip_ThatOpensAsAnErrorNotAsALock_IsStillSetAside_AndTheMonthIsArchivedAgain()
    {
        var ids = await SeedAndZipAsync();
        var bytes = File.ReadAllBytes(Zip);
        File.WriteAllBytes(Zip, bytes.Take(bytes.Length / 2).ToArray());

        var result = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);

        result.Error.Should().BeNull();
        result.Deleted.Should().Be(ids.Count);
        _w.FilesOf(Table, "2026-09.zip.bad-*").Should().HaveCount(1);
        HousekeepingWorld.RowsOf(Zip).Should().HaveCount(ids.Count);
    }
}
