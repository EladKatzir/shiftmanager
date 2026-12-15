using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Services.Housekeeping;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Housekeeping;

/// <summary>
/// PT-27 (R170, R171, PD-9): one month of one table becomes <c>&lt;Table&gt;\&lt;yyyy-MM&gt;.zip</c> (<c>rows.jsonl</c> + <c>manifest.json</c>),
/// verified, and only then (Apply) exactly those rows are deleted. "Now" is 2026-12-15, so the current month is December and the
/// previous one November: only October and older may be archived.
/// </summary>
public sealed class MonthlyArchiverTests : IAsyncLifetime
{
    private HousekeepingWorld _w = null!;
    private MonthlyArchiver _a = null!;

    public async Task InitializeAsync()
    {
        _w = await HousekeepingWorld.CreateAsync();
        _a = _w.NewArchiver();
    }

    public async Task DisposeAsync() => await _w.DisposeAsync();

    private static DateTime D(int month, int day, int hour = 8) => new(2026, month, day, hour, 0, 0, DateTimeKind.Utc);

    /// <summary>Five rows in September, four in October, three in November, two in December.</summary>
    private async Task<(List<int> Sep, List<int> Oct, List<int> Nov, List<int> Dec)> SeedAuditAsync()
    {
        var sep = await _w.AddAuditAsync("Seed", D(9, 1, 0), D(9, 5), D(9, 12), D(9, 20), D(9, 30, 23));
        var oct = await _w.AddAuditAsync("Seed", D(10, 1, 0), D(10, 9), D(10, 20), D(10, 31, 23));
        var nov = await _w.AddAuditAsync("Seed", D(11, 3), D(11, 14), D(11, 30, 23));
        var dec = await _w.AddAuditAsync("Seed", D(12, 1, 0), D(12, 14));
        return (sep, oct, nov, dec);
    }

    // ---- the archive itself ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Apply_WritesAVerifiedZip_AndDeletesExactlyThatMonth()
    {
        var (sep, oct, nov, dec) = await SeedAuditAsync();

        var result = await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 9, HousekeepingMode.Apply);

