using ShiftManager.Models;

namespace ShiftManager.Services;

public interface ICalendarTextEntryService
{
    // --- Quick Entry (existing) ---
    Task<CalendarTextEntry> AddAsync(int userId, DateOnly date, string text, int createdByUserId);
    Task<CalendarTextEntry?> GetByIdAsync(int id);
    Task<Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>>> GetForDateRangeAsync(DateOnly start, DateOnly end);
    Task<Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>>> GetForUsersAndDateRangeAsync(IEnumerable<int> userIds, DateOnly start, DateOnly end);
    Task<bool> DeleteAsync(int id);

    /// <summary>Maps text-entry id → author (CreatedByUserId). Cross-company read; callers authorize.</summary>
    Task<Dictionary<int, int>> GetAuthorIdsAsync(IEnumerable<int> entryIds);

    // --- Overview Notes (unified) ---
    Task<CalendarTextEntry> SetOverviewNoteAsync(int userId, DateOnly date, int companyId, string text, int createdByUserId);
    Task<bool> DeleteOverviewNoteAsync(int userId, DateOnly date, int companyId);
    Task<Dictionary<(int UserId, DateOnly Date), string>> GetOverviewNotesForCompanyAsync(int companyId, DateOnly start, DateOnly end);

    /// <summary>
    /// LEG-02: edits the text of the EXISTING overview note <paramref name="id"/> of desk <paramref name="companyId"/>; null when no
    /// such overview note exists on that desk. It never creates a row (a note's id names a stored note, the upsert
    /// <see cref="SetOverviewNoteAsync"/> is the only creator). Last write wins, like the upsert: the text and
    /// <c>UpdatedAt</c> change, <c>CreatedByUserId</c> stays the original creator's.
    /// </summary>
    Task<CalendarTextEntry?> UpdateOverviewNoteByIdAsync(int id, int companyId, string text);

    /// <summary>LEG-02: deletes the EXISTING overview note <paramref name="id"/> of desk <paramref name="companyId"/>; false when there is none.</summary>
    Task<bool> DeleteOverviewNoteByIdAsync(int id, int companyId);

    // --- Typed reads (returns EntryType + CompanyId so callers can distinguish and filter) ---
    Task<Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>>> GetForUsersAndDateRangeWithTypeAsync(IEnumerable<int> userIds, DateOnly start, DateOnly end);
}
