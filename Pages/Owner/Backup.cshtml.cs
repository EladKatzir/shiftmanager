using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Localization;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Backup;
using System.IO.Compression;
using System.Security.Claims;

namespace ShiftManager.Pages.Owner;

/// <summary>
/// Backup and Restore - Manage database backups.
/// </summary>
[Authorize(Policy = "Grant:AdminAccess")]
public class BackupModel : PageModel
{
    private readonly IAuditLogService _auditLogService;
    private readonly ILogger<BackupModel> _logger;
    private readonly string _dbPath;
    private readonly string _backupsFolder;
    private readonly string _connectionString;
    private readonly IDeploymentExportService _exportService;
    private readonly BackupRetentionOptions _retention;
    private readonly string? _encryptionPassphrase;
    private readonly IStringLocalizer<SharedResources> _localizer;

    public BackupModel(
        IConfiguration configuration,
        IAuditLogService auditLogService,
        ILogger<BackupModel> logger,
        IDeploymentExportService exportService,
        IStringLocalizer<SharedResources> localizer)
    {
        _localizer = localizer;
        _auditLogService = auditLogService;
        _logger = logger;
        _exportService = exportService;

        // Existing connection string and path setup — DO NOT REMOVE
        _connectionString = configuration.GetConnectionString("Default") ?? "Data Source=app.db";
        _dbPath = DatabaseBackupService.ExtractDbPath(_connectionString);
        _backupsFolder = configuration.GetValue<string>("Backup:Directory") ?? "Backups";

        // PT-29 (R171): retention counts and the nightly encryption passphrase (an encrypted backup needs it to be restored).
        _retention = BackupRetentionOptions.From(configuration);
        _encryptionPassphrase = configuration.GetValue<string>("Backup:EncryptionPassphrase");
        ScheduledTime = configuration.GetValue<string>("Backup:ScheduledTime") ?? "03:00";
    }

    public List<BackupFileInfo> Backups { get; set; } = new();
    public List<BackupFileInfo> SystemBackups { get; set; } = new();
    public long ManualTotalBytes { get; set; }
    public long SystemTotalBytes { get; set; }

    /// <summary>What the page tells the Owner about rotation: the configured counts (PT-29).</summary>
    public BackupRetentionOptions Retention => _retention.Normalised();

    /// <summary>The nightly backup time as configured, for the help text.</summary>
    public string ScheduledTime { get; }
    // Success / Error properties removed — feedback now flows through TempData → _Layout FeedbackModal bridge.
    public ExportManifest? LastExportInfo { get; set; }
    public bool ShowRestoreBanner { get; set; }

    public class BackupFileInfo
    {
        public string FileName { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public DateTime CreatedDate { get; set; }
        public bool IsSystemBackup { get; set; }
        public string SizeFormatted => FormatBytes(SizeBytes);

        public static string FormatBytes(long bytes)
        {
            string[] sizes = { "B", "KB", "MB", "GB" };
            double len = bytes;
            int order = 0;
            while (len >= 1024 && order < sizes.Length - 1)
            {
                order++;
                len = len / 1024;
            }
            return $"{len:0.##} {sizes[order]}";
        }
    }

    public void OnGet()
    {
        LoadBackups();
        LastExportInfo = _exportService.GetLastExportInfo();
        if (DeploymentExportService.RestoreJustCompleted)
        {
            ShowRestoreBanner = true;
            DeploymentExportService.RestoreJustCompleted = false;
        }
    }