        result.Error.Should().BeNull();
        result.Rows.Should().Be(5);
        result.Verified.Should().BeTrue();
        result.Deleted.Should().Be(5);
        result.Month.Should().Be("2026-09");
        result.ZipPath.Should().Be(_w.ZipPath(HousekeepingTable.AuditLogs, "2026-09"));
        File.Exists(result.ZipPath).Should().BeTrue();
        HousekeepingWorld.EntryNames(result.ZipPath!).Should().BeEquivalentTo("rows.jsonl", "manifest.json");
        var remaining = _w.Ids("AuditLogs");
        remaining.Should().Equal(oct.Concat(nov).Concat(dec), "September is gone, the other months are untouched");
        sep.Should().OnlyContain(id => !remaining.Contains(id));
    }

    [Fact]
    public async Task TheManifest_CarriesTheCountTheIdRangeAndTheSha256OfRowsJsonl()
    {
        var (sep, _, _, _) = await SeedAuditAsync();

        var result = await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 9, HousekeepingMode.DryRun);

        var manifest = HousekeepingWorld.ManifestOf(result.ZipPath!).RootElement;
        manifest.GetProperty("table").GetString().Should().Be("AuditLogs");
        manifest.GetProperty("month").GetString().Should().Be("2026-09");
        manifest.GetProperty("rowCount").GetInt32().Should().Be(5);
        manifest.GetProperty("minId").GetInt32().Should().Be(sep.Min());
        manifest.GetProperty("maxId").GetInt32().Should().Be(sep.Max());
        manifest.GetProperty("sha256").GetString().Should().Be(HousekeepingWorld.Sha256Hex(HousekeepingWorld.ReadEntry(result.ZipPath!, "rows.jsonl")));
        manifest.GetProperty("createdUtc").GetString().Should().EndWith("Z");
        manifest.TryGetProperty("appVersion", out _).Should().BeTrue();
    }

    [Fact]
    public async Task RowsJsonl_HasOneJsonObjectPerRow_WithEveryColumn_InIdOrder_AndUtcIsoTimestamps()
    {
        var (sep, _, _, _) = await SeedAuditAsync();

        var result = await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 9, HousekeepingMode.DryRun);

        var rows = HousekeepingWorld.RowsOf(result.ZipPath!);
        rows.Select(r => r.RootElement.GetProperty("Id").GetInt32()).Should().Equal(sep.OrderBy(i => i));
        var first = rows[0].RootElement;
        foreach (var column in new[] { "Id", "CompanyId", "UserId", "UserEmail", "UserDisplayName", "Action", "EntityType", "EntityId", "SubjectUserId", "Description", "Details", "Timestamp", "IpAddress", "UserAgent" })
            first.TryGetProperty(column, out _).Should().BeTrue($"column {column} is archived");
        first.GetProperty("Timestamp").GetString().Should().Be("2026-09-01T00:00:00.0000000Z");
        first.GetProperty("Details").ValueKind.Should().Be(JsonValueKind.Null);
        first.GetProperty("Description").GetString().Should().Contain("שלום");
        Encoding.UTF8.GetString(HousekeepingWorld.ReadEntry(result.ZipPath!, "rows.jsonl")).Should().Contain("שלום", "Hebrew text stays readable in the file");
    }

    [Fact]
    public async Task ArchiveCreatedRows_NeverLeaveTheDatabase_AndAreNotInTheZip()
    {
        await SeedAuditAsync();
        var kept = await _w.AddAuditAsync("ArchiveCreated", D(9, 15));

        var result = await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 9, HousekeepingMode.Apply);

        result.Rows.Should().Be(5);
        _w.Ids("AuditLogs").Should().Contain(kept, "ArchiveCreated rows index the Owner archives");
        HousekeepingWorld.RowsOf(result.ZipPath!).Select(r => r.RootElement.GetProperty("Action").GetString()).Should().OnlyContain(a => a == "Seed");
    }

    [Fact]
    public async Task DryRun_WritesAndVerifiesTheZip_ButDeletesNothing()
    {
        var (sep, oct, nov, dec) = await SeedAuditAsync();

        var result = await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 9, HousekeepingMode.DryRun);

        result.Verified.Should().BeTrue();
        result.Rows.Should().Be(5);
        result.Deleted.Should().Be(0);
        File.Exists(result.ZipPath).Should().BeTrue();
        _w.Ids("AuditLogs").Should().Equal(sep.Concat(oct).Concat(nov).Concat(dec));
    }

    [Fact]
    public async Task Off_DoesNothingAtAll()
    {
        var (sep, oct, nov, dec) = await SeedAuditAsync();

        var result = await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 9, HousekeepingMode.Off);

        result.Rows.Should().Be(0);
        result.ZipPath.Should().BeNull();
        _w.FilesOf(HousekeepingTable.AuditLogs).Should().BeEmpty();
        _w.Ids("AuditLogs").Should().HaveCount(sep.Count + oct.Count + nov.Count + dec.Count);
    }

    [Theory]
    [InlineData(2026, 12)]   // the current month
    [InlineData(2026, 11)]   // the previous month
    [InlineData(2027, 1)]    // the future
    public async Task TheCurrentAndThePreviousMonth_AreNeverArchived_EvenWhenAskedDirectly(int year, int month)
    {
        var (sep, oct, nov, dec) = await SeedAuditAsync();

        var result = await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, year, month, HousekeepingMode.Apply);

        result.Error.Should().NotBeNullOrEmpty();
        result.Deleted.Should().Be(0);
        result.ZipPath.Should().BeNull();
        _w.FilesOf(HousekeepingTable.AuditLogs).Should().BeEmpty();
        _w.Ids("AuditLogs").Should().HaveCount(sep.Count + oct.Count + nov.Count + dec.Count);
    }

    [Fact]
    public async Task TheLiveWindowMovesWithTheClock()
    {
        var (_, oct, _, _) = await SeedAuditAsync();
        _w.Time.Set(new DateTime(2027, 1, 3, 3, 30, 0, DateTimeKind.Utc));   // January: November is now archivable, December stays

        (await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 12, HousekeepingMode.Apply)).Error.Should().NotBeNull();
        var november = await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 11, HousekeepingMode.Apply);

        november.Error.Should().BeNull();
        november.Deleted.Should().Be(3);
        var remaining = _w.Ids("AuditLogs");
        oct.Should().OnlyContain(id => remaining.Contains(id), "October is archivable too but nobody asked for it");
    }

    [Fact]
    public async Task AMonthWithNoRows_WritesNoZip()
    {
        await SeedAuditAsync();

        var result = await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 3, HousekeepingMode.Apply);

        result.Rows.Should().Be(0);
        result.ZipPath.Should().BeNull();
        result.Error.Should().BeNull();
        _w.FilesOf(HousekeepingTable.AuditLogs).Should().BeEmpty();
    }

    [Fact]
    public async Task MonthBoundaries_AreUtc_AndTheFirstInstantOfAMonthBelongsToThatMonth()
    {
        var ids = await _w.AddAuditAsync("Seed",
            new DateTime(2026, 8, 31, 23, 59, 59, 999, DateTimeKind.Utc),
            new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 9, 30, 23, 59, 59, 999, DateTimeKind.Utc),
            new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));

        var result = await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 9, HousekeepingMode.Apply);

        result.Rows.Should().Be(2);
        _w.Ids("AuditLogs").Should().Equal(new[] { ids[0], ids[3] });
    }

    // ---- the other three tables ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ApiRequestLogs_EmailApiLogs_GriffinApiLogs_AreArchivedTheSameWay()
    {
        await _w.AddApiRequestLogsAsync(D(9, 2), D(9, 3), D(11, 3));
        await _w.AddEmailApiLogsAsync(D(9, 2), D(10, 3));
        await _w.AddGriffinApiLogsAsync(D(9, 2), D(9, 8), D(9, 9), D(12, 1));

        var api = await _a.ArchiveMonthAsync(HousekeepingTable.ApiRequestLogs, 2026, 9, HousekeepingMode.Apply);
        var email = await _a.ArchiveMonthAsync(HousekeepingTable.EmailApiLogs, 2026, 9, HousekeepingMode.Apply);
        var griffin = await _a.ArchiveMonthAsync(HousekeepingTable.GriffinApiLogs, 2026, 9, HousekeepingMode.Apply);

        (api.Rows, api.Deleted, api.Verified).Should().Be((2, 2, true));
        (email.Rows, email.Deleted, email.Verified).Should().Be((1, 1, true));
        (griffin.Rows, griffin.Deleted, griffin.Verified).Should().Be((3, 3, true));
        _w.Count("ApiRequestLogs").Should().Be(1);
        _w.Count("EmailApiLogs").Should().Be(1);
        _w.Count("GriffinApiLogs").Should().Be(1);
        HousekeepingWorld.RowsOf(api.ZipPath!)[0].RootElement.TryGetProperty("Path", out _).Should().BeTrue();
        HousekeepingWorld.RowsOf(email.ZipPath!)[0].RootElement.TryGetProperty("RecipientEmail", out _).Should().BeTrue();
        HousekeepingWorld.RowsOf(griffin.ZipPath!)[0].RootElement.TryGetProperty("RequestUrl", out _).Should().BeTrue();
    }

    [Fact]
    public async Task ABatchLargerThanTheDeleteBatch_IsDeletedCompletely()
    {
        var many = Enumerable.Range(0, 2350).Select(i => D(9, 1).AddMinutes(i)).ToArray();
        var ids = await _w.AddAuditAsync("Seed", many);

        var result = await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 9, HousekeepingMode.Apply);

        result.Rows.Should().Be(2350);
        result.Deleted.Should().Be(2350);
        _w.Count("AuditLogs").Should().Be(0);
        HousekeepingWorld.RowsOf(result.ZipPath!).Should().HaveCount(2350);
        ids.Should().HaveCount(2350);
    }

    // ---- listing, stats, download paths -----------------------------------------------------------------------------------------

    [Fact]
    public async Task ListArchives_ReadsTheManifestsOfEveryZip()
    {
        await SeedAuditAsync();
        await _w.AddApiRequestLogsAsync(D(10, 2));
        await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 9, HousekeepingMode.Apply);
        await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 10, HousekeepingMode.Apply);
        await _a.ArchiveMonthAsync(HousekeepingTable.ApiRequestLogs, 2026, 10, HousekeepingMode.Apply);

        var list = await _a.ListArchivesAsync();

        list.Select(a => (a.Table, a.ArchiveId, a.Month, a.Rows)).Should().BeEquivalentTo(new[]
        {
            (HousekeepingTable.AuditLogs, "2026-09", "2026-09", 5),
            (HousekeepingTable.AuditLogs, "2026-10", "2026-10", 4),
            (HousekeepingTable.ApiRequestLogs, "2026-10", "2026-10", 1),
        });
        list.Should().OnlyContain(a => a.SizeBytes > 0 && a.Sha256.Length == 64);
        _a.HasArchives(HousekeepingTable.AuditLogs).Should().BeTrue();
        _a.HasArchives(HousekeepingTable.EmailApiLogs).Should().BeFalse();
    }

    [Fact]
    public async Task GetArchivableMonths_ListsTheMonthsOlderThanThePreviousOne()
    {
        await SeedAuditAsync();
        await _w.AddAuditAsync("ArchiveCreated", D(6, 1));

        var months = await _a.GetArchivableMonthsAsync(HousekeepingTable.AuditLogs);

        months.Should().Equal("2026-09", "2026-10");
    }

    [Fact]
    public async Task GetStats_CountsRowsAndFindsTheOldest()
    {
        await SeedAuditAsync();

        var stats = (await _a.GetStatsAsync()).Single(s => s.Table == HousekeepingTable.AuditLogs);

        stats.RowsInDatabase.Should().Be(14);
        stats.OldestUtc.Should().Be(D(9, 1, 0));
        (await _a.GetStatsAsync()).Single(s => s.Table == HousekeepingTable.EmailApiLogs).OldestUtc.Should().BeNull();
    }

    [Theory]
    [InlineData("2026-09", true)]
    [InlineData("2026-09-2", true)]
    [InlineData("..\\2026-09", false)]
    [InlineData("../AuditLogs/2026-09", false)]
    [InlineData("2026-9", false)]
    [InlineData("2026-09.zip", false)]
    [InlineData("", false)]
    [InlineData("2026-13", true)]   // shape only: the file just does not exist
    public async Task TryGetArchivePath_BuildsThePathServerSide_FromAValidatedId(string id, bool wellFormed)
    {
        await SeedAuditAsync();
        await _a.ArchiveMonthAsync(HousekeepingTable.AuditLogs, 2026, 9, HousekeepingMode.DryRun);
        File.Copy(_w.ZipPath(HousekeepingTable.AuditLogs, "2026-09"), _w.ZipPath(HousekeepingTable.AuditLogs, "2026-09-2"));

        var path = _a.TryGetArchivePath(HousekeepingTable.AuditLogs, id);

        if (wellFormed && File.Exists(_w.ZipPath(HousekeepingTable.AuditLogs, id)))
            path.Should().Be(_w.ZipPath(HousekeepingTable.AuditLogs, id));
        else
            path.Should().BeNull();
    }

    [Theory]
    [InlineData("AuditLogs", true)]
    [InlineData("ApiRequestLogs", true)]
    [InlineData("auditlogs", false)]
    [InlineData("0", false)]
    [InlineData("..\\AuditLogs", false)]
    [InlineData("Users", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TableNamesFromARequest_AreOnlyTheEnumNames(string? name, bool known)
    {
        (HousekeepingTables.TryParse(name) is not null).Should().Be(known);
    }

    // ---- the descriptors match the EF model ----------------------------------------------------------------------------------------

    [Fact]
    public void EveryDescriptor_NamesATableAndColumnsThatExistInTheModel()
    {
        var entityTypes = _w.Fixture.Db.Model.GetEntityTypes().ToDictionary(t => t.GetTableName()!, t => t);
        foreach (var spec in HousekeepingTables.All)
        {
            entityTypes.Should().ContainKey(spec.SqlTable);
            var table = entityTypes[spec.SqlTable];
            var columns = table.GetProperties().Select(p => p.GetColumnName()).ToList();
            columns.Should().Contain(new[] { "Id", spec.TimestampColumn });
            columns.First().Should().Be("Id", "the archive reads Id first");
            if (spec.Table == HousekeepingTable.AuditLogs)
                columns.Should().Contain("Action", "the ArchiveCreated exclusion reads it");
        }
    }
}
