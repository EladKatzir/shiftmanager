using ShiftManager.Data;

namespace ShiftManager.Services;

/// <summary>
/// LEG-03: one legacy person note (type B, a <c>CalendarTextEntry</c> of the QuickEntry kind) whose removability is asked.
/// <paramref name="RowUserId"/> is the note's subject (the row's user); null = the note is drawn on something that is not a
/// person's row. <paramref name="AuthorUserId"/> is the note's author when the caller already has the row (the LegacyNote
/// endpoint does); null = ask <see cref="ICalendarTextEntryService.GetAuthorIdsAsync"/>.
/// </summary>
public readonly record struct LegacyTextEntryFact(int EntryId, int? RowUserId, int? AuthorUserId = null);

/// <summary>
/// LEG-03 scaffold (RED): see the GREEN commit for the implementation.
/// </summary>
public static class LegacyTextEntryRemovability
{
    public static Task<IReadOnlyList<bool>> ComputeAsync(IGrantService grants, ICalendarTextEntryService textEntries, int viewerId,
        IReadOnlyCollection<LegacyTextEntryFact> entries, IReadOnlyDictionary<int, int> companyByUser) =>
        throw new NotImplementedException();

    public static Task<Dictionary<int, int>> LoadRowCompaniesAsync(AppDbContext db, IEnumerable<int> userIds) =>
        throw new NotImplementedException();
}
