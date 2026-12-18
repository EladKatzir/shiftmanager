using System.Security.Claims;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Services.Audit;
using ShiftManager.Models;
using ShiftManager.Services.Backup;

namespace ShiftManager.Services;

/// <summary>
/// Service for purging historical data with safety mechanisms.
///
/// E-03: Deletion Strategy Reference
/// - ShiftInstance / ShiftAssignment: HARD DELETE during purge (cascade). No soft-delete.
///   C19-1: an instance that still carries another desk's ShiftAssignment is KEPT (those rows are not in this desk's
///   archive); only this desk's own assignments on it are deleted. See <see cref="RemoveInstancesSparingOtherDesksAssignmentsAsync"/>.
/// - Chore: Soft-delete via CanceledAt in normal ops. HARD DELETE during purge.
/// - OnDuty: Soft-delete via CanceledAt in normal ops. HARD DELETE during purge.
/// - TimeOffRequest: HARD DELETE during purge. No soft-delete.
/// - SwapRequest: HARD DELETE during purge. No soft-delete.
///   C28: a swap request that points (From or To) at a ShiftAssignment this purge deletes is deleted with it, in the
///   same transaction: see <see cref="RemoveSwapRequestsOfDeletedAssignmentsAsync"/>.
/// - DirectorCompany: Soft-delete via IsDeleted/DeletedAt.
/// - TeamCalendar: Soft-delete via IsDeleted.
/// - AuditLog: HARD DELETE via retention policy (E-02). Never soft-deleted.
///
/// All purge operations MUST be preceded by a verified archive (E-04).
/// </summary>
public partial class PurgeService : IPurgeService
{
    private readonly AppDbContext _db;
    private readonly ITenantResolver _tenantResolver;
    private readonly IArchiveService _archiveService;
    private readonly IAuditLogService _auditLogService;
    private readonly ILogger<PurgeService> _logger;
    private readonly IConfiguration _configuration;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ICompanyCacheService _companyCacheService;

    private readonly IShiftBroadcaster? _shiftBroadcaster;
    private readonly IAuditBulkScope? _bulkScope;

    public PurgeService(
        AppDbContext db,
        ITenantResolver tenantResolver,
        IArchiveService archiveService,
        IAuditLogService auditLogService,
        ILogger<PurgeService> logger,
        IConfiguration configuration,
        IHttpContextAccessor httpContextAccessor,
        ICompanyCacheService companyCacheService,
        IShiftBroadcaster? shiftBroadcaster = null,
        IAuditBulkScope? bulkScope = null)
    {
        _shiftBroadcaster = shiftBroadcaster;
        _bulkScope = bulkScope;
        _db = db;
        _tenantResolver = tenantResolver;
        _archiveService = archiveService;
        _auditLogService = auditLogService;
        _logger = logger;
        _configuration = configuration;
        _httpContextAccessor = httpContextAccessor;
        _companyCacheService = companyCacheService;
    }

    /// <summary>
    /// Validate typed confirmation matches expected format
    /// </summary>
    public bool ValidateConfirmation(string confirmation, string companyName, DateOnly cutoffDate)
    {
        if (string.IsNullOrWhiteSpace(confirmation) || string.IsNullOrWhiteSpace(companyName))
            return false;

        var expected = $"DELETE {companyName.ToUpperInvariant()} BEFORE {cutoffDate:yyyy-MM-dd}";
        return confirmation.Trim() == expected;
    }

