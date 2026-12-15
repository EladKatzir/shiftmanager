using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShiftManager.Services.Backup;
using System.Security.Cryptography;

namespace ShiftManager.Services;

/// <summary>
/// Background service that automatically backs up the SQLite database.
/// - Runs backup on startup
/// - Daily scheduled backups (configurable time)
/// - Zips every backup (PT-29, R171) and rotates them: 7 daily + 4 weekly + 3 monthly (Backup:Retention:*);
///   manual / pre-restore / pre-purge / pre-migration copies are capped by the same pass
/// - Logs every backup with file size and SHA256 checksum
/// Fixes: C-02 (no automated backup), E-07 (backup Owner-only dependency)
/// </summary>
public partial class DatabaseBackupService : BackgroundService
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<DatabaseBackupService> _logger;
    private readonly string _dbPath;
    private readonly string _backupDirectory;
    private readonly TimeOnly _scheduledTime;
    private readonly string? _encryptionPassphrase;
    private readonly ISystemAuditWriter? _audit;

    public DatabaseBackupService(
        IConfiguration configuration,
        ILogger<DatabaseBackupService> logger,
        ISystemAuditWriter? audit = null)
    {
        _configuration = configuration;
        _logger = logger;
        _audit = audit;

        // Get database path from connection string
        var connectionString = configuration.GetConnectionString("Default") ?? "Data Source=app.db";
        _dbPath = ExtractDbPath(connectionString);

        // Configurable backup directory, defaults to ./Backups
        _backupDirectory = configuration.GetValue<string>("Backup:Directory") ?? "Backups";

        // Configurable backup time, defaults to 03:00 local time
        var timeStr = configuration.GetValue<string>("Backup:ScheduledTime") ?? "03:00";
        _scheduledTime = TimeOnly.Parse(timeStr);

        // D-10: Optional encryption passphrase for backup files
        _encryptionPassphrase = configuration.GetValue<string>("Backup:EncryptionPassphrase");
    }

    /// <summary>Test seam (M-7): how a backup file is renamed to its unverified name.</summary>
    internal Action<string, string> MoveFile { get; init; } = (from, to) => File.Move(from, to);

    /// <summary>Test seam (M-7): the pause between two attempts to rename the backup to its unverified name.</summary>
    internal TimeSpan RenameRetryDelay { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Where the data purge wrote its pre-purge copies before PT-29 (<c>&lt;app folder&gt;\Backups</c>); settable for tests.</summary>
    internal string LegacyBackupDirectory { get; init; } = Path.Combine(Directory.GetCurrentDirectory(), "Backups");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogServiceStarted(_logger, _scheduledTime, BackupRetentionOptions.From(_configuration).Describe(), Path.GetFullPath(_backupDirectory));

        // PT-29 / D7: pre-purge copies written to the old folder before PT-29 are only reported (once), never deleted.
        BackupOrphans.ReportOldPrePurgeFolder(_logger, _backupDirectory, LegacyBackupDirectory);

        // Wait briefly for app to fully initialize
        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);

        // Backup on startup
        try
        {
            await PerformBackupAsync("startup", stoppingToken);
        }
        catch (Exception ex)
        {
            LogStartupBackupFailed(_logger, ex);
        }

        // Daily backup loop
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = DateTime.Now;
                var scheduledToday = new DateTime(now.Year, now.Month, now.Day,
                    _scheduledTime.Hour, _scheduledTime.Minute, 0);

                // If scheduled time already passed today, schedule for tomorrow
                if (scheduledToday <= now)
                {
                    scheduledToday = scheduledToday.AddDays(1);
                }

                var delay = scheduledToday - now;
                LogNextScheduledBackup(_logger, scheduledToday, delay.TotalHours);

                await Task.Delay(delay, stoppingToken);

                await PerformBackupAsync("scheduled", stoppingToken);

                // The audit-log retention that used to run here (E-02, a plain 365-day DELETE) is retired (PT-27, Q26 = A):
                // Services/Housekeeping/DataHousekeepingJob archives old months to a verified zip and only then deletes them.
            }
            catch (TaskCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                LogSchedulingLoopError(_logger, ex);
                // Wait 1 hour before retrying on error
                try { await Task.Delay(TimeSpan.FromHours(1), stoppingToken); }
                catch (TaskCanceledException) { break; }
            }
        }

        LogServiceStopped(_logger);
    }

    /// <summary>
    /// Performs a backup of the SQLite database file.
    /// Can be called externally for manual/on-demand backups.
    /// </summary>
    public async Task<string?> PerformBackupAsync(string reason, CancellationToken cancellationToken = default)
    {
        // F-05: Generate job-execution ID for log correlation
        var jobExecutionId = $"job-backup-{Guid.NewGuid():N}";
        using var logScope = _logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = jobExecutionId });

        if (!File.Exists(_dbPath))
        {
            LogDbFileNotFound(_logger, _dbPath);
            return null;
        }

        // Ensure backup directory exists
        Directory.CreateDirectory(_backupDirectory);

        // Sanitize reason to prevent path traversal — alphanumeric + hyphens only
        var safeReason = new string(reason.Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
        if (string.IsNullOrEmpty(safeReason)) safeReason = "manual";
        // PT-29: a name no file uses yet (time to the millisecond plus a random part): two backups of one second never collide.
        var backupPath = BackupFileNames.NewPath(_backupDirectory, BackupClass.Nightly, DateTime.Now, safeReason);
        var backupFileName = Path.GetFileName(backupPath);
        var backupComplete = false;   // once the file is complete a later failure (e.g. a cancelled zip) must not delete it

        try
        {
            LogBackupStarting(_logger, reason);

            // C-10: Use VACUUM INTO for atomic backup (SQLite 3.27.0+)
            // This creates a consistent, standalone backup without WAL/SHM files.
            // Falls back to File.Copy if VACUUM INTO is not available.
            var usedVacuumInto = false;
            var targetExistedBeforeVacuum = File.Exists(backupPath);
            try
            {
                var connectionString = _configuration.GetConnectionString("Default") ?? $"Data Source={_dbPath}";
                using var conn = new SqliteConnection(connectionString);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"VACUUM INTO @backupPath;";
                cmd.Parameters.AddWithValue("@backupPath", backupPath);
                await Task.Run(() => cmd.ExecuteNonQuery(), cancellationToken);
                usedVacuumInto = true;
                LogVacuumIntoCompleted(_logger);
            }
            catch (Exception ex)
            {
                LogVacuumIntoFailed(_logger, ex);
            }

            if (!usedVacuumInto)
            {
                // A VACUUM INTO that failed half way (a damaged database) leaves its half-written target behind, and the copy below
                // refuses to overwrite it, so the fallback could never run exactly when it is needed. Remove only a file this call
                // started (a name that already existed belongs to an earlier backup and is never touched).
                if (!targetExistedBeforeVacuum)
                {
                    try
                    {
                        if (File.Exists(backupPath))
                            File.Delete(backupPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // the copy below then fails as it always did, and the backup is reported as failed
                    }
                }

                // Fallback: Checkpoint WAL then copy files
                try
                {
                    var connectionString = _configuration.GetConnectionString("Default") ?? $"Data Source={_dbPath}";
                    using var conn = new SqliteConnection(connectionString);
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "PRAGMA wal_checkpoint(PASSIVE);";
                    cmd.ExecuteNonQuery();
                    LogWalCheckpointCompleted(_logger);
                }
                catch (Exception ex)
                {
                    LogWalCheckpointFailed(_logger, ex);
                }

                await Task.Run(() => File.Copy(_dbPath, backupPath, overwrite: false), cancellationToken);

                // Also copy WAL and SHM files if they exist (for complete backup)
                var walPath = _dbPath + "-wal";
                var shmPath = _dbPath + "-shm";

                if (File.Exists(walPath))
                {
                    await Task.Run(() => File.Copy(walPath, backupPath + "-wal", overwrite: false), cancellationToken);
                }

                if (File.Exists(shmPath))
                {
                    await Task.Run(() => File.Copy(shmPath, backupPath + "-shm", overwrite: false), cancellationToken);
                }

                // PT-29: the zipper keeps only the main file, so fold the copied WAL into it first and drop the side files.
                try
                {
                    BackupCopyCheckpoint.MakeStandalone(backupPath);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    BackupLog.FallbackCopyCheckpointFailed(_logger, ex, backupFileName);
                }
            }

            // F-03: Verify backup integrity by opening it with SQLite and running integrity_check
            var verified = false;
            try
            {
                // PT-29: never pooled. A pooled connection keeps the backup file open after this block, and the file can then
                // be neither zipped-and-deleted nor encrypted-and-deleted (a sharing violation on Windows).
                var verifyConnectionString = new SqliteConnectionStringBuilder
                {
                    DataSource = backupPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString();
                using var verifyConn = new SqliteConnection(verifyConnectionString);
                verifyConn.Open();
                using var verifyCmd = verifyConn.CreateCommand();
                verifyCmd.CommandText = "PRAGMA integrity_check;";
                var integrityResult = verifyCmd.ExecuteScalar()?.ToString();
                if (integrityResult != "ok")
                {
                    LogIntegrityCheckFailed(_logger, backupFileName, integrityResult);
                }
                else
                {
                    verified = true;
                    LogIntegrityCheckPassed(_logger, backupFileName);
                }
            }
            catch (Exception verifyEx)
            {
                LogIntegrityCheckError(_logger, verifyEx, backupFileName);
            }

            // PT-29 fix round 1, D15: a backup that did not pass its integrity check is kept for inspection under a name kind of its
            // own (app.db.unverified-...), so it can never win a daily / weekly / monthly slot of the verified nightly backups or
            // age a good backup of its day out; only the last few unverified backups are kept (its own counter). Renamed before
            // the encryption and the zip, so the zip and the .enc file carry the unverified name too.
            var pruneAfterwards = true;
            if (!verified)
            {
                try
                {
                    var unverifiedPath = BackupFileNames.NewPath(
                        _backupDirectory, BackupClass.Unverified, BackupFileNames.TimestampOf(backupFileName) ?? DateTime.Now, safeReason);
                    var nightlyPath = backupPath;
                    var nightlyName = backupFileName;
                    await MoveWithRetryAsync(nightlyPath, unverifiedPath, cancellationToken);
                    backupPath = unverifiedPath;   // from here on the file lives under its new name
                    backupFileName = Path.GetFileName(unverifiedPath);
                    BackupLog.BackupMarkedUnverified(_logger, nightlyName, backupFileName);
                    foreach (var side in new[] { "-wal", "-shm" })
                        if (File.Exists(nightlyPath + side))
                            File.Move(nightlyPath + side, unverifiedPath + side);
                }
                catch (Exception markEx) when (markEx is IOException or UnauthorizedAccessException)
                {
                    // The file keeps its nightly name (a rename that fails inside one folder is very rare); nothing is rotated on its account.
                    BackupLog.MarkUnverifiedFailed(_logger, markEx, backupFileName);
                    pruneAfterwards = false;
                }
            }

            // D-10: Encrypt backup if passphrase is configured
            var finalPath = backupPath;
            if (!string.IsNullOrEmpty(_encryptionPassphrase))
            {
                try
                {
                    var encryptedPath = backupPath + ".enc";
                    await BackupCrypto.EncryptFileAsync(backupPath, encryptedPath, _encryptionPassphrase, cancellationToken);
                    File.Delete(backupPath); // Remove plaintext
                    finalPath = encryptedPath;
                    backupFileName += ".enc";
                    LogBackupEncrypted(_logger, backupFileName);
                }
                catch (Exception encEx)
                {
                    LogBackupEncryptionFailed(_logger, encEx, backupPath);
                }
            }

            backupComplete = true;

            // PT-29 (R171): zip the finished (and, if configured, encrypted) file and delete the uncompressed copy once the
            // zip verified, then rotate the Backups folder (7 daily + 4 weekly + 3 monthly nightly backups, the last
            // 5 manual, 3 pre-restore, 3 pre-purge and 3 pre-migration copies; all from Backup:Retention:*).
            // BackupFinalizer never throws: if the zip fails the uncompressed backup stays and nothing is pruned.
            var retention = BackupRetentionOptions.From(_configuration);
            // A backup that did not pass its integrity check was renamed to the unverified kind above: it is zipped and kept for
            // inspection, rotates only the unverified files (never a verified nightly), and wins no slot (D15; I-2 before it). Only a
            // rename that failed leaves it under its nightly name, and then nothing is rotated on its account.
            var finalized = await BackupFinalizer.ZipAndPruneAsync(finalPath, retention, _logger, prune: pruneAfterwards, cancellationToken: cancellationToken);
            finalPath = finalized.FinalPath;
            backupFileName = Path.GetFileName(finalPath);
            await AuditRetentionSkippedAsync(verified, pruneAfterwards, finalized.Zipped, backupFileName, cancellationToken);
            if (finalized.Zipped)
            {
                // Backups from before PT-29 are still uncompressed: compress the ones the rotation kept.
                await BackupFinalizer.ZipLegacyFilesAsync(
                    Path.GetDirectoryName(Path.GetFullPath(finalPath))!, DateTime.Now, TimeSpan.FromMinutes(10), _logger, cancellationToken);
            }

            // Calculate checksum and file size
            var fileInfo = new FileInfo(finalPath);
            var checksum = await ComputeChecksumAsync(finalPath, cancellationToken);

            LogBackupCompleted(_logger, backupFileName, fileInfo.Length / 1024.0, checksum, reason);

            return finalPath;
        }
        catch (Exception ex)
        {
            LogBackupFailed(_logger, ex, backupPath);

            // Clean up partial backup
            try { if (!backupComplete && File.Exists(backupPath)) File.Delete(backupPath); }
            catch (Exception cleanupEx)
            {
                LogPartialBackupCleanupFailed(_logger, cleanupEx, backupPath);
            }

            throw;
        }
    }

    /// <summary>
    /// PT-29 (R171): when the newest nightly backup cannot be trusted to rotate the folder on its account (it failed its integrity
    /// check, or could not be zipped), retention skips the verified backups; that is audited, through the system writer because a
    /// background job has no user and no desk of its own. A failing audit store never costs the backup.
    /// </summary>
    private async Task AuditRetentionSkippedAsync(bool verified, bool markedUnverified, bool zipped, string fileName, CancellationToken cancellationToken)
    {
        if (_audit is null)
            return;

        var reasons = new List<string>();
        if (!verified)
            reasons.Add(markedUnverified
                ? "the backup failed its integrity check (kept as an unverified backup; verified backups are not rotated)"
                : "the backup failed its integrity check and could not be renamed to the unverified kind (nothing is rotated)");
        if (!zipped)
            reasons.Add("the backup could not be zipped (the uncompressed copy is kept; nothing is rotated)");
        if (reasons.Count == 0)
            return;

        try
        {
            await _audit.WriteAsync(
                new AuditEntry("BackupRetentionSkipped", "Backup", null, "Backup retention skipped: " + string.Join("; ", reasons), fileName),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            BackupLog.RetentionSkippedAuditFailed(_logger, ex, fileName);
        }
    }

    private const int RenameAttempts = 5;

    /// <summary>Renames a finished backup; a few attempts, because a sharing violation (an antivirus scanner that has just opened the
    /// new file) is transient. The last failure is thrown.</summary>
    private async Task MoveWithRetryAsync(string from, string to, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                MoveFile(from, to);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < RenameAttempts)
            {
                if (RenameRetryDelay > TimeSpan.Zero)
                    await Task.Delay(RenameRetryDelay, cancellationToken);
            }
        }
    }

    private static async Task<string> ComputeChecksumAsync(string filePath, CancellationToken cancellationToken)
    {
        using var sha256 = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        var hash = await sha256.ComputeHashAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    // FX-FINAL (final server review M-13, DEF-DBPATH): StartupMigrator.GetDatabaseFilePath also reads the database file from a
    // connection string, with different semantics (the resolved full path, null for an in-memory database). Not merged; a change
    // to how a connection string is read belongs in both.
    internal static string ExtractDbPath(string connectionString)
    {
        // Use SqliteConnectionStringBuilder for robust parsing (handles Busy Timeout and other parameters)
        try
        {
            var builder = new SqliteConnectionStringBuilder(connectionString);
            return string.IsNullOrEmpty(builder.DataSource) ? "app.db" : builder.DataSource;
        }
        catch
        {
            return "app.db";
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        LogServiceStopping(_logger);
        await base.StopAsync(cancellationToken);
    }
}