    public async Task<IActionResult> OnPostCreateBackupAsync()
    {
        try
        {
            var currentUserId = GetCurrentUserId();
            var backupsFolder = _backupsFolder;
            Directory.CreateDirectory(backupsFolder);

            // PT-29: a name no file uses yet (time to the millisecond plus a random part): two clicks in one second never collide.
            var backupFilePath = BackupFileNames.NewPath(backupsFolder, BackupClass.Manual, DateTime.Now);
            var backupFileName = Path.GetFileName(backupFilePath);

            var dbPath = _dbPath;

            if (!System.IO.File.Exists(dbPath))
            {
                TempData["ErrorMessage"] = _localizer["Backup_Msg_DbNotFound"].Value; TempData["ErrorId"] = HttpContext.TraceIdentifier;
                LoadBackups();
                return Page();
            }

            // Use VACUUM INTO for a consistent backup (includes WAL data, no separate WAL/SHM files)
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "VACUUM INTO @backupPath;";
            cmd.Parameters.AddWithValue("@backupPath", Path.GetFullPath(backupFilePath));
            await Task.Run(() => cmd.ExecuteNonQuery());

            // PT-29 (R171): zip the copy (the uncompressed file is deleted once the zip verified) and keep the last five
            // manual backups. Never throws: if the zip fails the uncompressed backup stays and is what gets listed.
            var finalized = await BackupFinalizer.ZipAndPruneAsync(backupFilePath, _retention, _logger);
            backupFileName = Path.GetFileName(finalized.FinalPath);

            // Log the backup
            await _auditLogService.LogUserActionAsync(
                currentUserId,
                "BackupCreated",
                "Database",
                null,
                $"Database backup created: {backupFileName}",
                null);

            TempData["SuccessMessage"] = _localizer["Backup_Msg_Created", backupFileName].Value;
            _logger.LogInformation("Database backup created: {FileName}", backupFileName);

            LoadBackups();
            return Page();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error creating database backup");
            TempData["ErrorMessage"] = _localizer["Error_GenericDesc"].Value; TempData["ErrorId"] = HttpContext.TraceIdentifier;
            LoadBackups();
            return Page();
        }
    }

