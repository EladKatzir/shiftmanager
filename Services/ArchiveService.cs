using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using System.Globalization;
using System.IO.Compression;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShiftManager.Services;

/// <summary>
/// Service for creating and managing historical data archives
/// </summary>
public class ArchiveService : IArchiveService
{
    private readonly AppDbContext _db;
    private readonly ITenantResolver _tenantResolver;
    private readonly IAuditLogService _auditLogService;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<ArchiveService> _logger;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IConfiguration _configuration;
    private readonly ICompanyCacheService _companyCacheService;
    private readonly JsonSerializerOptions _jsonOptions;

    public ArchiveService(
        AppDbContext db,
        ITenantResolver tenantResolver,
        IAuditLogService auditLogService,
        IWebHostEnvironment env,
        ILogger<ArchiveService> logger,
        IHttpContextAccessor httpContextAccessor,
        IConfiguration configuration,
        ICompanyCacheService companyCacheService)
    {
        _db = db;
        _tenantResolver = tenantResolver;
        _auditLogService = auditLogService;
        _env = env;
        _logger = logger;
        _httpContextAccessor = httpContextAccessor;
        _configuration = configuration;
        _companyCacheService = companyCacheService;

        _jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
    }

    public async Task<ArchivePreview> PreviewArchiveAsync(DateOnly cutoffDate, ArchiveDataTypes types)
    {
        var preview = new ArchivePreview
        {
            CutoffDate = cutoffDate
        };

        try
        {
            var companyId = _tenantResolver.GetCurrentTenantId();

            if (types.HasFlag(ArchiveDataTypes.Shifts))
            {
                var shiftCount = await _db.ShiftInstances
                    .Where(si => si.WorkDate < cutoffDate && si.ShiftType.Key != ShiftType.KEY_OFFLINE)
                    .CountAsync();

                var assignmentCount = await _db.ShiftAssignments
                    .Include(sa => sa.ShiftInstance)
                    .Where(sa => sa.ShiftInstance.WorkDate < cutoffDate && sa.ShiftInstance.ShiftType.Key != ShiftType.KEY_OFFLINE)
                    .CountAsync();

                preview.Counts["ShiftInstances"] = shiftCount;
                preview.Counts["ShiftAssignments"] = assignmentCount;
            }

            if (types.HasFlag(ArchiveDataTypes.SwapRequests))
            {
                // Count by related shift WorkDate
                var swapIds = await _db.SwapRequests
                    .Include(sr => sr.FromAssignment)
                    .ThenInclude(fa => fa!.ShiftInstance)
                    .Where(sr => sr.FromAssignment != null &&
                                 sr.FromAssignment.ShiftInstance != null &&
                                 sr.FromAssignment.ShiftInstance.WorkDate < cutoffDate)
                    .Select(sr => sr.Id)
                    .ToListAsync();

                preview.Counts["SwapRequests"] = swapIds.Count;
            }

            if (types.HasFlag(ArchiveDataTypes.TimeOff))
            {
                var timeOffCount = await _db.TimeOffRequests
                    .Where(tor => tor.EndDate < cutoffDate)
                    .CountAsync();

                preview.Counts["TimeOffRequests"] = timeOffCount;

                // Count OFFLINE shifts that will be auto-cleaned
                var offlineCount = await _db.ShiftInstances
                    .Where(si => si.ShiftType.Key == ShiftType.KEY_OFFLINE && si.WorkDate < cutoffDate)
                    .CountAsync();

                if (offlineCount > 0)
                {
                    preview.Counts["OfflineShifts"] = offlineCount;
                    preview.Warnings.Add($"{offlineCount} OFFLINE shift instances will be auto-cleaned with TimeOff records");
                }
            }

            if (types.HasFlag(ArchiveDataTypes.Chores))
            {
                var choreCount = await _db.Chores
                    .Where(c => c.Date < cutoffDate)
                    .CountAsync();

                preview.Counts["Chores"] = choreCount;
            }

            if (types.HasFlag(ArchiveDataTypes.OnDuty))
            {
                var companyUserIds = await _db.Users
                    .Where(u => u.CompanyId == companyId)
                    .Select(u => u.Id)
                    .ToListAsync();

                var onDutyCount = await _db.OnDuties
                    .Where(od => od.Date < cutoffDate && companyUserIds.Contains(od.UserId))
                    .CountAsync();

                preview.Counts["OnDuty"] = onDutyCount;
                preview.Warnings.Add("OnDuty is a global table - only records for users in this company will be archived");
            }

            // Estimate size (rough approximation: 500 bytes per record)
            var totalRecords = preview.Counts.Values.Sum();
            preview.EstimatedSizeBytes = totalRecords * 500;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error previewing archive");
            throw;
        }

        return preview;
    }

