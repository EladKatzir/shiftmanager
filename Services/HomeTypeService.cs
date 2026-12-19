using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Services.Audit;
using ShiftManager.Models;

namespace ShiftManager.Services;

// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — scoped by explicit moleculeId/homeTypeId;
// called only from authorized admin endpoints with ManageHomeTypes grant
public class HomeTypeService : IHomeTypeService
{
    private readonly AppDbContext _db;
    private readonly ILogger<HomeTypeService> _logger;
    private readonly IShiftBroadcaster? _shiftBroadcaster;
    private readonly IAuditBulkScope? _bulkScope;

    public HomeTypeService(
        AppDbContext db,
        ILogger<HomeTypeService> logger,
        IShiftBroadcaster? shiftBroadcaster = null,
        IAuditBulkScope? bulkScope = null)
    {
        _shiftBroadcaster = shiftBroadcaster;
        _bulkScope = bulkScope;
        _db = db;
        _logger = logger;
    }

    public async Task<List<HomeTypeDto>> GetHomeTypesAsync(int moleculeId)
    {
        var homeTypes = await _db.HomeTypes
            .IgnoreQueryFilters()
            .Where(ht => ht.MoleculeId == moleculeId)
            .OrderBy(ht => ht.Name)
            .ToListAsync();

        var htIds = homeTypes.Select(ht => ht.Id).ToList();
        var userCounts = await _db.Users
            .IgnoreQueryFilters()
            .Where(u => u.HomeTypeId.HasValue && htIds.Contains(u.HomeTypeId.Value))
            .GroupBy(u => u.HomeTypeId!.Value)
            .Select(g => new { HomeTypeId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.HomeTypeId, g => g.Count);

        return homeTypes.Select(ht =>
        {
            var rule = DeserializeRule(ht.DerivedRule);
            var cycleDesc = rule != null
                ? $"{rule.CycleWeeks}-week cycle, {string.Join("/", rule.HomeDays.Select(d => d.ToString()[..3]))}"
                : "Custom pattern";

            return new HomeTypeDto(
                ht.Id, ht.Name, ht.NameHe, ht.MoleculeId,
                userCounts.GetValueOrDefault(ht.Id, 0),
                cycleDesc, ht.IsActive,
                rule?.CycleWeeks, rule?.HomeDays.OrderBy(d => (int)d).ToList(), rule?.WeekOffsets.OrderBy(w => w).ToList(), rule?.Anchor);
        }).ToList();
    }

    public async Task<HomeType?> GetHomeTypeAsync(int id)
    {
        return await _db.HomeTypes
            .IgnoreQueryFilters()
            .Include(ht => ht.Molecule)
            .FirstOrDefaultAsync(ht => ht.Id == id);
    }

    public async Task<HomeType> CreateHomeTypeAsync(HomeType homeType)
    {
        _db.HomeTypes.Add(homeType);
        await _db.SaveChangesAsync();
        return homeType;
    }

    public async Task<bool> UpdateHomeTypeAsync(HomeType homeType)
    {
        _db.HomeTypes.Update(homeType);
        return await _db.SaveChangesAsync() > 0;
    }

    public async Task<bool> DeleteHomeTypeAsync(int id)
    {
        var ht = await _db.HomeTypes.IgnoreQueryFilters().FirstOrDefaultAsync(h => h.Id == id);
        if (ht == null) return false;

        // Unassign all users first
        var users = await _db.Users.IgnoreQueryFilters().Where(u => u.HomeTypeId == id).ToListAsync();
        foreach (var u in users)
            u.HomeTypeId = null;

        _db.HomeTypes.Remove(ht);
        var deleted = await _db.SaveChangesAsync() > 0;

        // The rotation is gone: take its generated days off the calendar (manual rows stay).
        if (deleted && users.Count > 0)
            await SyncUsersAsync(users.Select(u => u.Id).ToList(), 0, DateOnly.FromDateTime(DateTime.Today));
        return deleted;
    }

    /// <summary>
    /// Derives a recurrence rule from an array of painted dates.
    /// Detects weekly pattern (which days of the week) and cycle length.
    /// </summary>
    public DerivedRotationRule? DeriveRuleFromPattern(List<DateOnly> paintedDates)
    {
        if (paintedDates.Count == 0) return null;

        var sorted = paintedDates.OrderBy(d => d).ToList();
        var firstDate = sorted[0];

        // Detect which days of the week are home days
        var homeDays = sorted.Select(d => d.DayOfWeek).Distinct().OrderBy(d => d).ToList();

        // Determine which weeks (0-based from first date's week) have home days
        var firstMonday = firstDate.AddDays(-(((int)firstDate.DayOfWeek + 6) % 7));
        var weekIndices = sorted
            .Select(d => (d.DayNumber - firstMonday.DayNumber) / 7)
            .Distinct()
            .OrderBy(w => w)
            .ToList();

        if (weekIndices.Count == 0) return null;

        // Detect cycle length from gaps between home weeks
        int cycleWeeks;
        if (weekIndices.Count == 1)
        {
            // Only one week painted — assume 4-week cycle (monthly)
            cycleWeeks = 4;
        }
        else
        {
            // Compute the gap pattern
            var gaps = new List<int>();
            for (int i = 1; i < weekIndices.Count; i++)
                gaps.Add(weekIndices[i] - weekIndices[i - 1]);

            // If all gaps are equal, cycle = gap
            // If gaps vary, cycle = total span + gap from last to next occurrence
            if (gaps.Distinct().Count() == 1)
            {
                cycleWeeks = gaps[0];
            }
            else
            {
                // Complex pattern: total span
                cycleWeeks = weekIndices.Last() + 1;
            }
        }

        // Normalize week offsets within the cycle
        var weekOffsets = weekIndices.Select(w => w % cycleWeeks).Distinct().OrderBy(w => w).ToList();

        // Compute anchor as the Monday of the earliest painted date
        var earliest = paintedDates.Min();
        var anchor = earliest.AddDays(-(((int)earliest.DayOfWeek + 6) % 7));

        return new DerivedRotationRule(cycleWeeks, homeDays, weekOffsets, anchor, null, null);
    }

    public async Task<List<AppUser>> GetUsersForHomeTypeAsync(int homeTypeId)
    {
        return await _db.Users
            .IgnoreQueryFilters()
            .Where(u => u.HomeTypeId == homeTypeId && u.IsActive)
            .OrderBy(u => u.DisplayName)
            .ToListAsync();
    }

    public async Task<int[]> AssignUsersAsync(int homeTypeId, List<int> userIds)
    {
        // Load the HomeType to get its MoleculeId for scope validation
        var homeType = await _db.HomeTypes
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(ht => ht.Id == homeTypeId);

        if (homeType == null)
        {
            _logger.LogWarning("AssignUsersAsync: HomeType {HomeTypeId} not found", homeTypeId);
            return Array.Empty<int>();
        }

        // Load the molecule's company IDs for scope check
        var moleculeCompanyIds = await _db.Companies
            .IgnoreQueryFilters()
            .Where(c => c.MoleculeId == homeType.MoleculeId)
            .Select(c => c.Id)
            .ToHashSetAsync();

        // Filter userIds to only those whose CompanyId is within the molecule
        var users = await _db.Users
            .IgnoreQueryFilters()
            .Where(u => userIds.Contains(u.Id))
            .ToListAsync();

        var filteredUsers = users.Where(u => moleculeCompanyIds.Contains(u.CompanyId)).ToList();
        var excludedCount = users.Count - filteredUsers.Count;
        if (excludedCount > 0)
        {
            _logger.LogWarning("AssignUsersAsync: Excluded {Count} users not in molecule {MoleculeId} for HomeType {HomeTypeId}",
                excludedCount, homeType.MoleculeId, homeTypeId);
        }

        foreach (var user in filteredUsers)
            user.HomeTypeId = homeTypeId;

        await _db.SaveChangesAsync();

        var assignedIds = filteredUsers.Select(u => u.Id).ToArray();
        if (assignedIds.Length > 0)
            await SyncUsersAsync(assignedIds, 0, DateOnly.FromDateTime(DateTime.Today));
        return assignedIds;
    }

    public async Task UnassignUserAsync(int homeTypeId, int userId)
    {
        var user = await _db.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == userId && u.HomeTypeId == homeTypeId);

        if (user != null)
        {
            user.HomeTypeId = null;
            await _db.SaveChangesAsync();
            await SyncUsersAsync(new List<int> { user.Id }, 0, DateOnly.FromDateTime(DateTime.Today));
        }
    }

