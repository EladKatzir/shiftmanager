using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Pages.Owner;
using ShiftManager.Services;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 fix round 1 (controller addition): backups taken within the same second no longer collide. A pre-purge copy taken
/// twice in one second used to abort the purge ("Failed to create pre-purge backup"); any other kind used to leave an
/// uncompressed file behind because its zip name was already taken.
/// </summary>
public sealed class BackupSameSecondTests : IDisposable
{
    private readonly BackupTestFolder _f = new();
    private readonly List<IDisposable> _disposables = new();

    public BackupSameSecondTests()
    {
        BackupTestFolder.CreateDatabase(_f.DbPath, rows: 200, tag: "live");
    }

    public void Dispose()
    {
        foreach (var d in _disposables) d.Dispose();
        _f.Dispose();
    }

    private IConfiguration Config(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _f.ConnectionString,
            ["Backup:Directory"] = _f.BackupsDir,
            ["Backup:Retention:Manual"] = "50",
            ["Backup:Retention:Safety"] = "50",
        };
        if (extra != null)
            foreach (var kv in extra) settings[kv.Key] = kv.Value;
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    private IEnumerable<string> Names(string pattern) =>
        Directory.GetFiles(_f.BackupsDir, pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    [Fact]
    public async Task PrePurgeCopies_TakenAtTheSameTimeInParallel_AllSucceedUnderDistinctNames()
    {
        PurgeService NewService()
        {
            var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options);
            _disposables.Add(db);
            var tenant = new Mock<ITenantResolver>();
            tenant.Setup(t => t.GetCurrentTenantId()).Returns(1);
            var accessor = new Mock<IHttpContextAccessor>();
            accessor.Setup(a => a.HttpContext).Returns(new DefaultHttpContext());
            return new PurgeService(db, tenant.Object, Mock.Of<IArchiveService>(), Mock.Of<IAuditLogService>(),
                Mock.Of<ILogger<PurgeService>>(), Config(), accessor.Object, Mock.Of<ICompanyCacheService>());
        }

        var services = Enumerable.Range(0, 12).Select(_ => NewService()).ToList();
        var paths = await Task.WhenAll(services.Select(s => Task.Run(() => s.CreatePrePurgeBackupAsync(_f.BackupsDir))));

        paths.Should().OnlyHaveUniqueItems();
        paths.Should().OnlyContain(p => File.Exists(p) && p.EndsWith(".db.zip", StringComparison.Ordinal));
        Names("pre_purge_*.db").Should().BeEmpty("every copy was zipped and its raw file removed");
    }

    [Fact]
    public async Task ManualBackupsOnTheBackupPage_TakenInQuickSuccession_AreAllZippedUnderDistinctNames()
    {
        var export = new Mock<IDeploymentExportService>();
        export.Setup(e => e.GetLastExportInfo(It.IsAny<string?>())).Returns((ExportManifest?)null);
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "7") }, "test")) };
        var page = new BackupModel(Config(), Mock.Of<IAuditLogService>(), NullLogger<BackupModel>.Instance, export.Object, BlueprintsPageKit.RealLocalizer())
        {
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>()),
        };

        for (var i = 0; i < 6; i++)
            await page.OnPostCreateBackupAsync();

        Names("backup_*.db.zip").Should().HaveCount(6, "six clicks, six backups, however quickly they follow each other");
        Names("backup_*.db").Should().BeEmpty("no uncompressed copy is left because a zip name was taken");
    }

    [Fact]
    public async Task NightlyBackups_TakenInQuickSuccession_AreAllZippedUnderDistinctNames()
    {
        var service = new DatabaseBackupService(Config(), NullLogger<DatabaseBackupService>.Instance);

        var paths = new List<string?>();
        for (var i = 0; i < 6; i++)
        {
            var path = await service.PerformBackupAsync("scheduled");
            // Checked at once: the nightly rotation keeps one backup per day, so an earlier one is pruned by the next run.
            path.Should().NotBeNull();
            path!.Should().EndWith(".zip", "the backup was zipped, not left as a raw file because its zip name was taken");
            File.Exists(path).Should().BeTrue();
            paths.Add(path);
        }

        paths.Should().OnlyHaveUniqueItems();
        Names("app.db.backup-*").Should().OnlyContain(n => n.EndsWith(".zip", StringComparison.Ordinal), "no raw copy is left behind");
    }

    [Fact]
    public async Task Restores_InQuickSuccession_EachKeepTheirOwnZippedSafetyCopy()
    {
        var backup = _f.InBackups("backup_20260101_010101.db");
        BackupTestFolder.CreateDatabase(backup, rows: 20, tag: "older");

        for (var i = 0; i < 4; i++)
            await DatabaseRestorer.RestoreAsync(_f.DbPath, _f.ConnectionString, backup, _f.BackupsDir, null,
                new BackupRetentionOptions(Safety: 50), NullLogger.Instance);

        Names("pre_restore_*.db.zip").Should().HaveCount(4);
        Names("pre_restore_*.db").Should().BeEmpty("no uncompressed safety copy is left because a zip name was taken");
    }
}