    public async Task<ArchiveResult> CreateArchiveAsync(ArchiveRequest request)
    {
        var result = new ArchiveResult();

        try
        {
            var companyId = _tenantResolver.GetCurrentTenantId();
            var company = await _companyCacheService.GetCompanyAsync(companyId);

            if (company == null)
            {
                result.Error = "Company not found";
                return result;
            }

            // Create archives folder
            var archivesFolder = Path.Combine(_env.ContentRootPath, "Archives");
            Directory.CreateDirectory(archivesFolder);

            // Collect data
            var data = await CollectArchiveDataAsync(request.CutoffDate, request.Types);

            // Create metadata
            var metadata = new ArchiveMetadata
            {
                CompanyId = companyId,
                CompanyName = company.Name,
                CutoffDate = request.CutoffDate,
                Types = request.Types,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = GetCurrentUserIdFromContext(),
                // UD-03 (C9): the counts go into metadata BEFORE either zip is generated, because the re-importable
                // zip serializes this object into manifest.json while it is written. They used to be assigned after
                // both zips, so the manifest always said {} while the audit row (serialized later) had the counts.
                RowCounts = data.Counts,
                SchemaVersion = 1
            };

            // One timestamp for one archive: the zip names are formatted from the stored UTC creation time, the
            // value the audit row below records and the Owner download handlers rebuild the file names from.
            var timestamp = metadata.CreatedAt.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);

            // Generate CSV ZIP
            var csvZipPath = await GenerateCsvZipAsync(data, metadata, archivesFolder, timestamp);
            result.CsvZipPath = csvZipPath;
            result.CsvZipFileName = Path.GetFileName(csvZipPath);
            result.CsvZipSizeBytes = new FileInfo(csvZipPath).Length;

            // Generate NDJSON ZIP with hash
            var (ndjsonZipPath, hash) = await GenerateNdjsonZipAsync(data, metadata, archivesFolder, timestamp);
            result.NdjsonZipPath = ndjsonZipPath;
            result.NdjsonZipFileName = Path.GetFileName(ndjsonZipPath);
            result.NdjsonZipSizeBytes = new FileInfo(ndjsonZipPath).Length;
            result.Sha256Hash = hash;

            result.Metadata = metadata;

            // Log to audit (for fresh archive validation)
            await _auditLogService.LogUserActionAsync(
                metadata.CreatedBy,
                "ArchiveCreated",
                "DataArchive",
                null,
                $"Created archive before {request.CutoffDate}",
                JsonSerializer.Serialize(metadata, _jsonOptions));

            result.Success = true;
            _logger.LogInformation("Archive created: CSV={CsvFile}, NDJSON={NdjsonFile}, Hash={Hash}",
                result.CsvZipFileName, result.NdjsonZipFileName, result.Sha256Hash);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error creating archive");
            result.Error = ex.Message;
        }

