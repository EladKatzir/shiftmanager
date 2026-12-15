using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Pages.Owner;
using ShiftManager.Services;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-29 (R171): the Owner Backup page. A manual backup becomes a zip; the page lists zips, plain and encrypted files;
/// restoring from a zip works end to end on a temp database; a hostile zip is refused and the live database stays
/// byte-identical. The page model is built directly over real SQLite files under %TEMP%\pts9.
/// </summary>
public sealed class OwnerBackupZipRestoreTests : IDisposable
{
    private const string Pass = "page passphrase";

    private readonly BackupTestFolder _f = new();
    private readonly Mock<IAuditLogService> _audit = new();

    public OwnerBackupZipRestoreTests()
    {
        BackupTestFolder.CreateDatabase(_f.DbPath, rows: 300, tag: "live");
    }

    public void Dispose() => _f.Dispose();

    private BackupModel NewPage(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _f.ConnectionString,
            ["Backup:Directory"] = _f.BackupsDir,
        };
        if (extra != null)
            foreach (var kv in extra) settings[kv.Key] = kv.Value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var export = new Mock<IDeploymentExportService>();
        export.Setup(e => e.GetLastExportInfo(It.IsAny<string?>())).Returns((ExportManifest?)null);

        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "7") }, "test")),
        };
        return new BackupModel(configuration, _audit.Object, NullLogger<BackupModel>.Instance, export.Object, BlueprintsPageKit.RealLocalizer())
        {
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>()),
        };
    }

    private static string Message(BackupModel page, string key) => page.TempData[key]?.ToString() ?? string.Empty;

    private IEnumerable<string> Names(string pattern = "*") =>
        Directory.GetFiles(_f.BackupsDir, pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    private static void ChangeLiveDatabase(string connectionString)
    {
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM Rows WHERE Id > 10; UPDATE Meta SET Tag = 'changed';";
        cmd.ExecuteNonQuery();
    }

    // ---- creating ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateBackup_WritesAZip_NoRawCopy_AndTheListShowsItWithItsSize()
    {
        var page = NewPage();

        var result = await page.OnPostCreateBackupAsync();

        result.Should().BeOfType<PageResult>();
        var name = Names("backup_*").Should().ContainSingle().Subject;
        name.Should().MatchRegex(@"^backup_\d{8}_\d{6}-\d{3}-[0-9a-f]{6}\.db\.zip$");
        Names("*.db").Should().BeEmpty("the uncompressed copy is deleted once the zip verified");
        BackupTestFolder.ReadTag(_f.ExtractOnlyEntry(_f.InBackups(name))).Should().Be("live");

        var listed = page.Backups.Should().ContainSingle().Subject;
        listed.FileName.Should().Be(name);
        listed.SizeBytes.Should().Be(new FileInfo(_f.InBackups(name)).Length).And.BeGreaterThan(0);
        page.ManualTotalBytes.Should().Be(listed.SizeBytes);
        Message(page, "SuccessMessage").Should().Contain(name);
        _audit.Verify(a => a.LogUserActionAsync(7, "BackupCreated", "Database", null, It.Is<string>(d => d.Contains(name)), null), Times.Once);
    }

    [Fact]
    public async Task CreateBackup_KeepsOnlyTheLastFiveManualBackups()
    {
        var now = DateTime.Now;
        for (var i = 1; i <= 7; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, $"backup_{now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-i));
        var page = NewPage();

        await page.OnPostCreateBackupAsync();

        var manual = Names("backup_*").ToList();
        manual.Should().HaveCount(5);
        manual.Should().Contain(n => n.StartsWith($"backup_{now:yyyyMMdd}_", StringComparison.Ordinal), "the one just created is among them");
        manual.Should().NotContain($"backup_{now.AddDays(-7):yyyyMMdd_HHmmss}.db.zip");
        manual.Should().NotContain($"backup_{now.AddDays(-6):yyyyMMdd_HHmmss}.db.zip");
        manual.Should().NotContain($"backup_{now.AddDays(-5):yyyyMMdd_HHmmss}.db.zip");
    }

    [Fact]
    public async Task CreateBackup_RetentionComesFromConfiguration()
    {
        var now = DateTime.Now;
        for (var i = 1; i <= 4; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, $"backup_{now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-i));

        await NewPage(new() { ["Backup:Retention:Manual"] = "2" }).OnPostCreateBackupAsync();

        Names("backup_*").Should().HaveCount(2);
    }

    // ---- restoring -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Restore_FromTheZipJustCreated_BringsBackTheOldData_AndKeepsAZippedPreRestoreCopy()
    {
        var page = NewPage();
        await page.OnPostCreateBackupAsync();
        var zip = Names("backup_*").Single();
        ChangeLiveDatabase(_f.ConnectionString);
        BackupTestFolder.RowCount(_f.DbPath).Should().Be(10);

        var result = await page.OnPostRestoreBackupAsync(zip);

        result.Should().BeOfType<PageResult>();
        BackupTestFolder.ReadTag(_f.DbPath).Should().Be("live");
        BackupTestFolder.RowCount(_f.DbPath).Should().Be(300);
        Message(page, "SuccessMessage").Should().Contain(zip);
        Message(page, "ErrorMessage").Should().BeEmpty();
        var preRestore = Names("pre_restore_*").Should().ContainSingle().Subject;
        preRestore.Should().EndWith(".db.zip");
        BackupTestFolder.ReadTag(_f.ExtractOnlyEntry(_f.InBackups(preRestore))).Should().Be("changed", "the pre-restore copy is the database as it was before the restore");
        _audit.Verify(a => a.LogUserActionAsync(7, "BackupRestored", "Database", null,
            It.Is<string>(d => d.Contains(zip)), It.Is<string?>(det => det != null && det.Contains(preRestore))), Times.Once);
        page.Backups.Select(b => b.FileName).Should().Contain(new[] { zip, preRestore });
    }

    [Fact]
    public async Task Restore_FromAPlainDbFile_StillWorks()
    {
        BackupTestFolder.CreateDatabase(_f.InBackups("backup_20260101_101010.db"), 77, "old-plain");

        await NewPage().OnPostRestoreBackupAsync("backup_20260101_101010.db");

        BackupTestFolder.ReadTag(_f.DbPath).Should().Be("old-plain");
        BackupTestFolder.RowCount(_f.DbPath).Should().Be(77);
    }

    [Fact]
    public async Task Restore_FromAnEncryptedBackup_StillWorks_WithTheConfiguredPassphrase()
    {
        var seed = _f.InBackups("seed.db");
        BackupTestFolder.CreateDatabase(seed, 66, "old-enc");
        BackupTestFolder.LegacyEncrypt(seed, _f.InBackups("app.db.backup-20260101-030000-scheduled.enc"), Pass);
        File.Delete(seed);

        await NewPage(new() { ["Backup:EncryptionPassphrase"] = Pass }).OnPostRestoreBackupAsync("app.db.backup-20260101-030000-scheduled.enc");

        BackupTestFolder.ReadTag(_f.DbPath).Should().Be("old-enc");
        BackupTestFolder.RowCount(_f.DbPath).Should().Be(66);
    }

    [Fact]
    public async Task Restore_OfAZipWithAPathEntry_IsRefused_AndTheLiveDatabaseIsByteIdentical()
    {
        var seed = _f.InBackups("seed.db");
        BackupTestFolder.CreateDatabase(seed, 5, "evil");
        BackupTestFolder.WriteZip(_f.InBackups("backup_20260101_101010.db.zip"), ("..\\..\\app.db", File.ReadAllBytes(seed)));
        File.Delete(seed);
        var liveSha = BackupTestFolder.Sha256Hex(_f.DbPath);
        var page = NewPage();

        var result = await page.OnPostRestoreBackupAsync("backup_20260101_101010.db.zip");

        result.Should().BeOfType<PageResult>();
        Message(page, "ErrorMessage").Should().NotBeEmpty();
        Message(page, "SuccessMessage").Should().BeEmpty();
        BackupTestFolder.Sha256Hex(_f.DbPath).Should().Be(liveSha);
        Names("pre_restore_*").Should().BeEmpty();
        _audit.Verify(a => a.LogUserActionAsync(It.IsAny<int>(), "BackupRestored", It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
    }

    [Theory]
    [InlineData("..\\app.db")]
    [InlineData("../app.db")]
    [InlineData("sub\\backup.zip")]
    [InlineData("sub/backup.zip")]
    [InlineData("")]
    [InlineData("backup_missing.db.zip")]
    public async Task Restore_WithATraversalOrUnknownName_IsRefused_AndNothingChanges(string name)
    {
        var liveSha = BackupTestFolder.Sha256Hex(_f.DbPath);
        var page = NewPage();

        await page.OnPostRestoreBackupAsync(name);

        Message(page, "ErrorMessage").Should().NotBeEmpty();
        BackupTestFolder.Sha256Hex(_f.DbPath).Should().Be(liveSha);
        Names().Should().BeEmpty();
    }

    // ---- listing, downloading, deleting --------------------------------------------------------------------------

    [Fact]
    public void List_SeparatesSystemBackupsFromTheOnesOnTheManualList_AndHidesScratchFiles()
    {
        var now = DateTime.Now;
        foreach (var name in new[]
        {
            "app.db.backup-20261215-030000-scheduled.zip",          // system
            "app.db.backup-20261214-030000-startup",                // system, legacy raw
            "app.db.backup-20261213-030000-scheduled.enc",          // system, legacy encrypted
            "app.db.pre-migration-20261212-030000",                 // system
            "app.db.unverified-20261211-030000-scheduled.zip",      // system (a nightly that failed its integrity check, PT-29 D15)
            "backup_20261215_101010.db.zip",                        // manual
            "backup_20261214_101010.db",                            // manual (legacy)
            "pre_restore_20261213_101010.db.zip",                   // manual list: safety copy
            "pre_purge_20261212_101010.db.zip",                     // manual list: safety copy
            "dropped_by_hand.db",                                   // unknown but a database: manual list as before
            "dropped_by_hand.zip",
            "notes.txt",                                            // not listed
            "restore_abcdef.restoretmp",                            // scratch: not listed
            "backup_20261215_101010.db.zip.tmp",                    // scratch: not listed
        })
            BackupTestFolder.TouchFile(_f.BackupsDir, name, now);
        var page = NewPage();

        page.OnGet();

        page.SystemBackups.Select(b => b.FileName).Should().BeEquivalentTo(
            "app.db.backup-20261215-030000-scheduled.zip", "app.db.backup-20261214-030000-startup",
            "app.db.backup-20261213-030000-scheduled.enc", "app.db.pre-migration-20261212-030000",
            "app.db.unverified-20261211-030000-scheduled.zip");
        page.SystemBackups.Should().OnlyContain(b => b.IsSystemBackup);
        page.Backups.Select(b => b.FileName).Should().BeEquivalentTo(
            "backup_20261215_101010.db.zip", "backup_20261214_101010.db", "pre_restore_20261213_101010.db.zip",
            "pre_purge_20261212_101010.db.zip", "dropped_by_hand.db", "dropped_by_hand.zip");
        page.ManualTotalBytes.Should().Be(6 * 64);
        page.SystemTotalBytes.Should().Be(5 * 64);
    }

    [Fact]
    public async Task Download_OfAZip_ReturnsThePhysicalFileUnderItsName_AndLogsIt()
    {
        var page = NewPage();
        await page.OnPostCreateBackupAsync();
        var zip = Names("backup_*").Single();

        var result = await page.OnGetDownloadBackupAsync(zip);

        var file = result.Should().BeOfType<PhysicalFileResult>().Subject;
        file.FileName.Should().Be(_f.InBackups(zip));
        file.FileDownloadName.Should().Be(zip);
        _audit.Verify(a => a.LogUserActionAsync(7, "BackupDownloaded", "Database", null, It.Is<string>(d => d.Contains(zip)), null), Times.Once);
    }

    // ---- PT-29 fix round 1 -----------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateBackup_PrunesOnlyManualBackups_NightlyAndOtherFilesAreLeftAlone()
    {
        var now = DateTime.Now;
        var nightlies = Enumerable.Range(1, 12).Select(i => $"app.db.backup-{now.Date.AddDays(-i).AddHours(3):yyyyMMdd-HHmmss}-scheduled.zip").ToList();
        foreach (var n in nightlies) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddDays(-1));
        for (var i = 1; i <= 7; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, $"backup_{now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-i));
        foreach (var n in new[] { "backup_old.db", "backup_notes.txt", "pre_purge_x.db" })
            BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddYears(-2));

        await NewPage().OnPostCreateBackupAsync();

        Names("backup_*").Where(n => n.EndsWith(".zip", StringComparison.Ordinal)).Should().HaveCount(5);
        nightlies.Should().OnlyContain(n => File.Exists(_f.InBackups(n)), "a manual backup never ages out a nightly one");
        new[] { "backup_old.db", "backup_notes.txt", "pre_purge_x.db" }.Should().OnlyContain(n => File.Exists(_f.InBackups(n)));
    }

    [Fact]
    public async Task Handlers_RefuseTheNameOfAnAlternateDataStream_AndTheStreamIsLeftAlone()
    {
        var host = BackupTestFolder.TouchFile(_f.BackupsDir, "backup_20261215_101010.db.zip", DateTime.Now);
        await File.WriteAllTextAsync(host + ":hidden", "payload");   // NTFS stream: Path.GetFullPath keeps the name inside the Backups folder
        var page = NewPage();
        const string name = "backup_20261215_101010.db.zip:hidden";

        var download = await page.OnGetDownloadBackupAsync(name);
        await page.OnPostDeleteBackupAsync(name);

        download.Should().NotBeOfType<PhysicalFileResult>("a stream of another file is not a backup the page may serve");
        (await File.ReadAllTextAsync(host + ":hidden")).Should().Be("payload", "and not one it may delete");
    }

    [Theory]
    [InlineData("C:backup_20261215_101010.db.zip")]
    [InlineData("x:y")]
    public async Task EveryHandler_RefusesAFileNameWithAColon_AndNothingChanges(string name)
    {
        BackupTestFolder.TouchFile(_f.BackupsDir, "backup_20261215_101010.db.zip", DateTime.Now);
        var liveSha = BackupTestFolder.Sha256Hex(_f.DbPath);
        var page = NewPage();

        await page.OnPostRestoreBackupAsync(name);
        var download = await page.OnGetDownloadBackupAsync(name);
        await page.OnPostDeleteBackupAsync(name);

        Message(page, "ErrorMessage").Should().NotBeEmpty();
        download.Should().NotBeOfType<PhysicalFileResult>();
        BackupTestFolder.Sha256Hex(_f.DbPath).Should().Be(liveSha);
        Names().Should().BeEquivalentTo(new[] { "backup_20261215_101010.db.zip" });
    }

    [Fact]
    public async Task Delete_OfAZip_RemovesIt()
    {
        var page = NewPage();
        await page.OnPostCreateBackupAsync();
        var zip = Names("backup_*").Single();

        await page.OnPostDeleteBackupAsync(zip);

        Names("backup_*").Should().BeEmpty();
        _audit.Verify(a => a.LogUserActionAsync(7, "BackupDeleted", "Database", null, It.Is<string>(d => d.Contains(zip)), null), Times.Once);
    }
}