    /// <summary>
    /// Generates HOME ShiftAssignments for users based on the HomeType pattern.
    /// Uses AddRange + single SaveChangesAsync inside a transaction for bulk performance.
    /// </summary>
    public async Task<GenerationResult> GenerateHomeShiftsAsync(
        int homeTypeId,
        DateOnly startDate,
        DateOnly endDate,
        List<int> userIds,
        int createdByUserId,
        RegenerationMode mode = RegenerationMode.KeepManualChanges)
    {
        var homeType = await GetHomeTypeAsync(homeTypeId);
        if (homeType == null)
            return new GenerationResult(0, 0, new List<GenerationConflict> { new(default, 0, "", "HomeType not found") });

        // Ensure all three HOME ShiftType variants exist in this molecule.
        // HOME (full day) is used for rotation generation here; HOME_PM and HOME_AM are
        // pre-seeded so the materialiser (Task 15+) can use them without re-creating.
        var homeShiftType = await EnsureHomeShiftTypeAsync(homeType.MoleculeId,
            ShiftType.KEY_HOME, new TimeOnly(0, 0), new TimeOnly(23, 59), "Home", "בית");
        await EnsureHomeShiftTypeAsync(homeType.MoleculeId,
            ShiftType.KEY_HOME_PM, new TimeOnly(16, 0), new TimeOnly(23, 59), "After", "אפטר");
        await EnsureHomeShiftTypeAsync(homeType.MoleculeId,
            ShiftType.KEY_HOME_AM, new TimeOnly(0, 0), new TimeOnly(13, 0), "After", "אפטר");

        // PT-26 (B3): the rotation generator writes instances and a HOME row per person and day in a few saves: the automatic capture counts
        // them and the count is dropped (suppress-only). The scope lives HERE, not in the callers: the vacation materialiser reaches this
        // method through RestoreRotationHomeAsync, and every caller must be covered. It is opened AFTER the shift types above: creating a
        // shift type is a real change that keeps its automatic row. And it is not opened when the caller left unsaved changes in the context
        // (the first save below would also save them): see AuditBulkScopeExtensions.BeginSuppressingIfClean.
        await using var suppressCapture = _bulkScope.BeginSuppressingIfClean(_db, _logger, "HomeType", homeTypeId, "Generated HOME shifts");

        // Determine home dates from pattern or derived rule
        var homeDates = GetHomeDatesForRange(homeType, startDate, endDate, userIds);

        // Load per-user overrides
        var overrides = await _db.HomeTypeOverrides
            .IgnoreQueryFilters()
            .Where(o => o.HomeTypeId == homeTypeId && userIds.Contains(o.UserId))
            .ToDictionaryAsync(o => o.UserId);

        // Handle re-generation mode
        if (mode == RegenerationMode.OverwriteAll)
        {
            // Remove existing HOME-family assignments in range (HOME, HOME_PM, HOME_AM). The rows that come from an approved
            // vacation / After request (SourceTimeOffRequestId) are the request's own calendar days, not rotation days: they stay.
            var existingHomeAssignments = await _db.ShiftAssignments
                .IgnoreQueryFilters()
                .Where(sa => sa.UserId.HasValue && userIds.Contains(sa.UserId.Value)
                    && sa.SourceTimeOffRequestId == null
                    && (sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME
                     || sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME_PM
                     || sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME_AM)
                    && sa.ShiftInstance.WorkDate >= startDate
                    && sa.ShiftInstance.WorkDate <= endDate)
                .ToListAsync();
            _db.ShiftAssignments.RemoveRange(existingHomeAssignments);
        }

        // Pre-load existing assignments and chores for conflict detection
        var existingShifts = await _db.ShiftAssignments
            .IgnoreQueryFilters()
            .Where(sa => sa.UserId.HasValue && userIds.Contains(sa.UserId.Value)
                && sa.ShiftInstance.ShiftType.Key != ShiftType.KEY_OFFLINE
                && sa.ShiftInstance.WorkDate >= startDate
                && sa.ShiftInstance.WorkDate <= endDate)
            .Select(sa => new { sa.UserId, sa.ShiftInstance.WorkDate, IsHome = sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME
                                                                                  || sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME_PM
                                                                                  || sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME_AM })
            .ToListAsync();

        var existingChores = await _db.Chores
            .IgnoreQueryFilters()
            .Where(c => userIds.Contains(c.UserId)
                && c.Date >= startDate && c.Date <= endDate && c.CanceledAt == null)
            .Select(c => new { c.UserId, c.Date })
            .ToListAsync();

        var shiftLookup = existingShifts.ToLookup(s => (s.UserId, s.WorkDate));
        var choreLookup = existingChores.ToLookup(c => (c.UserId, c.Date));

        // Load user info for conflict reporting and per-user CompanyId
        var userInfo = await _db.Users
            .IgnoreQueryFilters()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new { u.DisplayName, u.CompanyId });