    /// <summary>
    /// Purge historical data with safety checks
    /// </summary>
    public async Task<PurgeResult> PurgeDataAsync(PurgeRequest request)
    {
        var result = new PurgeResult();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            var companyId = _tenantResolver.GetCurrentTenantId();
            var currentUserId = GetCurrentUserId();

            // 1. Validate fresh archive requirement
            if (!request.ArchiveConfirmed)
            {
                result.Success = false;
                result.Error = "You must confirm that you have exported/archived this data.";
                return result;
            }

            var isFreshArchive = await _archiveService.ValidateFreshArchiveAsync(request.CutoffDate, request.Types);
            if (!isFreshArchive)
            {
                result.Success = false;
                result.Error = "No fresh archive found. You must create an archive with the exact same cutoff date and data type selection before purging.";
                return result;
            }

            // 2. Validate typed confirmation
            var company = await _companyCacheService.GetCompanyAsync(companyId);
            if (company == null)
            {
                result.Success = false;
                result.Error = "Company not found.";
                return result;
            }

            if (!ValidateConfirmation(request.TypedConfirmation, company.Name, request.CutoffDate))
            {
                result.Success = false;
                result.Error = $"Typed confirmation does not match. Expected: DELETE {company.Name.ToUpperInvariant()} BEFORE {request.CutoffDate:yyyy-MM-dd}";
                return result;
            }

            // 3. Create pre-purge backup
            var backupPath = await CreatePrePurgeBackupAsync();
            result.BackupPath = backupPath;

            // 4. Get DB size before
            result.DbSizeBeforeBytes = await GetDatabaseSizeAsync();

            // PT-26 (B3): a purge deletes thousands of rows in one save: the automatic capture counts them and the count is dropped
            // (suppress-only). The purge writes its own summary row below ("DataPurged"), which is unaffected.
            await using var suppressCapture = _bulkScope?.Begin(null, "DataArchive", null, "Purge of old data");

            // 5. Begin transaction
            using var transaction = await _db.Database.BeginTransactionAsync();

            try
            {
                // 6. Delete data in FK-safe order
                await PurgeDataInOrderAsync(request, companyId, currentUserId, result);

                // 7. Save changes and commit
                await _db.SaveChangesAsync();
                await transaction.CommitAsync();

                _logger.LogInformation("Purge completed successfully. Deleted counts: {DeletedCounts}",
                    JsonSerializer.Serialize(result.DeletedCounts));

                // FX-2 round 2: ONE refresh per calendar group that renders the desk's data (never one per deleted row), after the
                // commit; nothing deleted, nothing to announce. Best effort (the broadcaster never throws).
                if (_shiftBroadcaster is not null && result.DeletedCounts.Values.Sum() > 0)
                    await _shiftBroadcaster.NotifyCompanyCalendarsAsync(companyId, ShiftChange.Updated);

                // 8. Optional VACUUM (outside transaction)
                if (request.RunVacuum)
                {
                    _logger.LogInformation("Running VACUUM to reclaim space...");
                    await _db.Database.ExecuteSqlRawAsync("VACUUM;");
                }

                // 9. Get DB size after
                result.DbSizeAfterBytes = await GetDatabaseSizeAsync();

                result.Success = true;

                // Invalidate company cache after purge
                _companyCacheService.InvalidateCache(companyId);

                // 10. Log audit
                var totalDeleted = result.DeletedCounts.Values.Sum();
                await _auditLogService.LogUserActionAsync(
                    currentUserId,
                    "DataPurged",
                    "DataArchive",
                    null,
                    $"Purged {totalDeleted} records before {request.CutoffDate}",
                    JsonSerializer.Serialize(new
                    {
                        request.CutoffDate,
                        request.Types,
                        result.DeletedCounts,
                        result.DbSizeBeforeBytes,
                        result.DbSizeAfterBytes,
                        SizeSavedBytes = result.DbSizeBeforeBytes - result.DbSizeAfterBytes,
                        request.RunVacuum,
                        request.HardDeleteOnDuty
                    }));
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Purge transaction failed, rolled back");
                result.Success = false;
                result.Error = $"Purge failed and was rolled back: {ex.Message}";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during purge operation");
            result.Success = false;
            result.Error = $"Purge error: {ex.Message}";
        }
        finally
        {
            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;
        }

        return result;
    }

    #region Delete Order Implementation

