using Microsoft.EntityFrameworkCore;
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
/// LEG-03 (D13, D40; AC 20): whether the viewer may delete a person note — the ONE copy of <c>DeleteTextEntry</c>'s rule,
/// shared by every calendar's × (<c>IsRemovableByViewer</c>, extracted from the Chores page where it was born) and by the
/// Delete of the note details (<c>LegacyNote?type=B</c>), so a × is offered exactly when the server would allow it: no ×
/// that answers 403, no hidden × the server would allow.
///
/// <para>The rule, in <c>DeleteTextEntry</c>'s own order: (1) the viewer needs the calendar-note permission
/// (<see cref="IGrantService.HasCalendarNotePermissionAsync"/>) — without it the endpoint refuses before it looks at the
/// note, so nothing else is asked; (2) the note must be a person's row (a note drawn on a row that is no user's has no
/// subject to delete under); (3) the viewer owns the row, or wrote the note; (4) otherwise the viewer holds the assign tier
/// for the ROW USER's desk (<see cref="IGrantService.HasCalendarAssignPermissionForCompanyAsync"/>) — the row user's own
/// desk, not the viewer's, not the one switched to; a row user whose desk is not known has no desk to check, so no.
/// An existing, QuickEntry-typed note is assumed (the caller loaded it); the "no such note" and "an overview note" refusals
/// of the endpoint are the caller's.</para>
///
/// <para>Cost: one note-permission check, one author lookup for the facts that have no author yet, and one assign-tier check
/// per desk — however many notes a grid draws.</para>
/// </summary>
public static class LegacyTextEntryRemovability
{
    /// <summary>
    /// The verdicts for <paramref name="entries"/>, in the same order. <paramref name="companyByUser"/> maps a row user to
    /// their own desk (<c>AppUser.CompanyId</c>, from <see cref="LoadRowCompaniesAsync"/> or a roster the caller already
    /// has); a user it does not contain has no desk to check.
    /// </summary>
    public static async Task<IReadOnlyList<bool>> ComputeAsync(IGrantService grants, ICalendarTextEntryService textEntries,
        int viewerId, IReadOnlyCollection<LegacyTextEntryFact> entries, IReadOnlyDictionary<int, int> companyByUser)
    {
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(textEntries);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(companyByUser);

        var verdicts = new bool[entries.Count];
        if (entries.Count == 0)
            return verdicts;

        // DeleteTextEntry requires note permission before it looks at ownership.
        if (!await grants.HasCalendarNotePermissionAsync(viewerId))
            return verdicts;

        var facts = entries as IReadOnlyList<LegacyTextEntryFact> ?? entries.ToList();

        // Only a note whose row is someone else's AND whose author the caller does not know needs the lookup: the viewer's
        // own row is removable whoever wrote it, and a note with no person's row is never removable.
        var toLookUp = facts
            .Where(f => f.RowUserId is int row && row != viewerId && f.AuthorUserId is null)
            .Select(f => f.EntryId)
            .Distinct()
            .ToList();
        IReadOnlyDictionary<int, int> authors = toLookUp.Count == 0
            ? new Dictionary<int, int>()
            : await textEntries.GetAuthorIdsAsync(toLookUp) ?? new Dictionary<int, int>();

        var tierByCompany = new Dictionary<int, bool>();
        for (var i = 0; i < facts.Count; i++)
        {
            var fact = facts[i];
            if (fact.RowUserId is not int rowUserId)
                continue;

            var wroteIt = fact.AuthorUserId is int author
                ? author == viewerId
                : authors.TryGetValue(fact.EntryId, out var looked) && looked == viewerId;
            var removable = rowUserId == viewerId || wroteIt;

            if (!removable && companyByUser.TryGetValue(rowUserId, out var companyId))
            {
                if (!tierByCompany.TryGetValue(companyId, out var hasTier))
                {
                    hasTier = await grants.HasCalendarAssignPermissionForCompanyAsync(viewerId, companyId);
                    tierByCompany[companyId] = hasTier;
                }
                removable = hasTier;
            }

            verdicts[i] = removable;
        }

        return verdicts;
    }

    /// <summary>
    /// The own desk (<c>AppUser.CompanyId</c>) of each of <paramref name="userIds"/> who exists — a deactivated user
    /// included, exactly like <c>DeleteTextEntry</c>, which reads the row user without any active filter — for
    /// <see cref="ComputeAsync"/>. A user who does not exist is absent.
    /// </summary>
    public static async Task<Dictionary<int, int>> LoadRowCompaniesAsync(AppDbContext db, IEnumerable<int> userIds)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(userIds);

        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<int, int>();

        // SECURITY-AUDITED: SAFE — reads (Id, CompanyId) of the named users only, to decide a delete the same way
        // DeleteTextEntry does (which reads the row user's CompanyId with IgnoreQueryFilters): the row user may be of
        // another desk than the request's (an Overview of a desk switched to, Team, a molecule-wide Shifts calendar) and
        // may be deactivated. Nothing about the user but the desk id leaves this method.
        return await db.Users
            .IgnoreQueryFilters()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.CompanyId })
            .ToDictionaryAsync(u => u.Id, u => u.CompanyId);
    }
}