    public async Task<IActionResult> OnPostPrepareForUpdateAsync()
    {
        try
        {
            var currentUserId = GetCurrentUserId();
            var userEmail = User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value ?? "unknown";

            var result = await _exportService.ExportAsync(currentUserId, userEmail);

            if (result.Success)
            {
                TempData["SuccessMessage"] = _localizer["Backup_Msg_ExportOk", result.Manifest!.Database.SizeBytes / 1024, result.Manifest.AvatarCount,
                    result.Manifest.FeedbackImageCount, result.Manifest.DataProtectionKeyCount, DeploymentExportService.ExportPath].Value;
            }
            else
            {
                // The service's own reason is an English technical text: it goes to the log, the Owner gets the localized sentence and the error id.
                _logger.LogWarning("Deployment export failed: {Reason}", result.ErrorMessage);
                TempData["ErrorMessage"] = _localizer["Backup_Msg_ExportFailed"].Value;
                TempData["ErrorId"] = HttpContext.TraceIdentifier;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error creating deployment export");
            TempData["ErrorMessage"] = _localizer["Backup_Msg_ExportUnexpected"].Value; TempData["ErrorId"] = HttpContext.TraceIdentifier;
        }

        LoadBackups();
        LastExportInfo = _exportService.GetLastExportInfo();
        return Page();
    }

    public async Task<IActionResult> OnPostRestoreBackupAsync(string backupFileName)
    {
        try
        {
            var currentUserId = GetCurrentUserId();

            if (string.IsNullOrWhiteSpace(backupFileName))
            {
                TempData["ErrorMessage"] = _localizer["Backup_Msg_SpecifyFile"].Value; TempData["ErrorId"] = HttpContext.TraceIdentifier;
                LoadBackups();
                return Page();
            }

            var backupFilePath = GetValidatedBackupPath(backupFileName);
            if (backupFilePath == null || !System.IO.File.Exists(backupFilePath))
            {
                TempData["ErrorMessage"] = _localizer["Backup_Msg_FileNotFound"].Value; TempData["ErrorId"] = HttpContext.TraceIdentifier;
                LoadBackups();
                return Page();
            }

            // PT-29: a zip, an encrypted file or a plain database all restore; a backup that cannot be used (zip-slip entry,
            // wrong passphrase, not a database, failed integrity check) is refused before anything is touched.
            DatabaseRestoreResult restored;
            try
            {
                restored = await DatabaseRestorer.RestoreAsync(
                    _dbPath, _connectionString, backupFilePath, _backupsFolder, _encryptionPassphrase, _retention, _logger);
            }
            catch (BackupRestoreException brex)
            {
                _logger.LogWarning(brex, "Restore refused for {FileName}: {Reason}", backupFileName, brex.Reason);
                // The exception's own text is English and technical (it is in the log above); the Owner gets the reason in the UI language.
                var why = brex.Reason switch
                {
                    BackupRestoreFailure.NotASqliteDatabase => _localizer["Backup_Msg_Refused_NotASqliteDatabase"].Value,
                    BackupRestoreFailure.UnsafeZipEntry => _localizer["Backup_Msg_Refused_UnsafeZipEntry"].Value,
                    BackupRestoreFailure.PassphraseMissing => _localizer["Backup_Msg_Refused_PassphraseMissing"].Value,
                    BackupRestoreFailure.WrongPassphrase => _localizer["Backup_Msg_Refused_WrongPassphrase"].Value,
                    BackupRestoreFailure.IntegrityCheckFailed => _localizer["Backup_Msg_Refused_IntegrityCheckFailed"].Value,
                    _ => _localizer["Backup_Msg_Refused_UnexpectedZipContent"].Value,
                };
                TempData["ErrorMessage"] = _localizer["Backup_Msg_RestoreRefused", why].Value; TempData["ErrorId"] = HttpContext.TraceIdentifier;
                LoadBackups();
                return Page();
            }

            // Log the restore
            await _auditLogService.LogUserActionAsync(
                currentUserId,
                "BackupRestored",
                "Database",
                null,
                $"Database restored from backup: {backupFileName}",
                $"Pre-restore backup saved as: {Path.GetFileName(restored.PreRestoreBackupPath)}");

            TempData["SuccessMessage"] = _localizer["Backup_Msg_Restored", backupFileName].Value;
            _logger.LogWarning("Database restored from backup: {FileName}. Application restart required.", backupFileName);

            LoadBackups();
            return Page();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error restoring database backup");
            TempData["ErrorMessage"] = _localizer["Error_GenericDesc"].Value; TempData["ErrorId"] = HttpContext.TraceIdentifier;
            LoadBackups();
            return Page();
        }
    }

    public async Task<IActionResult> OnPostDeleteBackupAsync(string backupFileName)
    {
        try
        {
            var currentUserId = GetCurrentUserId();

            if (string.IsNullOrWhiteSpace(backupFileName))
            {
                TempData["ErrorMessage"] = _localizer["Backup_Msg_SpecifyFile"].Value; TempData["ErrorId"] = HttpContext.TraceIdentifier;
                LoadBackups();
                return Page();
            }

            var backupFilePath = GetValidatedBackupPath(backupFileName);
            if (backupFilePath == null || !System.IO.File.Exists(backupFilePath))
            {
                TempData["ErrorMessage"] = _localizer["Backup_Msg_FileNotFound"].Value; TempData["ErrorId"] = HttpContext.TraceIdentifier;
                LoadBackups();
                return Page();
            }

            System.IO.File.Delete(backupFilePath);

            // Log the deletion
            await _auditLogService.LogUserActionAsync(
                currentUserId,
                "BackupDeleted",
                "Database",
                null,
                $"Backup deleted: {backupFileName}",
                null);

            TempData["SuccessMessage"] = _localizer["Backup_Msg_Deleted", backupFileName].Value;
            _logger.LogInformation("Backup deleted: {FileName}", backupFileName);

            LoadBackups();
            return Page();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error deleting backup");
            TempData["ErrorMessage"] = _localizer["Error_GenericDesc"].Value; TempData["ErrorId"] = HttpContext.TraceIdentifier;
            LoadBackups();
            return Page();
        }
    }

    public async Task<IActionResult> OnGetDownloadBackupAsync(string backupFileName)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(backupFileName))
            {
                return NotFound();
            }

