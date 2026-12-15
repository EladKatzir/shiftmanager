using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Data;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-29 (R171): the pre-purge copy is zipped and capped at the last three. Only the copy step of the purge is
/// exercised here (<c>CreatePrePurgeBackupAsync</c>); the purge itself is untouched.
/// </summary>
public sealed class PurgeServicePrePurgeZipTests : IDisposable
{
    private readonly BackupTestFolder _f = new();
    private readonly List<IDisposable> _disposables = new();

    public PurgeServicePrePurgeZipTests()
    {
        BackupTestFolder.CreateDatabase(_f.DbPath, rows: 200, tag: "live");
    }

    public void Dispose()
    {
        foreach (var d in _disposables) d.Dispose();
        _f.Dispose();
    }

    private PurgeService NewService(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?> { ["ConnectionStrings:Default"] = _f.ConnectionString };
        if (extra != null)
            foreach (var kv in extra) settings[kv.Key] = kv.Value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options);
        _disposables.Add(db);
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(1);
        var accessor = new Mock<IHttpContextAccessor>();
        accessor.Setup(a => a.HttpContext).Returns(new DefaultHttpContext());

        return new PurgeService(db, tenant.Object, Mock.Of<IArchiveService>(), Mock.Of<IAuditLogService>(),
            Mock.Of<ILogger<PurgeService>>(), configuration, accessor.Object, Mock.Of<ICompanyCacheService>());
    }

    private IEnumerable<string> Names(string pattern = "*") =>
        Directory.GetFiles(_f.BackupsDir, pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    [Fact]
    public async Task PrePurgeCopy_IsAZipHoldingTheDatabase_AndTheUncompressedCopyIsGone()
    {
        var path = await NewService().CreatePrePurgeBackupAsync(_f.BackupsDir);

        Path.GetFileName(path).Should().MatchRegex(@"^pre_purge_\d{8}_\d{6}-\d{3}-[0-9a-f]{6}\.db\.zip$");
        Names().Should().ContainSingle().Which.Should().Be(Path.GetFileName(path));
        var inner = _f.ExtractOnlyEntry(path);
        BackupTestFolder.ReadTag(inner).Should().Be("live");
        BackupTestFolder.RowCount(inner).Should().Be(200);
        BackupTestFolder.IntegrityCheck(inner).Should().Be("ok");
    }

    [Fact]
    public async Task PrePurgeCopy_KeepsTheLastThreePrePurgeCopies_AndLeavesOtherKindsAlone()
    {
        var now = DateTime.Now;
        for (var i = 1; i <= 5; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, $"pre_purge_{now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-i));
        for (var i = 1; i <= 4; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, $"pre_restore_{now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-i));

        var path = await NewService().CreatePrePurgeBackupAsync(_f.BackupsDir);

        Names("pre_purge_*").Should().BeEquivalentTo(new[]
        {
            Path.GetFileName(path),
            $"pre_purge_{now.AddDays(-1):yyyyMMdd_HHmmss}.db.zip",
            $"pre_purge_{now.AddDays(-2):yyyyMMdd_HHmmss}.db.zip",
        });
        Names("pre_restore_*").Should().HaveCount(4, "a purge prunes only the pre-purge copies (PT-29 fix round 1, I-2)");
    }

    [Fact]
    public async Task PrePurgeCopy_NeverPrunesNightlyManualOrHandPlacedFiles()
    {
        var now = DateTime.Now;
        var others = new List<string>();
        for (var i = 1; i <= 12; i++) others.Add(BackupTestFolder.TouchFile(_f.BackupsDir, $"app.db.backup-{now.Date.AddDays(-i).AddHours(3):yyyyMMdd-HHmmss}-scheduled.zip", now.AddDays(-i)));
        for (var i = 1; i <= 8; i++) others.Add(BackupTestFolder.TouchFile(_f.BackupsDir, $"backup_{now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-i)));
        others.Add(BackupTestFolder.TouchFile(_f.BackupsDir, "pre_purge_x.db", now.AddYears(-1)));

        await NewService().CreatePrePurgeBackupAsync(_f.BackupsDir);

        others.Should().OnlyContain(p => File.Exists(p), "the purge's copy rotates only the pre-purge copies (PT-29 fix round 1, I-2, I-3)");
    }

    [Fact]
    public async Task PrePurgeCopy_RetentionCountComesFromConfiguration()
    {
        var now = DateTime.Now;
        for (var i = 1; i <= 5; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, $"pre_purge_{now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-i));

        await NewService(new() { ["Backup:Retention:Safety"] = "1" }).CreatePrePurgeBackupAsync(_f.BackupsDir);

        Names("pre_purge_*").Should().ContainSingle();
    }

    [Fact]
    public async Task PrePurgeCopy_WhenItCannotBeZipped_IsKeptUncompressed_AndThePurgeIsNotAborted()
    {
        // The zip does not verify (forced: the temporary zip is damaged after it was written): the original is kept.
        using var failing = BackupTestFolder.CorruptEveryZip();

        var path = await NewService().CreatePrePurgeBackupAsync(_f.BackupsDir);

        Path.GetFileName(path).Should().MatchRegex(@"^pre_purge_\d{8}_\d{6}-\d{3}-[0-9a-f]{6}\.db$");
        BackupTestFolder.ReadTag(path).Should().Be("live", "the uncompressed copy is a complete backup");
        Names("*.zip*").Should().BeEmpty("no zip and no temporary zip is left behind");
    }

    [Fact]
    public async Task PrePurgeCopy_WithoutAFolderArgument_GoesToTheConfiguredBackupDirectory()
    {
        var configured = Path.Combine(_f.Root, "ConfiguredBackups");

        var path = await NewService(new() { ["Backup:Directory"] = configured }).CreatePrePurgeBackupAsync();

        Path.GetDirectoryName(path).Should().Be(configured);
        File.Exists(path).Should().BeTrue();
    }
}