        // Collect ALL unique dates needed across all users for batch instance creation
        var allNeededDates = new HashSet<DateOnly>();
        var perUserDates = new Dictionary<int, List<DateOnly>>();
        foreach (var userId in userIds)
        {
            var userDates = overrides.TryGetValue(userId, out var ov)
                ? DeserializeDates(ov.OverridePatternJson)
                    .Where(d => d >= startDate && d <= endDate).ToList()
                : homeDates;
            perUserDates[userId] = userDates;
            foreach (var d in userDates)
                allNeededDates.Add(d);
        }

        // Batch-load existing ShiftInstances for the HOME ShiftType in the date range (single query)
        // (two instances on one date would make a plain ToDictionary throw on every assign, edit and daily top-up: take the oldest)
        var existingInstances = (await _db.ShiftInstances
                .IgnoreQueryFilters()
                .Where(si => si.ShiftTypeId == homeShiftType.Id
                    && si.WorkDate >= startDate && si.WorkDate <= endDate)
                .ToListAsync())
            .GroupBy(si => si.WorkDate)
            .ToDictionary(g => g.Key, g => g.OrderBy(si => si.Id).First());

        // Create all missing ShiftInstances in a single batch
        var missingDates = allNeededDates.Where(d => !existingInstances.ContainsKey(d)).ToList();
        if (missingDates.Count > 0)
        {
            var newInstances = missingDates.Select(date => new ShiftInstance
            {
                ShiftTypeId = homeShiftType.Id,
                CompanyId = homeShiftType.GetEffectiveCompanyId(homeType.CompanyId),
                WorkDate = date,
                StaffingRequired = 99 // HOME has no capacity limit
            }).ToList();

            _db.ShiftInstances.AddRange(newInstances);
            await _db.SaveChangesAsync();

            // Add newly created instances to the cache
            foreach (var inst in newInstances)
                existingInstances[inst.WorkDate] = inst;
        }

