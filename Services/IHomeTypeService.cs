using ShiftManager.Models;

namespace ShiftManager.Services;

/// <param name="CycleDescription">The English one-line summary (kept for older callers); pages build their own localized summary from the rule fields below.</param>
/// <param name="CycleWeeks">The rule, for the edit form's prefill and the localized summary; null when the rotation has no usable rule.</param>
public record HomeTypeDto(int Id, string Name, string? NameHe, int MoleculeId, int UserCount, string? CycleDescription, bool IsActive,
    int? CycleWeeks = null, List<DayOfWeek>? HomeDays = null, List<int>? WeekOffsets = null, DateOnly? Anchor = null);

public record GenerationConflict(DateOnly Date, int UserId, string UserName, string Reason);

public record GenerationResult(int Created, int Skipped, List<GenerationConflict> Conflicts);

/// <summary>What one rotation sync did: stamped rows removed, rows created, days skipped (a manual HOME row or a real shift/chore
/// was already there) and the conflicts among the skipped ones.</summary>
public record HomeSyncResult(int Removed, int Created, int Skipped, List<GenerationConflict> Conflicts);

public record DerivedRotationRule(
    int CycleWeeks,
    List<DayOfWeek> HomeDays,
    List<int> WeekOffsets,  // 0-based week indices within the cycle that are "home" weeks
    DateOnly Anchor,           // Monday of week 1 of the cycle (deterministic origin)
    TimeOnly? StartTime,
    TimeOnly? EndTime
);

public enum RegenerationMode { KeepManualChanges, OverwriteAll }

public interface IHomeTypeService
{
    // CRUD
    Task<List<HomeTypeDto>> GetHomeTypesAsync(int moleculeId);
    Task<HomeType?> GetHomeTypeAsync(int id);
    Task<HomeType> CreateHomeTypeAsync(HomeType homeType);
    Task<bool> UpdateHomeTypeAsync(HomeType homeType);
    Task<bool> DeleteHomeTypeAsync(int id);

    // Rule derivation
    DerivedRotationRule? DeriveRuleFromPattern(List<DateOnly> paintedDates);

    // User assignment
    Task<List<AppUser>> GetUsersForHomeTypeAsync(int homeTypeId);
    /// <summary>Assigns the people to the rotation (only those who work in one of its molecule's desks) and syncs their calendars.
    /// Returns the ids it really assigned: the caller names exactly those in its audit row. A missing home type assigns nobody.</summary>
    Task<int[]> AssignUsersAsync(int homeTypeId, List<int> userIds);
    Task UnassignUserAsync(int homeTypeId, int userId);

    // Generation
    Task<GenerationResult> GenerateHomeShiftsAsync(
        int homeTypeId,
        DateOnly startDate,
        DateOnly endDate,
        List<int> userIds,
        int createdByUserId,
        RegenerationMode mode = RegenerationMode.KeepManualChanges);

    // Rotation sync: keeps the generated HOME rows equal to the user's rotation for the next HorizonMonths months.
    // Only rows stamped with GeneratedByHomeTypeId are ever removed; a manual HOME row is never overwritten.

    /// <summary>Removes the user's generated HOME rows from <paramref name="fromDate"/> on, then generates the rotation they have NOW
    /// (none when they have no active rotation of their own molecule). Always tells the open calendars. A user that does not exist
    /// returns an empty result.</summary>
    Task<HomeSyncResult> SyncUserHomeAsync(int userId, int actingUserId, DateOnly? fromDate = null);

    /// <summary>The sync for every active user of the rotation (after its rule, name, active flag or a user's override changed).</summary>
    Task<HomeSyncResult> SyncHomeTypeUsersAsync(int homeTypeId, int actingUserId);

    /// <summary>Tells the open calendars of the rotation's active people (their own rows and one refresh per desk) WITHOUT touching a row:
    /// a rename changes the sub-labels, never the days. Best effort: a broadcast failure never fails the caller.</summary>
    Task AnnounceHomeTypeChangeAsync(int homeTypeId);

    /// <summary>Deletes the user's generated HOME rows (stamped, still on a HOME shift) from the date on; returns how many. A stamped row
    /// somebody put a note on is kept as a manual row. No broadcast: the caller announces.</summary>
    Task<int> RemoveGeneratedHomeAsync(int userId, DateOnly fromDate);

    /// <summary>The daily job: extends every rotation user's generated rows to today + HorizonMonths. Returns the rows created.</summary>
    Task<int> TopUpHorizonAsync(DateOnly today);

    // Per-user override
    Task SaveUserOverrideAsync(int homeTypeId, int userId, List<DateOnly> overrideDates, int createdByUserId);
    Task<List<DateOnly>> GetUserOverrideDatesAsync(int homeTypeId, int userId);
}
