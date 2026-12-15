using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using System.Security.Claims;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// C22 (ruling R108): the pre-purge backup must succeed while the application itself has the database open
/// read-write, and must contain everything committed - including what only lives in the -wal file of a WAL-mode
/// database. Before the fix the backup was a <c>FileStream</c> copy of the main database file opened with
/// <c>FileShare.Read</c>: that throws an IOException (sharing violation) whenever another connection has the file open
/// for writing, so every purge on a running instance aborted, and even where it did not, a copy of the main file alone
/// misses committed pages that have not been checkpointed out of the -wal yet.
///
/// All tests run against real SQLite FILE databases under %TEMP%\c22 (not :memory:), with the "application" side held
/// open by separate, non-pooled connections so a test never leaves a file handle behind.
///
/// Tests are split in two groups. The "pin" tests (naming, return value, every failure shape that aborts the purge
/// today) pass before and after the fix: they guard that the fix changes only how the copy is taken. The remaining
/// tests are the C22 reproductions.
/// </summary>
public sealed class PurgeServicePrePurgeBackupTests : IDisposable
{
    private const int CompanyId = 1;
    private const int CurrentUserId = 100;
    private const string CreateRows = "CREATE TABLE Rows(Id INTEGER PRIMARY KEY, Payload TEXT NOT NULL);";
    private const string CountRows = "SELECT COUNT(*) FROM Rows";
    private const string AbortMessage = "Failed to create pre-purge backup. Purge aborted.";

    private readonly string _dir;
    private readonly string _dbPath;
    private readonly string _backupsDir;
    private readonly List<IDisposable> _disposables = new();
    private readonly Mock<ILogger<PurgeService>> _logger = new();
    private readonly Mock<IAuditLogService> _audit = new();
    private readonly Mock<IArchiveService> _archive = new();
    private readonly Mock<ICompanyCacheService> _companyCache = new();

    public PurgeServicePrePurgeBackupTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "c22", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "app.db");
        _backupsDir = Path.Combine(_dir, "Backups");
    }

    public void Dispose()
    {
        // Reverse order: transactions and contexts before the connections they ride on.
        for (var i = _disposables.Count - 1; i >= 0; i--)
            _disposables[i].Dispose();

        // Deliberately not best-effort: a failure here means a test (or the service) left a connection open.
        Directory.Delete(_dir, recursive: true);
    }

    // ------------------------------------------------------------------------------------------------------------
    // C22 reproductions: the app has the database open
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Backup_WalDatabaseWithUncheckpointedCommittedWrites_ContainsTheLatestCommittedRows()
    {
        var writer = OpenWriter("WAL");
        Exec(writer, CreateRows);
        InsertRows(writer, 1, 100);
        Exec(writer, "PRAGMA wal_checkpoint(TRUNCATE);");   // rows 1..100 are now in the main file
        InsertRows(writer, 101, 200);                        // committed, but only in the -wal file

        // Control: what a plain copy of the main file captures. If this ever stops being 100 the test no longer
        // proves anything about the -wal file.
        var naiveCopy = Path.Combine(_dir, "naive_copy.db");
        CopyWhileOpen(_dbPath, naiveCopy);
        ScalarLong(naiveCopy, CountRows).Should().Be(100, "a copy of the main file alone misses the -wal contents");
        new FileInfo(_dbPath + "-wal").Length.Should().BeGreaterThan(0, "the last 100 rows must still be in the -wal");

        var backupPath = await NewService(ServiceConnectionString()).CreatePrePurgeBackupAsync(_backupsDir);

        ScalarLong(backupPath, CountRows).Should().Be(200, "the backup includes rows that only lived in the -wal file");
        ScalarLong(backupPath, "SELECT MAX(Id) FROM Rows").Should().Be(200);
        ScalarText(backupPath, "PRAGMA integrity_check").Should().Be("ok");
    }

    [Theory]
    [InlineData("WAL")]
    [InlineData("DELETE")]
    public async Task Backup_WhileAnotherConnectionHoldsAnOpenWriteTransaction_Succeeds_AndHoldsOnlyCommittedRows(string journalMode)
    {
        var writer = OpenWriter(journalMode);
        Exec(writer, CreateRows);
        InsertRows(writer, 1, 50);
        Exec(writer, "BEGIN IMMEDIATE;");
        Exec(writer, "INSERT INTO Rows(Id, Payload) VALUES (51, 'uncommitted'), (52, 'uncommitted');");

        var backupPath = await NewService(ServiceConnectionString()).CreatePrePurgeBackupAsync(_backupsDir);

        ScalarLong(backupPath, CountRows).Should().Be(50, "only committed rows belong in the backup");
        ScalarLong(backupPath, "SELECT COUNT(*) FROM Rows WHERE Payload = 'uncommitted'").Should().Be(0);

        // The app's own transaction is undisturbed by the backup and still commits.
        Exec(writer, "COMMIT;");
        ScalarLong(_dbPath, CountRows).Should().Be(52);
    }

    [Fact]
    public async Task Backup_WhileTheAppDbContextHasAnUncommittedTransaction_HoldsOnlyCommittedRows()
    {
        var ctx = NewFileContext();
        await ctx.Database.EnsureCreatedAsync();
        await ctx.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        ctx.Companies.Add(new Company { Name = "CommittedCo", DisplayName = "Committed", MoleculeId = 1 });
        await ctx.SaveChangesAsync();

        var tx = await ctx.Database.BeginTransactionAsync();
        _disposables.Add(tx);
        ctx.Companies.Add(new Company { Name = "InFlightCo", DisplayName = "In flight", MoleculeId = 1 });
        await ctx.SaveChangesAsync();   // written inside the open transaction, not committed

        var backupPath = await NewService(ServiceConnectionString()).CreatePrePurgeBackupAsync(_backupsDir);

        ScalarLong(backupPath, "SELECT COUNT(*) FROM Companies WHERE Name = 'CommittedCo'").Should().Be(1);
        ScalarLong(backupPath, "SELECT COUNT(*) FROM Companies WHERE Name = 'InFlightCo'").Should().Be(0);
        ScalarText(backupPath, "PRAGMA integrity_check").Should().Be("ok");
    }

    [Theory]
    [InlineData("Data Source={0}")]
    [InlineData("DataSource={0};Default Timeout=5")]
    [InlineData("data source={0};Foreign Keys=False;Cache=Private")]
    public async Task Backup_ReadsTheDatabasePathWithTheSqliteConnectionStringBuilder(string template)
    {
        var writer = OpenWriter("WAL");
        Exec(writer, CreateRows);
        InsertRows(writer, 1, 10);

        var connectionString = string.Format(CultureInfo.InvariantCulture, template, _dbPath);
        var backupPath = await NewService(connectionString).CreatePrePurgeBackupAsync(_backupsDir);

        ScalarLong(backupPath, CountRows).Should().Be(10);
    }

    [Fact]
    public async Task PurgeDataAsync_WhileTheAppHoldsTheDatabaseOpen_TakesTheBackupAndSucceeds()
    {
        // End to end through the public entry point, which is what the Data Lifecycle page calls. The default backup
        // folder is <current directory>\Backups, so the one file this test creates is removed again afterwards.
        var ctx = NewFileContext();
        await ctx.Database.EnsureCreatedAsync();
        await ctx.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        await ctx.Database.OpenConnectionAsync();   // the running app: read-write connection, kept open
        _disposables.Add(new CallbackDisposable(() => ctx.Database.CloseConnection()));

        var company = new Company { Id = CompanyId, Name = "TestCo", DisplayName = "Test Company", MoleculeId = 1 };
        _archive.Setup(a => a.ValidateFreshArchiveAsync(It.IsAny<DateOnly>(), It.IsAny<ArchiveDataTypes>())).ReturnsAsync(true);
        _companyCache.Setup(c => c.GetCompanyAsync(CompanyId)).ReturnsAsync(company);
        var service = NewService(ServiceConnectionString(), ctx);

        var backupsFolder = Path.Combine(Directory.GetCurrentDirectory(), "Backups");
        var folderExistedBefore = Directory.Exists(backupsFolder);
        PurgeResult? result = null;
        try
        {
            result = await service.PurgeDataAsync(new PurgeRequest
            {
                CutoffDate = new DateOnly(2025, 1, 1),
                Types = ArchiveDataTypes.Chores,
                ArchiveConfirmed = true,
                TypedConfirmation = "DELETE TESTCO BEFORE 2025-01-01"
            });

            result.Error.Should().BeNull();
            result.Success.Should().BeTrue();
            result.BackupPath.Should().NotBeNullOrEmpty();
            File.Exists(result.BackupPath).Should().BeTrue();
            Path.GetDirectoryName(result.BackupPath).Should().Be(backupsFolder);
            Path.GetFileName(result.BackupPath).Should().MatchRegex(@"^pre_purge_\d{8}_\d{6}\.db\.zip$");
            ScalarText(result.BackupPath, "PRAGMA integrity_check").Should().Be("ok");
        }
        finally
        {
            if (!string.IsNullOrEmpty(result?.BackupPath) && File.Exists(result.BackupPath))
                File.Delete(result.BackupPath);
            if (!folderExistedBefore && Directory.Exists(backupsFolder) && !Directory.EnumerateFileSystemEntries(backupsFolder).Any())
                Directory.Delete(backupsFolder);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Pins: file name, folder and return value are unchanged
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Backup_ReturnsPathInTheBackupsFolder_NamedPrePurgeTimestamp_AndCreatesTheFolder()
    {
        SeedPlainDatabase();
        Directory.Exists(_backupsDir).Should().BeFalse();

        var before = DateTime.Now;
        var backupPath = await NewService(ServiceConnectionString()).CreatePrePurgeBackupAsync(_backupsDir);
        var after = DateTime.Now;

        Path.GetDirectoryName(backupPath).Should().Be(_backupsDir);
        var fileName = Path.GetFileName(backupPath);
        fileName.Should().MatchRegex(@"^pre_purge_\d{8}_\d{6}\.db\.zip$");
        var stamp = DateTime.ParseExact(
            fileName["pre_purge_".Length..^".db.zip".Length], "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        stamp.Should().BeOnOrAfter(before.AddSeconds(-1)).And.BeOnOrBefore(after);
        File.Exists(backupPath).Should().BeTrue();
        ScalarLong(backupPath, CountRows).Should().Be(3);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Failure path: everything that aborts the purge today still aborts it, wrapped the same way
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Backup_DatabaseFileMissing_ThrowsWrappedFileNotFound_AndCreatesNothing()
    {
        var missing = Path.Combine(_dir, "missing.db");

        var act = () => NewService("Data Source=" + missing).CreatePrePurgeBackupAsync(_backupsDir);

        var thrown = (await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(AbortMessage)).Which;
        thrown.InnerException.Should().BeOfType<FileNotFoundException>();
        Directory.Exists(_backupsDir).Should().BeFalse("the database check comes before the backups folder is touched");
        VerifyErrorLoggedWith(thrown.InnerException!);
    }

    [Fact]
    public async Task Backup_NoDefaultConnectionString_ThrowsWrappedFileNotFound()
    {
        var act = () => NewService(defaultConnectionString: null).CreatePrePurgeBackupAsync(_backupsDir);

        var thrown = (await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(AbortMessage)).Which;
        thrown.InnerException.Should().BeOfType<FileNotFoundException>();
        Directory.Exists(_backupsDir).Should().BeFalse();
    }

    [Fact]
    public async Task Backup_BackupsFolderPathIsAnExistingFile_ThrowsWrappedIOException()
    {
        SeedPlainDatabase();
        File.WriteAllText(_backupsDir, "not a folder");

        var act = () => NewService(ServiceConnectionString()).CreatePrePurgeBackupAsync(_backupsDir);

        var thrown = (await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(AbortMessage)).Which;
        thrown.InnerException.Should().BeAssignableTo<IOException>();
    }

    [Fact]
    public async Task Backup_ExistingBackupFileWithTheSameName_IsNeverOverwritten_AndAbortsThePurge()
    {
        SeedPlainDatabase();
        Directory.CreateDirectory(_backupsDir);
        // The name is second-resolution, so occupy the current second and the few after it: whichever the service
        // picks is taken.
        var now = DateTime.Now;
        var decoys = Enumerable.Range(-1, 5)
            .Select(offset => Path.Combine(_backupsDir, $"pre_purge_{now.AddSeconds(offset):yyyyMMdd_HHmmss}.db"))
            .ToList();
        foreach (var decoy in decoys)
            File.WriteAllText(decoy, "precious earlier backup");

        var act = () => NewService(ServiceConnectionString()).CreatePrePurgeBackupAsync(_backupsDir);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(AbortMessage);
        foreach (var decoy in decoys)
            File.ReadAllText(decoy).Should().Be("precious earlier backup");
        Directory.GetFiles(_backupsDir).Should().HaveCount(decoys.Count, "a refused backup leaves nothing behind");
    }

    [Fact]
    public async Task Backup_SourceIsNotASqliteDatabase_AbortsInsteadOfProducingAnUnusableCopy()
    {
        // A file copy would "succeed" and hand the operator a useless pre-purge backup; the online backup reads the
        // database through SQLite and refuses.
        File.WriteAllText(_dbPath, "this is not a sqlite database, it is just a text file long enough to look plausible");

        var act = () => NewService(ServiceConnectionString()).CreatePrePurgeBackupAsync(_backupsDir);

        var thrown = (await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(AbortMessage)).Which;
        thrown.InnerException.Should().BeOfType<SqliteException>();
        if (Directory.Exists(_backupsDir))
            Directory.GetFiles(_backupsDir).Should().BeEmpty("no unusable pre_purge file may be left looking like a backup");
    }

    [Fact]
    public async Task PurgeDataAsync_WhenTheBackupFails_AbortsBeforeDeletingAnything()
    {
        _archive.Setup(a => a.ValidateFreshArchiveAsync(It.IsAny<DateOnly>(), It.IsAny<ArchiveDataTypes>())).ReturnsAsync(true);
        _companyCache.Setup(c => c.GetCompanyAsync(CompanyId))
            .ReturnsAsync(new Company { Id = CompanyId, Name = "TestCo", DisplayName = "Test Company", MoleculeId = 1 });
        var service = NewService("Data Source=" + Path.Combine(_dir, "missing.db"));

        var result = await service.PurgeDataAsync(new PurgeRequest
        {
            CutoffDate = new DateOnly(2025, 1, 1),
            Types = ArchiveDataTypes.Shifts,
            ArchiveConfirmed = true,
            TypedConfirmation = "DELETE TESTCO BEFORE 2025-01-01"
        });

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Purge error: " + AbortMessage);
        result.BackupPath.Should().BeEmpty();
        result.DeletedCounts.Should().BeEmpty();
        result.DbSizeBeforeBytes.Should().Be(0);
        _audit.VerifyNoOtherCalls();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>The configured "Default" connection string exactly as appsettings.json has it: just the path.</summary>
    private string ServiceConnectionString() => "Data Source=" + _dbPath;

    /// <summary>For the test's own connections: non-pooled, so disposing really closes the file and the temp folder can be deleted.</summary>
    private string ConnectionString() =>
        new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = false, ForeignKeys = false }.ToString();

    private AppDbContext NewFileContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(ConnectionString()).Options;
        var ctx = new AppDbContext(options);
        _disposables.Add(ctx);
        return ctx;
    }

    /// <summary>A connection standing in for the running application: read-write, kept open for the whole test.</summary>
    private SqliteConnection OpenWriter(string journalMode)
    {
        var conn = new SqliteConnection(ConnectionString());
        conn.Open();
        _disposables.Add(conn);
        Exec(conn, $"PRAGMA journal_mode={journalMode};");
        if (journalMode == "WAL")
            Exec(conn, "PRAGMA wal_autocheckpoint=0;");   // never checkpoint on its own: committed rows stay in the -wal
        return conn;
    }

    private void SeedPlainDatabase()
    {
        using var conn = new SqliteConnection(ConnectionString());
        conn.Open();
        Exec(conn, CreateRows);
        InsertRows(conn, 1, 3);
    }

    private PurgeService NewService(string? defaultConnectionString, AppDbContext? db = null)
    {
        var settings = new Dictionary<string, string?>();
        if (defaultConnectionString != null)
            settings["ConnectionStrings:Default"] = defaultConnectionString;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        if (db == null)
        {
            // Never opened: the backup path does not touch the app context.
            db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options);
            _disposables.Add(db);
        }

        var tenantResolver = new Mock<ITenantResolver>();
        tenantResolver.Setup(t => t.GetCurrentTenantId()).Returns(CompanyId);

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, CurrentUserId.ToString(CultureInfo.InvariantCulture)),
                new Claim("CompanyId", CompanyId.ToString(CultureInfo.InvariantCulture))
            }, "TestAuth"))
        };
        var accessor = new Mock<IHttpContextAccessor>();
        accessor.Setup(a => a.HttpContext).Returns(httpContext);

        return new PurgeService(
            db,
            tenantResolver.Object,
            _archive.Object,
            _audit.Object,
            _logger.Object,
            configuration,
            accessor.Object,
            _companyCache.Object);
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>One committed transaction inserting rows <paramref name="from"/>..<paramref name="to"/>.</summary>
    private static void InsertRows(SqliteConnection conn, int from, int to)
    {
        Exec(conn, "BEGIN;");
        for (var id = from; id <= to; id++)
            Exec(conn, $"INSERT INTO Rows(Id, Payload) VALUES ({id}, '{new string('x', 200)}');");
        Exec(conn, "COMMIT;");
    }

    /// <summary>Reads a standalone database file through its own short-lived, non-pooled connection.</summary>
    private static T Scalar<T>(string path, string sql)
    {
        // PT-29: the pre-purge copy is a zip holding the database; read the database out of it.
        string? scratch = null;
        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            scratch = Path.Combine(Path.GetTempPath(), "pts9", Guid.NewGuid().ToString("N") + ".db");
            Directory.CreateDirectory(Path.GetDirectoryName(scratch)!);
            using (var zip = System.IO.Compression.ZipFile.OpenRead(path))
                System.IO.Compression.ZipFileExtensions.ExtractToFile(zip.Entries.Single(), scratch);
            path = scratch;
        }

        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
            using var conn = new SqliteConnection(cs);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            return (T)Convert.ChangeType(cmd.ExecuteScalar()!, typeof(T), CultureInfo.InvariantCulture);
        }
        finally
        {
            if (scratch != null) File.Delete(scratch);
        }
    }

    private static long ScalarLong(string path, string sql) => Scalar<long>(path, sql);

    private static string ScalarText(string path, string sql) => Scalar<string>(path, sql);

    /// <summary>Copies a file another connection has open for writing - what a naive file-level backup sees.</summary>
    private static void CopyWhileOpen(string from, string to)
    {
        using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var destination = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        source.CopyTo(destination);
    }

    private void VerifyErrorLoggedWith(Exception exception) =>
        _logger.Verify(l => l.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                exception,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);

    private sealed class CallbackDisposable : IDisposable
    {
        private readonly Action _action;
        public CallbackDisposable(Action action) => _action = action;
        public void Dispose() => _action();
    }
}