    /// <summary>
    /// Delete data in FK-safe order
    /// </summary>
    private async Task PurgeDataInOrderAsync(
        PurgeRequest request,
        int companyId,
        int currentUserId,
        PurgeResult result)
    {
        // FK-Safe Delete Order:
        // 1. SwapRequest (by FromAssignment.ShiftInstance.WorkDate < cutoff)
        // 2. TimeOffRequest (EndDate < cutoff) + OFFLINE shifts auto-cleanup
        // 3. ShiftInstance (WorkDate < cutoff) → Cascades to ShiftAssignment, except an instance that still carries
        //    another desk's assignment (C19-1: kept, with those assignments)
        //    C28: before any instance goes, the swap requests that point at an assignment being deleted are deleted
        //    and flushed (steps 2 and 3 do it through RemoveInstancesSparingOtherDesksAssignmentsAsync)
        // 4. Chore (Date < cutoff)
        // 5. OnDuty (Date < cutoff, UserId IN companyUsers) - soft/hard per checkbox

        var dependentSwaps = 0;   // C28: swap requests deleted only because their assignment goes (not picked by step 1)

        // 1. SwapRequest
        if ((request.Types & ArchiveDataTypes.SwapRequests) != 0)
        {
            var deletedSwaps = await DeleteSwapRequestsAsync(companyId, request.CutoffDate);
            result.DeletedCounts["SwapRequests"] = deletedSwaps;
        }

        // 2. TimeOffRequest + OFFLINE shifts
        if ((request.Types & ArchiveDataTypes.TimeOff) != 0)
        {
            var deletedTimeOff = await DeleteTimeOffRequestsAsync(companyId, request.CutoffDate);
            result.DeletedCounts["TimeOffRequests"] = deletedTimeOff;

            var (deletedOffline, keptOffline, offlineSwaps) = await DeleteOfflineShiftsAsync(companyId, request.CutoffDate);
            result.DeletedCounts["OfflineShifts"] = deletedOffline;
            if (keptOffline > 0)
                result.KeptCounts["OfflineShifts"] = keptOffline;
            dependentSwaps += offlineSwaps;
        }

        // 3. ShiftInstance (cascades to ShiftAssignment)
        if ((request.Types & ArchiveDataTypes.Shifts) != 0)
        {
            var (deletedShifts, deletedAssignments, keptShifts, shiftSwaps) = await DeleteShiftsAsync(companyId, request.CutoffDate);
            result.DeletedCounts["ShiftInstances"] = deletedShifts;
            result.DeletedCounts["ShiftAssignments"] = deletedAssignments;
            if (keptShifts > 0)
                result.KeptCounts["ShiftInstances"] = keptShifts;
            dependentSwaps += shiftSwaps;
        }

        // C28: the dependent swap requests are swap requests deleted by this purge: they join the swap count (a
        // purge that did not select the swap type reports them under the same key, only when there were any).
        if (dependentSwaps > 0)
        {
            result.DeletedCounts["SwapRequests"] = result.DeletedCounts.GetValueOrDefault("SwapRequests") + dependentSwaps;
        }

        // 4. Chore
        if ((request.Types & ArchiveDataTypes.Chores) != 0)
        {
            var deletedChores = await DeleteChoresAsync(companyId, request.CutoffDate);
            result.DeletedCounts["Chores"] = deletedChores;
        }

        // 5. OnDuty (soft or hard delete)
        if ((request.Types & ArchiveDataTypes.OnDuty) != 0)
        {
            var deletedOnDuty = await DeleteOnDutyAsync(companyId, currentUserId, request.CutoffDate, request.HardDeleteOnDuty);
            result.DeletedCounts["OnDuty"] = deletedOnDuty;
        }
    }

    private async Task<int> DeleteSwapRequestsAsync(int companyId, DateOnly cutoffDate)
    {
        // Filter by FromAssignment.ShiftInstance.WorkDate < cutoff
        var swapRequestIds = await _db.SwapRequests
            .Include(sr => sr.FromAssignment)
            .ThenInclude(fa => fa!.ShiftInstance)
            .Where(sr => sr.FromAssignment != null &&
                         sr.FromAssignment.CompanyId == companyId &&
                         sr.FromAssignment.ShiftInstance != null &&
                         sr.FromAssignment.ShiftInstance.WorkDate < cutoffDate)
            .Select(sr => sr.Id)
            .ToListAsync();

        if (swapRequestIds.Count == 0)
            return 0;

        var swapsToDelete = await _db.SwapRequests
            .Where(sr => swapRequestIds.Contains(sr.Id))
            .ToListAsync();

        _db.SwapRequests.RemoveRange(swapsToDelete);

        _logger.LogInformation("Marked {Count} SwapRequests for deletion", swapsToDelete.Count);
        return swapsToDelete.Count;
    }