            var backupFilePath = GetValidatedBackupPath(backupFileName);
            if (backupFilePath == null || !System.IO.File.Exists(backupFilePath))
            {
                return NotFound();
            }

            var currentUserId = GetCurrentUserId();
            await _auditLogService.LogUserActionAsync(
                currentUserId,
                "BackupDownloaded",
                "Database",
                null,
                $"Backup downloaded: {backupFileName}",
                null);

            return PhysicalFile(backupFilePath, "application/octet-stream", backupFileName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error downloading backup");
            return NotFound();
        }
    }

    private void LoadBackups()
    {
        try
        {
            var backupsFolder = _backupsFolder;
            if (!Directory.Exists(backupsFolder))
            {
                Directory.CreateDirectory(backupsFolder);
            }

            // PT-29: the Owner's list holds manual backups, pre-restore and pre-purge copies and anything else that is a
            // database file somebody put there (.db / .enc / .zip). The system list holds the nightly / startup backups and
            // the pre-migration copies. Scratch files of a restore, side files and non-database files are not listed.
            var all = Directory.GetFiles(backupsFolder)
                .Select(f => new FileInfo(f))
                .Where(f => !BackupFileNames.IsTemporary(f.Name) && !BackupFileNames.IsSidecar(f.Name))
                .ToList();

            bool IsSystem(FileInfo f) => BackupFileNames.ClassOf(f.Name) is BackupClass.Nightly or BackupClass.Unverified or BackupClass.PreMigration;

            Backups = all
                .Where(f => !IsSystem(f) && IsDatabaseFileName(f.Name))
                .Select(f => new BackupFileInfo
                {
                    FileName = f.Name,
                    SizeBytes = f.Length,
                    CreatedDate = f.CreationTime
                })
                .OrderByDescending(b => b.CreatedDate)
                .ToList();

            // System backups (auto-backup and pre-migration files created by DatabaseBackupService / Program.cs)
            SystemBackups = all
                .Where(IsSystem)
                .Select(f => new BackupFileInfo
                {
                    FileName = f.Name,
                    SizeBytes = f.Length,
                    CreatedDate = f.CreationTime,
                    IsSystemBackup = true
                })
                .OrderByDescending(b => b.CreatedDate)
                .ToList();

            ManualTotalBytes = Backups.Sum(b => b.SizeBytes);
            SystemTotalBytes = SystemBackups.Sum(b => b.SizeBytes);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error loading backups");
        }
    }

    private static bool IsDatabaseFileName(string name) =>
        name.EndsWith(".db", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".enc", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(BackupFileNames.ZipExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Validates backup filename to prevent path traversal attacks.
    /// Returns the safe full path or null if validation fails.
    /// </summary>
    private string? GetValidatedBackupPath(string? backupFileName)
    {
        if (string.IsNullOrWhiteSpace(backupFileName))
            return null;

        // Block path traversal characters, and ':' (a drive-relative name such as C:Backups2\x.zip resolves next to the Backups
        // folder, and x.zip:stream names an alternate data stream of a file inside it)
        if (backupFileName.Contains("..") || backupFileName.Contains('/') || backupFileName.Contains('\\') || backupFileName.Contains(':'))
        {
            _logger.LogWarning("Path traversal attempt in backup filename: {FileName}", backupFileName);
            return null;
        }

        var backupsFolder = _backupsFolder;
        var fullPath = Path.GetFullPath(Path.Combine(backupsFolder, backupFileName));

        // Ensure resolved path stays within Backups folder (compared with a trailing separator so a sibling such as Backups2 does not pass)
        var folderPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(backupsFolder)) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Path traversal attempt resolved outside Backups folder: {FileName}", backupFileName);
            return null;
        }

        return fullPath;
    }

    private int GetCurrentUserId()
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return int.TryParse(userIdClaim, out var userId) ? userId : 0;
    }
}