        return result;
    }

    public async Task<ArchiveMetadata?> GetLatestArchiveAsync()
    {
        try
        {
            var companyId = _tenantResolver.GetCurrentTenantId();

            var latestLog = await _db.AuditLogs
                .Where(log => log.Action == "ArchiveCreated" && log.CompanyId == companyId)
                .OrderByDescending(log => log.Timestamp)
                .FirstOrDefaultAsync();

            if (latestLog?.Details == null)
                return null;

            return JsonSerializer.Deserialize<ArchiveMetadata>(latestLog.Details, _jsonOptions);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error retrieving latest archive");
            return null;
        }
    }

    public async Task<bool> ValidateFreshArchiveAsync(DateOnly cutoffDate, ArchiveDataTypes types)
    {
        try
        {
            var latest = await GetLatestArchiveAsync();

            if (latest == null)
                return false;

            // Check if created within last 24 hours
            if ((DateTime.UtcNow - latest.CreatedAt).TotalHours > 24)
                return false;

            // Verify exact match on cutoff and types
            if (latest.CutoffDate != cutoffDate || latest.Types != types)
                return false;

            // E-04: Verify archive files actually exist on disk (don't trust audit log entry alone)
            var archivesFolder = Path.Combine(_env.ContentRootPath, "Archives");
            if (!Directory.Exists(archivesFolder))
            {
                _logger.LogWarning("Archives directory does not exist: {Path}", archivesFolder);
                return false;
            }

            var companyId = _tenantResolver.GetCurrentTenantId();
            var archiveFiles = Directory.GetFiles(archivesFolder, $"archive_*_{companyId}_*.zip");
            if (archiveFiles.Length == 0)
            {
                _logger.LogWarning("No archive zip files found for company {CompanyId}", companyId);
                return false;
            }

            // Check that at least one archive file was created within the last 24 hours
            var recentFile = archiveFiles
                .Select(f => new FileInfo(f))
                .Any(f => (DateTime.UtcNow - f.CreationTimeUtc).TotalHours < 24);

            if (!recentFile)
            {
                _logger.LogWarning("No recent archive files found for company {CompanyId}", companyId);
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error validating fresh archive");
            return false;
        }
    }

    private async Task<ArchiveData> CollectArchiveDataAsync(DateOnly cutoffDate, ArchiveDataTypes types)
    {
        // C-03: Configurable max records per entity to prevent OOM on large datasets
        var maxRecords = _configuration.GetValue<int>("Archive:MaxRecordsPerEntity", 50000);
        var companyId = _tenantResolver.GetCurrentTenantId();
        var data = new ArchiveData();

        if (types.HasFlag(ArchiveDataTypes.Shifts))
        {
            data.ShiftInstances = await _db.ShiftInstances
                .AsNoTracking()
                .Include(si => si.ShiftType)
                    .ThenInclude(st => st.JobType) // C21 (R108): the record names the shift type's job type (its Name); one more join, not a query per record
                .Where(si => si.WorkDate < cutoffDate && si.ShiftType.Key != ShiftType.KEY_OFFLINE)
                .OrderBy(si => si.WorkDate)
                .Take(maxRecords) // C-03: Memory guard
                .ToListAsync();

            var shiftIds = data.ShiftInstances.Select(si => si.Id).ToList();

            data.ShiftAssignments = await _db.ShiftAssignments
                .AsNoTracking()
                .Include(sa => sa.User)
                .Include(sa => sa.Trainee)
                .Where(sa => shiftIds.Contains(sa.ShiftInstanceId))
                .ToListAsync();

            data.Counts["ShiftInstances"] = data.ShiftInstances.Count;
            data.Counts["ShiftAssignments"] = data.ShiftAssignments.Count;
        }

        if (types.HasFlag(ArchiveDataTypes.SwapRequests))
        {
            var swapIds = await _db.SwapRequests
                .Include(sr => sr.FromAssignment)
                .ThenInclude(fa => fa!.ShiftInstance)
                .Where(sr => sr.FromAssignment != null &&
                             sr.FromAssignment.ShiftInstance != null &&
                             sr.FromAssignment.ShiftInstance.WorkDate < cutoffDate)
                .Select(sr => sr.Id)
                .ToListAsync();

            data.SwapRequests = await _db.SwapRequests
                .AsNoTracking()
                .Include(sr => sr.FromUser)
                .Include(sr => sr.ToUser)
                .Where(sr => swapIds.Contains(sr.Id))
                .ToListAsync();

            data.Counts["SwapRequests"] = data.SwapRequests.Count;
        }

        if (types.HasFlag(ArchiveDataTypes.TimeOff))
        {
            data.TimeOffRequests = await _db.TimeOffRequests
                .AsNoTracking()
                .Where(tor => tor.CompanyId == companyId && tor.EndDate < cutoffDate)
                .OrderBy(tor => tor.StartDate)
                .Take(maxRecords) // C-03: Memory guard
                .ToListAsync();

            // UD-06 (C16, R95): the re-importable zip writes each time-off request's owner as userEmail, because the
            // importer resolves the owner by e-mail. TimeOffRequest has no User navigation (the Chore and OnDuty
            // queries below Include() theirs), so the owners' e-mails are read once for the distinct user ids of the
            // loaded requests: one query, not one per record. The tenant filter on AppUser applies, as it does to the
            // users Include()d for ShiftAssignment; an owner that cannot be read gets a null e-mail.
            var timeOffUserIds = data.TimeOffRequests.Select(tor => tor.UserId).Distinct().ToList();
            if (timeOffUserIds.Count > 0)
            {
                data.TimeOffUserEmails = await _db.Users
                    .AsNoTracking()
                    .Where(u => timeOffUserIds.Contains(u.Id))
                    .ToDictionaryAsync(u => u.Id, u => u.Email);
            }

            // Include OFFLINE shifts for auto-cleanup tracking
            data.OfflineShifts = await _db.ShiftInstances
                .AsNoTracking()
                .Include(si => si.ShiftType)
                .Where(si => si.ShiftType.Key == ShiftType.KEY_OFFLINE && si.WorkDate < cutoffDate)
                .ToListAsync();

            data.Counts["TimeOffRequests"] = data.TimeOffRequests.Count;
            data.Counts["OfflineShifts"] = data.OfflineShifts.Count;
        }

        if (types.HasFlag(ArchiveDataTypes.Chores))
        {
            data.Chores = await _db.Chores
                .AsNoTracking()
                .Include(c => c.User)
                .Where(c => c.Date < cutoffDate)
                .OrderBy(c => c.Date)
                .Take(maxRecords) // C-03: Memory guard
                .ToListAsync();

            data.Counts["Chores"] = data.Chores.Count;
        }

        if (types.HasFlag(ArchiveDataTypes.OnDuty))
        {
            var companyUserIds = await _db.Users
                .Where(u => u.CompanyId == companyId)
                .Select(u => u.Id)
                .ToListAsync();

            data.OnDuties = await _db.OnDuties
                .AsNoTracking()
                .Include(od => od.User)
                .Where(od => od.Date < cutoffDate && companyUserIds.Contains(od.UserId))
                .OrderBy(od => od.Date)
                .Take(maxRecords) // C-03: Memory guard
                .ToListAsync();

            data.Counts["OnDuty"] = data.OnDuties.Count;
        }

        return data;
    }

    private async Task<string> GenerateCsvZipAsync(ArchiveData data, ArchiveMetadata metadata, string archivesFolder, string timestamp)
    {
        var zipFileName = $"archive_csv_{metadata.CompanyId}_{timestamp}.zip";
        var zipPath = Path.Combine(archivesFolder, zipFileName);

        // E-06: Use user IDs + display names instead of emails in archive exports (PII redaction)
        var allUserIds = data.ShiftAssignments.Where(a => a.UserId.HasValue).Select(a => a.UserId!.Value)
            .Concat(data.ShiftAssignments.Where(a => a.TraineeUserId.HasValue).Select(a => a.TraineeUserId!.Value))
            .Concat(data.TimeOffRequests.Select(t => t.UserId))
            .Concat(data.Chores.Select(c => c.UserId))
            .Concat(data.OnDuties.Select(od => od.UserId))
            .Distinct()
            .ToList();

        var userLookup = await _db.Users
            .Where(u => allUserIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName);

        using var zipArchive = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        // E-06: Include user ID → display name lookup (no emails)
        var usersEntry = zipArchive.CreateEntry("csv/users_lookup.csv");
        using (var usersWriter = new StreamWriter(usersEntry.Open()))
        {
            await usersWriter.WriteLineAsync("UserId,DisplayName");
            foreach (var kvp in userLookup)
            {
                await usersWriter.WriteLineAsync($"{kvp.Key},\"{EscapeCsv(kvp.Value)}\"");
            }
        }

        // README.txt
        var readmeEntry = zipArchive.CreateEntry("README.txt");
        using (var writer = new StreamWriter(readmeEntry.Open()))
        {
            await writer.WriteLineAsync("ShiftManager Data Archive (CSV Format)");
            await writer.WriteLineAsync("==========================================");
            await writer.WriteLineAsync();
            await writer.WriteLineAsync($"Company: {metadata.CompanyName}");
            await writer.WriteLineAsync($"Cutoff Date: {metadata.CutoffDate:yyyy-MM-dd}");
            await writer.WriteLineAsync($"Created: {metadata.CreatedAt:yyyy-MM-dd HH:mm:ss} UTC");
            await writer.WriteLineAsync($"Schema Version: {metadata.SchemaVersion}");
            await writer.WriteLineAsync();
            await writer.WriteLineAsync("CSV Files:");
            await writer.WriteLineAsync("- csv/users_lookup.csv (User ID → Display Name mapping)");
            await writer.WriteLineAsync("- csv/shift_instances.csv");
            await writer.WriteLineAsync("- csv/shift_assignments.csv");
            await writer.WriteLineAsync("- csv/swap_requests.csv");
            await writer.WriteLineAsync("- csv/timeoff_requests.csv");
            await writer.WriteLineAsync("- csv/chores.csv");
            await writer.WriteLineAsync("- csv/onduty.csv");
            await writer.WriteLineAsync();
            await writer.WriteLineAsync("NOTE: Email addresses are not included for privacy. Use users_lookup.csv for user mapping.");
            await writer.WriteLineAsync("This is a HUMAN-READABLE export. For re-importing, use the NDJSON archive.");
        }

        // CSV files
        if (data.ShiftInstances.Any())
        {
            var csvEntry = zipArchive.CreateEntry("csv/shift_instances.csv");
            using var csvWriter = new StreamWriter(csvEntry.Open());
            await csvWriter.WriteLineAsync("Id,CompanyId,ShiftTypeKey,WorkDate,Name,StaffingRequired,UpdatedAt");

            foreach (var si in data.ShiftInstances)
            {
                var csv = $"{si.Id},{si.CompanyId},{si.ShiftType.Key},{si.WorkDate:yyyy-MM-dd}," +
                          $"\"{EscapeCsv(si.Name)}\",{si.StaffingRequired},{si.UpdatedAt:yyyy-MM-dd HH:mm:ss}";
                await csvWriter.WriteLineAsync(csv);
            }
        }

        if (data.ShiftAssignments.Any())
        {
            var csvEntry = zipArchive.CreateEntry("csv/shift_assignments.csv");
            using var csvWriter = new StreamWriter(csvEntry.Open());
            // E-06: UserId instead of email for PII protection
            await csvWriter.WriteLineAsync("Id,CompanyId,ShiftInstanceId,UserId,TraineeId,CreatedAt");

            foreach (var sa in data.ShiftAssignments)
            {
                var csv = $"{sa.Id},{sa.CompanyId},{sa.ShiftInstanceId}," +
                          $"{sa.UserId?.ToString(CultureInfo.InvariantCulture) ?? ""},{sa.TraineeUserId?.ToString(CultureInfo.InvariantCulture) ?? ""},{sa.CreatedAt:yyyy-MM-dd HH:mm:ss}";
                await csvWriter.WriteLineAsync(csv);
            }
        }

        if (data.SwapRequests.Any())
        {
            var csvEntry = zipArchive.CreateEntry("csv/swap_requests.csv");
            using var csvWriter = new StreamWriter(csvEntry.Open());
            // E-06: UserId instead of email for PII protection
            await csvWriter.WriteLineAsync("Id,CompanyId,FromAssignmentId,ToAssignmentId,FromUserId,ToUserId,Status,Reason,DeclineReason,CreatedAt,ReviewedAt");

            foreach (var sr in data.SwapRequests)
            {
                var csv = $"{sr.Id},{sr.CompanyId},{sr.FromAssignmentId},{sr.ToAssignmentId ?? 0}," +
                          $"{sr.FromUserId},{sr.ToUserId?.ToString(CultureInfo.InvariantCulture) ?? ""},{sr.Status}," +
                          $"\"{EscapeCsv(sr.Reason)}\",\"{EscapeCsv(sr.DeclineReason)}\"," +
                          $"{sr.CreatedAt:yyyy-MM-dd HH:mm:ss},{sr.ReviewedAt?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? ""}";
                await csvWriter.WriteLineAsync(csv);
            }
        }

        if (data.TimeOffRequests.Any())
        {
            var csvEntry = zipArchive.CreateEntry("csv/timeoff_requests.csv");
            using var csvWriter = new StreamWriter(csvEntry.Open());
            // E-06: UserId instead of email for PII protection
            await csvWriter.WriteLineAsync("Id,CompanyId,UserId,StartDate,EndDate,Type,Reason,Status,CreatedAt");

            foreach (var tor in data.TimeOffRequests)
            {
                var csv = $"{tor.Id},{tor.CompanyId},{tor.UserId}," +
                          $"{tor.StartDate:yyyy-MM-dd},{tor.EndDate:yyyy-MM-dd},{tor.Type}," +
                          $"\"{EscapeCsv(tor.Reason)}\",{tor.Status},{tor.CreatedAt:yyyy-MM-dd HH:mm:ss}";
                await csvWriter.WriteLineAsync(csv);
            }
        }

        if (data.Chores.Any())
        {
            var csvEntry = zipArchive.CreateEntry("csv/chores.csv");
            using var csvWriter = new StreamWriter(csvEntry.Open());
            // E-06: UserId instead of email for PII protection
            await csvWriter.WriteLineAsync("Id,CompanyId,UserId,Date,Title,Notes,CreatedBy,CreatedAt,CanceledAt,CanceledBy");

            foreach (var c in data.Chores)
            {
                var csv = $"{c.Id},{c.CompanyId},{c.UserId},{c.Date:yyyy-MM-dd}," +
                          $"\"{EscapeCsv(c.Title)}\",\"{EscapeCsv(c.Notes)}\",{c.CreatedBy}," +
                          $"{c.CreatedAt:yyyy-MM-dd HH:mm:ss},{c.CanceledAt?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? ""},{c.CanceledBy?.ToString(CultureInfo.InvariantCulture) ?? ""}";
                await csvWriter.WriteLineAsync(csv);
            }
        }

        if (data.OnDuties.Any())
        {
            var csvEntry = zipArchive.CreateEntry("csv/onduty.csv");
            using var csvWriter = new StreamWriter(csvEntry.Open());
            // E-06: UserId instead of email for PII protection
            await csvWriter.WriteLineAsync("Id,UserId,Date,Type,Notes,CreatedBy,CreatedAt,CanceledAt,CanceledBy");

            foreach (var od in data.OnDuties)
            {
                var csv = $"{od.Id},{od.UserId},{od.Date:yyyy-MM-dd},{od.Type}," +
                          $"\"{EscapeCsv(od.Notes)}\",{od.CreatedBy}," +
                          $"{od.CreatedAt:yyyy-MM-dd HH:mm:ss},{od.CanceledAt?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? ""},{od.CanceledBy?.ToString(CultureInfo.InvariantCulture) ?? ""}";
                await csvWriter.WriteLineAsync(csv);
            }
        }

        return zipPath;
    }

    private async Task<(string zipPath, string hash)> GenerateNdjsonZipAsync(ArchiveData data, ArchiveMetadata metadata, string archivesFolder, string timestamp)
    {
        var zipFileName = $"archive_import_{metadata.CompanyId}_{timestamp}.zip";
        var zipPath = Path.Combine(archivesFolder, zipFileName);

        // The zip is complete only once its ZipArchive (and the data.ndjson writer) has been disposed, so it is
        // written by a separate method and hashed after that method has returned.
        await WriteNdjsonZipAsync(data, metadata, zipPath);

        // Calculate SHA-256 hash
        var hash = await CalculateSha256Async(zipPath);

        return (zipPath, hash);
    }

    private async Task WriteNdjsonZipAsync(ArchiveData data, ArchiveMetadata metadata, string zipPath)
    {
        // The re-importable zip carries each record's owner by user id AND by e-mail (ShiftAssignment, TimeOffRequest, Chore,
        // OnDuty): ImportService resolves owners by e-mail, so an archive without them cannot be re-imported (C16, UD-06). The
        // CSV zip written above stays e-mail free (E-06).

        using var zipArchive = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        // manifest.json
        var manifestEntry = zipArchive.CreateEntry("manifest.json");
        using (var manifestWriter = new StreamWriter(manifestEntry.Open()))
        {
            var manifestJson = JsonSerializer.Serialize(metadata, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });
            await manifestWriter.WriteAsync(manifestJson);
        }

        // data.ndjson
        var dataEntry = zipArchive.CreateEntry("data.ndjson");
        using var dataWriter = new StreamWriter(dataEntry.Open());

        // Write each entity as a separate line
        foreach (var si in data.ShiftInstances)
        {
            var record = new
            {
                type = "ShiftInstance",
                data = new
                {
                    si.Id,
                    si.CompanyId,
                    ShiftTypeKey = si.ShiftType.Key,
                    WorkDate = si.WorkDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    si.Name,
                    si.StaffingRequired,
                    UpdatedAt = si.UpdatedAt.ToString("o", CultureInfo.InvariantCulture),
                    // C21 (R108): a molecule can hold the same shift-type key under two job types (AFTERNOON under Alhut and under
                    // Tech), so shiftTypeKey alone does not say which shift type the record is on. jobTypeKey is the job type's Name
                    // (its stable internal key, the same text on every system; never a database id), null when the shift type has no
                    // job type. Appended after the existing fields: their names and order are unchanged, and a reader that does not
                    // know the field ignores it (an old ImportService reads each field by name).
                    JobTypeKey = si.ShiftType.JobType?.Name
                }
            };
            await dataWriter.WriteLineAsync(JsonSerializer.Serialize(record, _jsonOptions));
        }

        foreach (var sa in data.ShiftAssignments)
        {
            var record = new
            {
                type = "ShiftAssignment",
                data = new
                {
                    sa.Id,
                    sa.CompanyId,
                    sa.ShiftInstanceId,
                    sa.UserId,
                    userEmail = sa.User?.Email,
                    sa.TraineeUserId,
                    traineeEmail = sa.Trainee?.Email,
                    CreatedAt = sa.CreatedAt.ToString("o")
                }
            };
            await dataWriter.WriteLineAsync(JsonSerializer.Serialize(record, _jsonOptions));
        }

        foreach (var sr in data.SwapRequests)
        {
            var record = new
            {
                type = "SwapRequest",
                data = new
                {
                    sr.Id,
                    sr.CompanyId,
                    sr.FromAssignmentId,
                    sr.ToAssignmentId,
                    sr.FromUserId,
                    sr.ToUserId,
                    Status = sr.Status.ToString(),
                    sr.Reason,
                    sr.DeclineReason,
                    CreatedAt = sr.CreatedAt.ToString("o"),
                    ReviewedAt = sr.ReviewedAt?.ToString("o")
                }
            };
            await dataWriter.WriteLineAsync(JsonSerializer.Serialize(record, _jsonOptions));
        }

        foreach (var tor in data.TimeOffRequests)
        {
            var record = new
            {
                type = "TimeOffRequest",
                data = new
                {
                    tor.Id,
                    tor.CompanyId,
                    tor.UserId,
                    userEmail = data.TimeOffUserEmails.GetValueOrDefault(tor.UserId), // UD-06: the importer resolves the owner by e-mail
                    StartDate = tor.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    EndDate = tor.EndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Type = tor.Type.ToString(),
                    tor.Reason,
                    Status = tor.Status.ToString(),
                    CreatedAt = tor.CreatedAt.ToString("o", CultureInfo.InvariantCulture)
                }
            };
            await dataWriter.WriteLineAsync(JsonSerializer.Serialize(record, _jsonOptions));
        }

        foreach (var c in data.Chores)
        {
            var record = new
            {
                type = "Chore",
                data = new
                {
                    c.Id,
                    c.CompanyId,
                    c.UserId,
                    userEmail = c.User?.Email, // UD-06: the importer resolves the owner by e-mail (User is Include()d by CollectArchiveDataAsync)
                    Date = c.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    c.Title,
                    c.Notes,
                    c.CreatedBy,
                    CreatedAt = c.CreatedAt.ToString("o", CultureInfo.InvariantCulture),
                    CanceledAt = c.CanceledAt?.ToString("o", CultureInfo.InvariantCulture),
                    c.CanceledBy
                }
            };
            await dataWriter.WriteLineAsync(JsonSerializer.Serialize(record, _jsonOptions));
        }

        foreach (var od in data.OnDuties)
        {
            var record = new
            {
                type = "OnDuty",
                data = new
                {
                    od.Id,
                    od.UserId,
                    userEmail = od.User?.Email, // UD-06: the importer resolves the owner by e-mail (User is Include()d by CollectArchiveDataAsync)
                    Date = od.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Type = od.Type.ToString(),
                    od.Notes,
                    od.CreatedBy,
                    CreatedAt = od.CreatedAt.ToString("o", CultureInfo.InvariantCulture),
                    CanceledAt = od.CanceledAt?.ToString("o", CultureInfo.InvariantCulture),
                    od.CanceledBy
                }
            };
            await dataWriter.WriteLineAsync(JsonSerializer.Serialize(record, _jsonOptions));
        }
    }

    private async Task<string> CalculateSha256Async(string filePath)
    {
        using var sha256 = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        var hashBytes = await sha256.ComputeHashAsync(stream);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    private string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        // Escape double quotes by doubling them
        return value.Replace("\"", "\"\"");
    }

    private int GetCurrentUserIdFromContext()
    {
        var httpContext = _httpContextAccessor.HttpContext;
        if (httpContext == null)
        {
            return 0;
        }

        var userIdClaim = httpContext.User.FindFirst(ClaimTypes.NameIdentifier);
        if (userIdClaim != null && int.TryParse(userIdClaim.Value, out int userId))
        {
            return userId;
        }

        return 0;
    }

    private class ArchiveData
    {
        public List<ShiftInstance> ShiftInstances { get; set; } = new();
        public List<ShiftAssignment> ShiftAssignments { get; set; } = new();
        public List<SwapRequest> SwapRequests { get; set; } = new();
        public List<TimeOffRequest> TimeOffRequests { get; set; } = new();
        /// <summary>UD-06: user id -> e-mail of the owners of <see cref="TimeOffRequests"/> (TimeOffRequest has no User navigation).</summary>
        public Dictionary<int, string> TimeOffUserEmails { get; set; } = new();
        public List<ShiftInstance> OfflineShifts { get; set; } = new();
        public List<Chore> Chores { get; set; } = new();
        public List<OnDuty> OnDuties { get; set; } = new();
        public Dictionary<string, int> Counts { get; set; } = new();
    }
}