    private async Task<int> DeleteTimeOffRequestsAsync(int companyId, DateOnly cutoffDate)
    {
        var timeOffToDelete = await _db.TimeOffRequests
            .Where(tor => tor.CompanyId == companyId && tor.EndDate < cutoffDate)
            .ToListAsync();

        _db.TimeOffRequests.RemoveRange(timeOffToDelete);

        _logger.LogInformation("Marked {Count} TimeOffRequests for deletion", timeOffToDelete.Count);
        return timeOffToDelete.Count;
    }

    private async Task<(int removed, int kept, int dependentSwaps)> DeleteOfflineShiftsAsync(int companyId, DateOnly cutoffDate)
    {
        // Auto-cleanup OFFLINE shifts when purging TimeOff
        // Resolve molecule from company for shift type lookup
        var moleculeId = await _db.Companies.Where(c => c.Id == companyId).Select(c => c.MoleculeId).FirstOrDefaultAsync();
        var offlineShiftTypeId = moleculeId.HasValue
            ? await _db.ShiftTypes
                .Where(st => st.MoleculeId == moleculeId && st.Key == ShiftType.KEY_OFFLINE)
                .Select(st => st.Id)
                .FirstOrDefaultAsync()
            : 0;

        if (offlineShiftTypeId == 0)
            return (0, 0, 0);

        var offlineToDelete = await _db.ShiftInstances
            .Where(si => si.CompanyId == companyId &&
                         si.ShiftTypeId == offlineShiftTypeId &&
                         si.WorkDate < cutoffDate)
            .ToListAsync();

        // C19-1: an OFFLINE instance that carries another desk's assignment is kept; this desk's own OFFLINE
        // assignments on it are still cleaned up with the TimeOff purge, as they always were.
        var (removed, kept, dependentSwaps) = await RemoveInstancesSparingOtherDesksAssignmentsAsync(offlineToDelete, companyId);

        _logger.LogInformation("Marked {Count} OFFLINE ShiftInstances for deletion", removed);
        return (removed, kept, dependentSwaps);
    }

    private async Task<(int shifts, int assignments, int kept, int dependentSwaps)> DeleteShiftsAsync(int companyId, DateOnly cutoffDate)
    {
        // Get ShiftInstances to delete (excluding OFFLINE - handled separately)
        var molId = await _db.Companies.Where(c => c.Id == companyId).Select(c => c.MoleculeId).FirstOrDefaultAsync();
        var offlineShiftTypeId = molId.HasValue
            ? await _db.ShiftTypes
                .Where(st => st.MoleculeId == molId && st.Key == ShiftType.KEY_OFFLINE)
                .Select(st => st.Id)
                .FirstOrDefaultAsync()
            : 0;

        var shiftsToDelete = await _db.ShiftInstances
            .Where(si => si.CompanyId == companyId &&
                         si.WorkDate < cutoffDate &&
                         si.ShiftTypeId != offlineShiftTypeId)
            .ToListAsync();

        // This desk's assignments on those instances: exactly the set its archive carries (ArchiveService reads the
        // assignments of the archived instances through the same tenant filter, CompanyId = this desk).
        var shiftIds = shiftsToDelete.Select(si => si.Id).ToList();
        var assignmentCount = await _db.ShiftAssignments
            .Where(sa => sa.CompanyId == companyId && shiftIds.Contains(sa.ShiftInstanceId))
            .CountAsync();

        var (removed, kept, dependentSwaps) = await RemoveInstancesSparingOtherDesksAssignmentsAsync(shiftsToDelete, companyId);

        _logger.LogInformation("Marked {ShiftCount} ShiftInstances and {AssignmentCount} ShiftAssignments of this desk for deletion (kept {KeptCount} ShiftInstances)",
            removed, assignmentCount, kept);

        return (removed, assignmentCount, kept, dependentSwaps);
    }