        var conflicts = new List<GenerationConflict>();
        var newAssignments = new List<ShiftAssignment>();
        int created = 0, skipped = 0;

        // Transaction-aware: if the caller already opened a transaction (e.g.
        // VacationApprovalService.UpdateRequestDatesAsync -> HomeMaterialiserService.RestoreRotationHomeAsync),
        // participate in it rather than opening a nested one — SQLite/EF throws "connection is already in a
        // transaction" on a nested BeginTransaction. We commit/rollback only the transaction we own; when the
        // caller owns it, our SaveChanges enlist in their transaction and they commit/rollback.
        var ownsTransaction = _db.Database.CurrentTransaction == null;
        await using var transaction = ownsTransaction ? await _db.Database.BeginTransactionAsync() : null;
        try
        {
            foreach (var userId in userIds)
            {
                var userDates = perUserDates[userId];

                foreach (var date in userDates)
                {
                    var existing = shiftLookup[(userId, date)];
                    var hasChore = choreLookup[(userId, date)].Any();

                    // Skip if HOME already exists (KeepManualChanges mode)
                    if (mode == RegenerationMode.KeepManualChanges && existing.Any(s => s.IsHome))
                    {
                        skipped++;
                        continue;
                    }

                    // Check for conflicts with real shifts
                    if (existing.Any(s => !s.IsHome))
                    {
                        conflicts.Add(new GenerationConflict(date, userId,
                            userInfo.TryGetValue(userId, out var ui) ? ui.DisplayName : $"#{userId}",
                            "Has shift assignment"));
                        skipped++;
                        continue;
                    }

                    if (hasChore)
                    {
                        conflicts.Add(new GenerationConflict(date, userId,
                            userInfo.TryGetValue(userId, out var ui) ? ui.DisplayName : $"#{userId}",
                            "Has chore"));
                        skipped++;
                        continue;
                    }

                    // Look up pre-cached ShiftInstance (batch-loaded above)
                    var instance = existingInstances[date];

                    newAssignments.Add(new ShiftAssignment
                    {
                        ShiftInstanceId = instance.Id,
                        UserId = userId,
                        CompanyId = userInfo.TryGetValue(userId, out var assignUi) ? assignUi.CompanyId : homeType.CompanyId,
                        GeneratedByHomeTypeId = homeTypeId,
                        CreatedAt = DateTime.UtcNow
                    });
                    created++;
                }
            }

            if (newAssignments.Count > 0)
            {
                _db.ShiftAssignments.AddRange(newAssignments);
                await _db.SaveChangesAsync();
            }

            if (ownsTransaction) await transaction!.CommitAsync();
        }
        catch (Exception ex)
        {
            if (ownsTransaction) await transaction!.RollbackAsync();
            _logger.LogError(ex, "Failed to generate HOME shifts for HomeType {HomeTypeId}", homeTypeId);
            throw;
        }