    /// <summary>
    /// C19-1: removes the given instances, all stamped with this desk (<paramref name="companyId"/>), except those that
    /// still carry a ShiftAssignment of another desk; returns how many were removed and how many were kept.
    ///
    /// Shifts are molecule-scoped, so one instance can hold assignments of several desks. ShiftAssignment.ShiftInstanceId
    /// is ON DELETE CASCADE, so deleting such an instance would silently destroy the other desks' rows, which are not in
    /// this desk's archive (the archive carries the assignments with CompanyId = this desk, on this desk's instances).
    /// An instance that carries only this desk's assignments, or none, is removed exactly as before (the cascade takes
    /// its assignments). An instance that carries any other desk's assignment is kept, with those assignments intact, and
    /// only this desk's own assignments on it are deleted. Nothing here touches the archive format or the import.
    ///
    /// C28: before the instances and assignments are marked, the swap requests that point at an assignment this call
    /// deletes are deleted and flushed (<see cref="RemoveSwapRequestsOfDeletedAssignmentsAsync"/>); the third value is
    /// how many of those were not already picked by the swap step.
    ///
    /// Everything else is only marked on the context: the caller's transaction, after the pre-purge backup, saves it.
    /// A kept instance is not removed by any desk's purge: another desk's purge only sees its own instances. It goes
    /// with the next purge of this desk once the other desks' assignments on it are gone.
    /// </summary>
    private async Task<(int removed, int kept, int dependentSwaps)> RemoveInstancesSparingOtherDesksAssignmentsAsync(List<ShiftInstance> instances, int companyId)
    {
        if (instances.Count == 0)
            return (0, 0, 0);

        var instanceIds = instances.Select(si => si.Id).ToList();

        // PT-16: the C19-1 rule is shared with the desk delete and the desk move (ShiftInstanceDeskReleaseService), so it has one
        // definition. It is bounded by explicit instance ids that this desk's own filtered query returned; the query is the one this
        // method has always run (read-only, CompanyId != this desk).
        var keptIds = await ShiftInstanceDeskReleaseService.FindInstanceIdsCarryingOtherDesksAssignmentsAsync(_db, instanceIds, companyId);

        if (keptIds.Count == 0)
        {
            // Every instance goes, with all its assignments (the cascade). All of them are this desk's.
            var swapsOfRemoved = await RemoveSwapRequestsOfDeletedAssignmentsAsync(instanceIds, new List<int>(), companyId);
            _db.ShiftInstances.RemoveRange(instances);
            return (instances.Count, 0, swapsOfRemoved);
        }

        // This desk's own assignments on the kept instances are in its archive: delete them explicitly, since the
        // instance row stays and the cascade will not.
        var ownOnKept = await _db.ShiftAssignments
            .Where(sa => sa.CompanyId == companyId && keptIds.Contains(sa.ShiftInstanceId))
            .ToListAsync();

        var keptSet = keptIds.ToHashSet();
        var removable = instances.Where(si => !keptSet.Contains(si.Id)).ToList();

        var dependentSwaps = await RemoveSwapRequestsOfDeletedAssignmentsAsync(
            removable.Select(si => si.Id).ToList(), ownOnKept.Select(sa => sa.Id).ToList(), companyId);

        _db.ShiftAssignments.RemoveRange(ownOnKept);
        _db.ShiftInstances.RemoveRange(removable);

        _logger.LogInformation(
            "Kept {KeptCount} of {Count} ShiftInstances: they still carry other desks' ShiftAssignments, which are not in this desk's archive. Only this desk's {OwnCount} ShiftAssignments on them are marked for deletion",
            keptSet.Count, instances.Count, ownOnKept.Count);

        return (removable.Count, keptSet.Count, dependentSwaps);
    }

    /// <summary>
    /// C28 (open-items C28, owner-approved 2026-12-14): deletes this desk's swap requests that point at a ShiftAssignment
    /// the purge is about to delete, and flushes every pending swap-request delete to the database before any instance
    /// or assignment goes. Returns how many swap requests it added (the ones the swap step already marked are not counted).
    ///
    /// SwapRequest has two references into ShiftAssignment. FromAssignmentId is ON DELETE CASCADE; ToAssignmentId is
    /// optional and has NO cascade, so the database refuses to delete an assignment a swap still takes as its target
    /// ("FOREIGN KEY constraint failed": the whole purge rolled back). The swap step only picks swap requests whose FROM
    /// assignment is on an old shift, so a swap from a kept shift to a purged one was missed. And a swap that the swap step
    /// did pick could still fail: EF does not know SwapRequest depends on ShiftInstance (the assignments between them go
    /// by the database cascade, untracked), so in one batch the instance delete can run first, the cascade removes the
    /// swap row, and EF's own DELETE of that row affects 0 rows (DbUpdateConcurrencyException).
    ///
    /// A swap request that points at a purged assignment can never be carried out, and nothing references a swap request,
    /// so it is deleted (not detached: dropping the TO side would turn a swap into a different, open request). The flush
    /// puts every swap delete before the instance and assignment deletes that the caller marks next, inside the same
    /// transaction: a failed purge still rolls all of it back.
    ///
    /// The deleted assignments are every assignment on a removed instance (all of them this desk's: an instance with any
    /// other desk's assignment is kept, C19-1) plus this desk's own assignments on a kept instance. Swap requests are
    /// read through the tenant filter and CompanyId = this desk; the app only creates a swap between assignments of the
    /// swap's own desk.
    /// </summary>
    private async Task<int> RemoveSwapRequestsOfDeletedAssignmentsAsync(List<int> removedInstanceIds, List<int> ownKeptAssignmentIds, int companyId)
    {
        var dependents = (await _db.SwapRequests
                .Where(sr => sr.CompanyId == companyId &&
                             (removedInstanceIds.Contains(sr.FromAssignment!.ShiftInstanceId) ||
                              (sr.ToAssignment != null && removedInstanceIds.Contains(sr.ToAssignment.ShiftInstanceId)) ||
                              ownKeptAssignmentIds.Contains(sr.FromAssignmentId) ||
                              (sr.ToAssignmentId != null && ownKeptAssignmentIds.Contains(sr.ToAssignmentId.Value))))
                .ToListAsync())
            // A swap the swap step already marked comes back as the same tracked instance: it is not new work.
            .Where(sr => _db.Entry(sr).State != EntityState.Deleted)
            .ToList();

        _db.SwapRequests.RemoveRange(dependents);

        // Flush now: the swap deletes (the swap step's and these) must reach the database before the instance and
        // assignment deletes marked next. Still inside the caller's transaction.
        await _db.SaveChangesAsync();

        if (dependents.Count > 0)
        {
            LogDependentSwapRequestsDeleted(_logger, dependents.Count);
        }

        return dependents.Count;
    }

    [LoggerMessage(EventId = 19500, Level = LogLevel.Information,
        Message = "Deleted {Count} SwapRequests that pointed at ShiftAssignments this purge deletes")]
    private static partial void LogDependentSwapRequestsDeleted(ILogger logger, int count);

    private async Task<int> DeleteChoresAsync(int companyId, DateOnly cutoffDate)
    {
        var choresToDelete = await _db.Chores
            .Where(c => c.CompanyId == companyId && c.Date < cutoffDate)
            .ToListAsync();

        _db.Chores.RemoveRange(choresToDelete);

        _logger.LogInformation("Marked {Count} Chores for deletion", choresToDelete.Count);
        return choresToDelete.Count;
    }

    private async Task<int> DeleteOnDutyAsync(int companyId, int currentUserId, DateOnly cutoffDate, bool hardDelete)
    {
        // OnDuty is GLOBAL table - must scope by UserId IN companyUserIds
        var companyUserIds = await _db.Users
            .Where(u => u.CompanyId == companyId)
            .Select(u => u.Id)
            .ToListAsync();

        var onDutyToDelete = await _db.OnDuties
            .Where(od => companyUserIds.Contains(od.UserId) && od.Date < cutoffDate)
            .ToListAsync();

        if (hardDelete)
        {
            _db.OnDuties.RemoveRange(onDutyToDelete);
            _logger.LogInformation("Marked {Count} OnDuty records for HARD deletion", onDutyToDelete.Count);
        }
        else
        {
            // Soft delete
            foreach (var od in onDutyToDelete)
            {
                od.CanceledAt = DateTime.UtcNow;
                od.CanceledBy = currentUserId;
            }
            _logger.LogInformation("Marked {Count} OnDuty records for SOFT deletion", onDutyToDelete.Count);
        }

        return onDutyToDelete.Count;
    }