        _logger.LogInformation("Generated {Created} HOME shifts for HomeType {HomeTypeId}, skipped {Skipped}, conflicts {Conflicts}",
            created, homeTypeId, skipped, conflicts.Count);

        // FX-2 round 2: the "ShiftsUpdated" event this used to send to EVERY connected client (Clients.All) had no listener in
        // any page or script, so it is removed; the peers' calendars are told below through the scoped broadcaster.

        // FX-2: the shared HOME shift type of this molecule changed (rows added, or replaced in OverwriteAll mode) - tell the
        // peers' open Shifts calendars of THAT molecule (best effort, never throws). Inside a caller's transaction
        // (the vacation materialiser's) the caller announces after its own commit.
        if (_shiftBroadcaster is not null && (created > 0 || mode == RegenerationMode.OverwriteAll)
            && _db.Database.CurrentTransaction is null)
            await _shiftBroadcaster.NotifyShiftTypeAsync(homeShiftType.Id, ShiftChange.Updated);

        return new GenerationResult(created, skipped, conflicts);
    }

    public async Task SaveUserOverrideAsync(int homeTypeId, int userId, List<DateOnly> overrideDates, int createdByUserId)
    {
        var existing = await _db.HomeTypeOverrides
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(o => o.HomeTypeId == homeTypeId && o.UserId == userId);

        var json = JsonSerializer.Serialize(overrideDates.Select(d => d.ToString("yyyy-MM-dd")));

        if (existing != null)
        {
            existing.OverridePatternJson = json;
            existing.CreatedAt = DateTime.UtcNow;
            existing.CreatedBy = createdByUserId;
        }
        else
        {
            var user = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == userId);
            _db.HomeTypeOverrides.Add(new HomeTypeOverride
            {
                HomeTypeId = homeTypeId,
                UserId = userId,
                CompanyId = user?.CompanyId ?? 0,
                OverridePatternJson = json,
                CreatedBy = createdByUserId
            });
        }

        await _db.SaveChangesAsync();
    }

    public async Task<List<DateOnly>> GetUserOverrideDatesAsync(int homeTypeId, int userId)
    {
        var ov = await _db.HomeTypeOverrides
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(o => o.HomeTypeId == homeTypeId && o.UserId == userId);

        return ov != null ? DeserializeDates(ov.OverridePatternJson) : new List<DateOnly>();
    }

    // --- Rotation sync ---

    /// <summary>How far ahead the generated HOME rows reach (the daily top-up keeps this window full).</summary>
    public const int HorizonMonths = 4;

    private static bool IsHomeFamilyKey(string? key)
        => key == ShiftType.KEY_HOME || key == ShiftType.KEY_HOME_PM || key == ShiftType.KEY_HOME_AM;

    public async Task<int> RemoveGeneratedHomeAsync(int userId, DateOnly fromDate)
    {
        var rows = await _db.ShiftAssignments
            .IgnoreQueryFilters()
            .Where(sa => sa.UserId == userId
                && sa.GeneratedByHomeTypeId != null
                && sa.SourceTimeOffRequestId == null
                && sa.ShiftInstance.WorkDate >= fromDate
                && (sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME
                    || sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME_PM
                    || sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME_AM))
            .ToListAsync();
        if (rows.Count == 0) return 0;

        // A generated day somebody wrote a note on is theirs now: keep it, as a manual row.
        var annotated = rows.Where(r => !string.IsNullOrWhiteSpace(r.Note)).ToList();
        foreach (var row in annotated)
            row.GeneratedByHomeTypeId = null;
        var doomed = rows.Except(annotated).ToList();
        _db.ShiftAssignments.RemoveRange(doomed);
        await _db.SaveChangesAsync();
        return doomed.Count;
    }

    public async Task<HomeSyncResult> SyncUserHomeAsync(int userId, int actingUserId, DateOnly? fromDate = null)
        => await SyncUsersAsync(new List<int> { userId }, actingUserId, fromDate ?? DateOnly.FromDateTime(DateTime.Today));

    public async Task<HomeSyncResult> SyncHomeTypeUsersAsync(int homeTypeId, int actingUserId)
    {
        var userIds = await _db.Users
            .IgnoreQueryFilters()
            .Where(u => u.HomeTypeId == homeTypeId && u.IsActive)
            .Select(u => u.Id)
            .ToListAsync();
        if (userIds.Count == 0)
            return new HomeSyncResult(0, 0, 0, new List<GenerationConflict>());
        return await SyncUsersAsync(userIds, actingUserId, DateOnly.FromDateTime(DateTime.Today));
    }

    public async Task AnnounceHomeTypeChangeAsync(int homeTypeId)
    {
        // SECURITY-AUDITED: SAFE - reads only the desk (company) ids of the rotation's active people, to tell their open calendars; the home type id
        // is the one the page handler already checked against the caller's ManageHomeTypes scope, and nothing read here reaches the caller.
        var users = await _db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.HomeTypeId == homeTypeId && u.IsActive)
            .ToListAsync();
        if (users.Count == 0)
            return;
        await AnnounceAsync(users, DateOnly.FromDateTime(DateTime.Today));
    }

    /// <summary>
    /// The one sync path: per user remove the generated rows from <paramref name="from"/> on, then (per rotation) generate the rotation
    /// the user has now for [from, today + HorizonMonths], keeping every manual row. Participates in the caller's transaction when there
    /// is one (and then leaves the announcing to the caller); otherwise owns one and announces after the commit.
    /// </summary>
    private async Task<HomeSyncResult> SyncUsersAsync(IReadOnlyCollection<int> userIds, int actingUserId, DateOnly from)
    {
        // PT-26 (B3, combined merge): everything this sync saves is DERIVED work (the generated HOME rows, their removal, and the bookkeeping that tracks
        // them: HomeGeneratedThrough, LastGeneratedAt). One suppress-only scope for the whole sync: this is the single path behind SyncUserHome,
        // SyncHomeTypeUsers, DeleteHomeType, AssignUsers and UnassignUser, and a rename re-sync would otherwise write up to 199 automatic rows per person.
        // The hand-written row of each trigger (home type edited / activated / deleted / people assigned or unassigned / override saved / calendars
        // updated) is written by the page. Declared BEFORE the transaction so it closes after it; not opened when the caller left unsaved changes.
        await using var suppressCapture = _bulkScope.BeginSuppressingIfClean(_db, _logger, "HomeType", null, "Synced HOME rotation rows");

        var ids = userIds.Distinct().ToList();
        var users = await _db.Users.IgnoreQueryFilters().Where(u => ids.Contains(u.Id)).ToListAsync();
        if (users.Count == 0)
            return new HomeSyncResult(0, 0, 0, new List<GenerationConflict>());

        var today = DateOnly.FromDateTime(DateTime.Today);
        var horizonEnd = today.AddMonths(HorizonMonths);
        var companyMolecule = await MoleculeByCompanyAsync(users.Select(u => u.CompanyId).Distinct().ToList());
        var homeTypes = await EffectiveHomeTypesAsync(users, companyMolecule);

        int removed = 0, created = 0, skipped = 0;
        var conflicts = new List<GenerationConflict>();

        var ownsTransaction = _db.Database.CurrentTransaction == null;
        await using var transaction = ownsTransaction ? await _db.Database.BeginTransactionAsync() : null;
        try
        {
            foreach (var user in users)
                removed += await RemoveGeneratedHomeAsync(user.Id, from);

            foreach (var group in users.Where(u => OnTheirOwnRotation(u, homeTypes, companyMolecule))
                         .GroupBy(u => u.HomeTypeId!.Value))
            {
                if (from <= horizonEnd)
                {
                    var result = await GenerateHomeShiftsAsync(group.Key, from, horizonEnd,
                        group.Select(u => u.Id).ToList(), actingUserId, RegenerationMode.KeepManualChanges);
                    created += result.Created;
                    skipped += result.Skipped;
                    conflicts.AddRange(result.Conflicts);
                }

                foreach (var user in group)
                    user.HomeGeneratedThrough = horizonEnd;

                // The rotation is now in line with its rule: this clears the "regenerate" banner of the admin page.
                var ht = await _db.HomeTypes.IgnoreQueryFilters().FirstAsync(h => h.Id == group.Key);
                ht.LastGeneratedAt = DateTime.UtcNow;
            }

            foreach (var user in users.Where(u => !OnTheirOwnRotation(u, homeTypes, companyMolecule)))
                user.HomeGeneratedThrough = null;

            await _db.SaveChangesAsync();
            if (ownsTransaction) await transaction!.CommitAsync();
        }
        catch (Exception ex)
        {
            if (ownsTransaction) await transaction!.RollbackAsync();
            _logger.LogError(ex, "Home rotation sync failed for {Count} user(s)", users.Count);
            throw;
        }

        if (ownsTransaction)
            await AnnounceAsync(users, from);

        return new HomeSyncResult(removed, created, skipped, conflicts);
    }

    public async Task<int> TopUpHorizonAsync(DateOnly today)
    {
        var end = today.AddMonths(HorizonMonths);
        var users = await _db.Users.IgnoreQueryFilters()
            .Where(u => u.IsActive && u.HomeTypeId != null)
            .ToListAsync();
        if (users.Count == 0) return 0;

        var companyMolecule = await MoleculeByCompanyAsync(users.Select(u => u.CompanyId).Distinct().ToList());
        var homeTypes = await EffectiveHomeTypesAsync(users, companyMolecule);

        var due = users
            .Where(u => OnTheirOwnRotation(u, homeTypes, companyMolecule))
            .Select(u => new
            {
                User = u,
                Start = u.HomeGeneratedThrough.HasValue && u.HomeGeneratedThrough.Value >= today
                    ? u.HomeGeneratedThrough.Value.AddDays(1)
                    : today
            })
            .Where(x => x.Start <= end)
            .GroupBy(x => (x.User.HomeTypeId!.Value, x.Start))
            .ToList();

        var total = 0;
        var touched = new List<AppUser>();
        foreach (var group in due)
        {
            try
            {
                var members = group.Select(x => x.User).ToList();
                var result = await GenerateHomeShiftsAsync(group.Key.Item1, group.Key.Item2, end,
                    members.Select(u => u.Id).ToList(), 0, RegenerationMode.KeepManualChanges);
                // Written straight to the table, not through tracked entities: after an earlier group failed the change tracker was
                // cleared, and a tracked save of the detached users of THIS group would have written nothing (the horizon of every
                // group after a failure was lost, so its manually deleted days came back on the next run).
                var memberIds = members.Select(u => u.Id).ToList();
                // SECURITY-AUDITED: SAFE - system bookkeeping of the users this very run just generated for (explicit ids); there is no request user.
                await _db.Users.IgnoreQueryFilters()
                    .Where(u => memberIds.Contains(u.Id))
                    .ExecuteUpdateAsync(set => set.SetProperty(u => u.HomeGeneratedThrough, end));
                total += result.Created;
                if (result.Created > 0) touched.AddRange(members);
            }
            catch (Exception ex)
            {
                // one rotation failing must not stop the others; its users are picked up again by the next run
                _logger.LogError(ex, "Home rotation top-up failed for HomeType {HomeTypeId}", group.Key.Item1);
                _db.ChangeTracker.Clear();
            }
        }

        if (touched.Count > 0)
            await AnnounceAsync(touched, today, personally: false);
        return total;
    }

    /// <summary>The rotations that count: they exist, are active and belong to the molecule of the user's desk.</summary>
    private async Task<Dictionary<int, HomeType>> EffectiveHomeTypesAsync(IReadOnlyCollection<AppUser> users, Dictionary<int, int?> companyMolecule)
    {
        var typeIds = users.Where(u => u.HomeTypeId.HasValue).Select(u => u.HomeTypeId!.Value).Distinct().ToList();
        if (typeIds.Count == 0) return new Dictionary<int, HomeType>();

        var types = await _db.HomeTypes.IgnoreQueryFilters()
            .Where(h => typeIds.Contains(h.Id) && h.IsActive)
            .ToDictionaryAsync(h => h.Id);

        // a rotation of another molecule is not this user's rotation (it could never have been generated for them)
        var wrongMolecule = types.Values
            .Where(h => !users.Any(u => u.HomeTypeId == h.Id && companyMolecule.GetValueOrDefault(u.CompanyId) == h.MoleculeId))
            .Select(h => h.Id).ToList();
        foreach (var id in wrongMolecule) types.Remove(id);
        return types;
    }

    /// <summary>
    /// Whether this person's hometype counts FOR THEM: it is one of <paramref name="homeTypes"/> (it exists and is active) and belongs to the
    /// molecule of THEIR desk. <see cref="EffectiveHomeTypesAsync"/> keeps a rotation when any user on it fits; this is the per-person
    /// check, so a user whose primary desk moved to another molecule never gets rows from the rotation they were left on.
    /// </summary>
    private static bool OnTheirOwnRotation(AppUser user, Dictionary<int, HomeType> homeTypes, Dictionary<int, int?> companyMolecule)
        => user.HomeTypeId.HasValue
           && homeTypes.TryGetValue(user.HomeTypeId.Value, out var homeType)
           && companyMolecule.GetValueOrDefault(user.CompanyId) == homeType.MoleculeId;

    private async Task<Dictionary<int, int?>> MoleculeByCompanyAsync(List<int> companyIds)
        => await _db.Companies.IgnoreQueryFilters()
            .Where(c => companyIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.MoleculeId);

    /// <summary>Tells the open calendars after a commit: the person's own rows (when <paramref name="personally"/>) and ONE refresh
    /// per desk, whatever the number of people. Best effort: a broadcast failure never fails the sync.</summary>
    private async Task AnnounceAsync(IEnumerable<AppUser> users, DateOnly day, bool personally = true)
    {
        if (_shiftBroadcaster is null) return;
        try
        {
            var list = users.ToList();
            if (personally)
                foreach (var user in list)
                    await _shiftBroadcaster.NotifyPersonAsync(user.Id, day, ShiftChange.Updated);
            foreach (var companyId in list.Select(u => u.CompanyId).Distinct())
                await _shiftBroadcaster.NotifyCompanyCalendarsAsync(companyId, ShiftChange.Updated);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Home rotation sync could not announce the change to the open calendars");
        }
    }

    // --- Private helpers ---

    private async Task<ShiftType> EnsureHomeShiftTypeAsync(int moleculeId, string key, TimeOnly start, TimeOnly end, string nameEn, string nameHe)
    {
        var existing = await _db.ShiftTypes
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(st => st.Key == key && st.MoleculeId == moleculeId);
        if (existing != null) return existing;
        var st = new ShiftType
        {
            Key = key,
            MoleculeId = moleculeId,
            Scope = Models.Support.ShiftScope.Molecule,
            Start = start,
            End = end,
            RowColor = "#F8E7B1",
            NameEn = nameEn,
            NameHe = nameHe
        };
        _db.ShiftTypes.Add(st);
        await _db.SaveChangesAsync();
        _logger.LogInformation("Auto-created {Key} ShiftType {Id} for molecule {MoleculeId}", key, st.Id, moleculeId);
        return st;
    }

    private List<DateOnly> GetHomeDatesForRange(HomeType homeType, DateOnly start, DateOnly end, List<int> userIds)
    {
        var rule = DeserializeRule(homeType.DerivedRule);
        if (rule != null)
            return GenerateDatesFromRule(rule, start, end);

        // Fall back to raw painted dates
        return DeserializeDates(homeType.PatternJson)
            .Where(d => d >= start && d <= end)
            .ToList();
    }

    private static List<DateOnly> GenerateDatesFromRule(DerivedRotationRule rule, DateOnly start, DateOnly end)
    {
        var dates = new List<DateOnly>();
        var homeDaySet = rule.HomeDays.ToHashSet();
        var anchorMonday = rule.Anchor;  // pre-normalised to a Monday at save-time (DeriveRuleFromPattern)

        for (var date = start; date <= end; date = date.AddDays(1))
        {
            if (!homeDaySet.Contains(date.DayOfWeek)) continue;

            if (date < anchorMonday) continue;  // before anchor → no rotation

            var weekNum = (date.DayNumber - anchorMonday.DayNumber) / 7;
            var cycleWeek = weekNum % rule.CycleWeeks;
            if (rule.WeekOffsets.Contains(cycleWeek))
                dates.Add(date);
        }

        return dates;
    }

    internal static List<DateOnly> GenerateDatesFromRulePublicForTest(DerivedRotationRule rule, DateOnly start, DateOnly end)
        => GenerateDatesFromRule(rule, start, end);

    private DerivedRotationRule? DeserializeRule(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            var rule = JsonSerializer.Deserialize<DerivedRotationRule>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            // A rule that parsed but is not a rotation (missing lists, a cycle of no weeks) is no rule: generating from it would throw,
            // and the sync now runs on every edit and every day.
            if (rule == null || rule.HomeDays == null || rule.WeekOffsets == null || rule.CycleWeeks < 1)
            {
                _logger.LogWarning("HomeType rule JSON is not a usable rotation: {Json}", json.Substring(0, Math.Min(json.Length, 200)));
                return null;
            }
            return rule;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to deserialize HomeType rule JSON: {Json}", json?.Substring(0, Math.Min(json?.Length ?? 0, 200)));
            return null;
        }
    }

    private List<DateOnly> DeserializeDates(string? json)
    {
        if (string.IsNullOrEmpty(json)) return new();
        try
        {
            var strings = JsonSerializer.Deserialize<List<string>>(json) ?? new();
            return strings
                .Select(s => DateOnly.TryParse(s, out var d) ? d : default)
                .Where(d => d != default)
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to deserialize HomeType dates JSON: {Json}", json?.Substring(0, Math.Min(json?.Length ?? 0, 200)));
            return new();
        }
    }
}