    #endregion

    #region Helper Methods

    /// <summary>
    /// Create pre-purge database backup.
    ///
    /// C22 (R108): the backup is taken with SQLite itself (<c>VACUUM INTO</c>, the same online mechanism
    /// <c>DatabaseBackupService</c>, the Owner Backup page and the deployment export use), never by copying the
    /// database file. The application holds the database open read-write, so a file copy opened with
    /// <c>FileShare.Read</c> throws a sharing violation, and even a copy that succeeded would miss committed pages that
    /// still live only in the -wal file. <c>VACUUM INTO</c> reads one consistent snapshot through its own connection
    /// (committed data only, writers are not blocked) and, like the <c>FileMode.CreateNew</c> it replaces, refuses to
    /// write into an existing non-empty file, so an earlier backup is never overwritten.
    ///
    /// Any failure - missing database, unreadable source, backup file already there, SQLite error - is wrapped in an
    /// <see cref="InvalidOperationException"/> and aborts the purge, exactly as before.
    ///
    /// PT-29 (R171): the finished copy is then zipped (<c>pre_purge_{timestamp}.db.zip</c>; the uncompressed file is deleted once
    /// the zip verified) and only the last three pre-purge copies are kept (<c>Backup:Retention:Safety</c>). A copy that cannot
    /// be zipped stays as the uncompressed <c>.db</c>: it is a complete backup, so the purge goes on. The returned path is
    /// whichever file is on disk.
    /// </summary>
    /// <param name="backupsDir">Test seam. Production passes nothing: the folder is the configured <c>Backup:Directory</c> (default <c>Backups</c> under the current directory), the one the Owner Backup page lists.</param>
    internal async Task<string> CreatePrePurgeBackupAsync(string? backupsDir = null)
    {
        try
        {
            var builder = new SqliteConnectionStringBuilder(_configuration.GetConnectionString("Default") ?? string.Empty);
            var dbPath = builder.DataSource;
            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
            {
                throw new FileNotFoundException("Database file not found", dbPath);
            }

            backupsDir ??= Path.GetFullPath(_configuration.GetValue<string>("Backup:Directory") ?? "Backups");
            Directory.CreateDirectory(backupsDir);

            // PT-29: a name no file uses yet (time to the millisecond plus a random part): two purges in one second never collide.
            var backupFilePath = BackupFileNames.NewPath(backupsDir, BackupClass.PrePurge, DateTime.Now);

            _logger.LogInformation("Creating pre-purge backup: {BackupPath}", backupFilePath);

            // Same connection settings as the app (path, timeout, ...), but never pooled: a pooled connection would
            // keep a second handle on the live database open after this method returns.
            builder.Pooling = false;
            using (var conn = new SqliteConnection(builder.ConnectionString))
            {
                await conn.OpenAsync();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "VACUUM INTO @backupPath;";
                cmd.Parameters.AddWithValue("@backupPath", Path.GetFullPath(backupFilePath));
                await Task.Run(() => cmd.ExecuteNonQuery());
            }

            _logger.LogInformation("Pre-purge backup created successfully");

            // Never throws: a zip that fails leaves this uncompressed copy, which is a complete backup.
            var finalized = await BackupFinalizer.ZipAndPruneAsync(backupFilePath, BackupRetentionOptions.From(_configuration), _logger);
            return finalized.FinalPath;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create pre-purge backup");
            throw new InvalidOperationException("Failed to create pre-purge backup. Purge aborted.", ex);
        }
    }

    /// <summary>
    /// Get current database file size
    /// </summary>
    private async Task<long> GetDatabaseSizeAsync()
    {
        try
        {
            var dbPath = _configuration.GetConnectionString("Default")?.Replace("Data Source=", "").Trim();
            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
            {
                return 0;
            }

            return await Task.Run(() =>
            {
                var fileInfo = new FileInfo(dbPath);
                return fileInfo.Length;
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to get database size");
            return 0;
        }
    }

    /// <summary>
    /// Get current user ID from HTTP context
    /// </summary>
    private int GetCurrentUserId()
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

    #endregion
}
