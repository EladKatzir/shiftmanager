using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// Manages <c>(Molecule, JobType)</c>-scoped <see cref="ShiftTab"/> entities (Hebrew: לשונית). A tab has two
/// admin-set memberships: shift types (<see cref="ShiftTabShiftType"/>, by-shift view) and companies
/// (<see cref="ShiftTabCompany"/>, people-view roster base + prioritization). Both are many-to-many; empty =
/// no restriction (all). Also owns per-user "last tab" memory (<see cref="UserShiftTabPreference"/>).
///
/// A tab is a VIEW/relevance partition only — it never affects eligibility, overlap/rest/hours, or fairness.
/// </summary>
public interface IShiftTabService
{
    // ---- Tab queries ----
    Task<List<ShiftTab>> GetTabsForMoleculeAsync(int moleculeId, int? jobTypeId, bool includeInactive = false);
    Task<ShiftTab?> GetTabAsync(int tabId);

    // ---- Tab CRUD ----
    /// <summary>Creates a tab. Returns null if NameEn OR NameHe already exists in the (molecule, jobtype)
    /// scope, or either name is blank. New tabs default PrioritizeCompanyUsers = true.</summary>
    Task<ShiftTab?> CreateAsync(int moleculeId, int? jobTypeId, string nameEn, string nameHe,
        string? color = null, int? createdByUserId = null);
    /// <summary>Edits name/color/prioritize. Returns false on not-found or a NameEn/NameHe collision.</summary>
    Task<bool> RenameAsync(int tabId, string nameEn, string nameHe, string? color, bool prioritizeCompanyUsers);
    /// <summary>Hard-deletes a tab: company + shift-type join rows cascade away; remembered prefs → SetNull.</summary>
    Task<bool> DeleteAsync(int tabId);
    /// <summary>Counts the shift-type and company join rows for a tab (delete-impact preview).</summary>
    /// <summary>Delete-impact counts for a tab. DayNoteCount matters because the CalendarDayNote.Tab
    /// FK is SetNull: deleting a tab silently MOVES its day notes to the calendar's "All" view rather
    /// than removing them, so the confirmation has to say so.</summary>
    Task<(int ShiftTypeCount, int CompanyCount, int DayNoteCount)> GetUsageAsync(int tabId);
    /// <summary>C1 gap 7: how many calendar notes written on this tab stay when it is deleted - its live Free Texts (an emptied
    /// text is nothing anyone wrote) and its live Cell Notes. Their tab link is SetNull, so they reappear read-only on the
    /// calendar's "All" view; the delete confirmation says so. Separate from <see cref="GetUsageAsync"/> so that tuple keeps its shape.</summary>
    Task<int> GetAnnotationCountAsync(int tabId);

    // ---- Order and visibility (C1 gap 4) ----
    /// <summary>C1 gap 4: moves a tab one place earlier (<paramref name="delta"/> -1) or later (+1) among the tabs of its molecule
    /// and job type (a null job type is the Tech calendar), hidden tabs included so a hidden tab keeps its slot. The sort order of
    /// the whole group is first normalised to 0..n-1 in the strip's own order (SortOrder, then English name, then id), then the
    /// tab swaps with its neighbour. Returns true when something was written; false for an unknown tab, a delta other than -1/+1,
    /// or a tab already first/last (nothing is written or announced). The caller has authorised the tab's molecule.</summary>
    Task<bool> MoveAsync(int tabId, int delta);
    /// <summary>C1 gap 4: hides (<paramref name="active"/> false) or shows a tab. A hidden tab leaves the strip and every person
    /// whose last tab it was sees "All"; its notes become read-only, its slot and its shift types and desks are kept. Returns
    /// true when the flag changed; false for an unknown tab or one already in that state (nothing is written or announced).</summary>
    Task<bool> SetActiveAsync(int tabId, bool active);

    // ---- Membership (many-to-many, replace-set) ----
    /// <summary>Replaces the tab's company set. Rejects (returns false, no change) if ANY company is not in the
    /// tab's molecule (IDOR guard). Empty = no restriction.</summary>
    Task<bool> SetCompaniesForTabAsync(int tabId, IReadOnlyCollection<int> companyIds);
    /// <summary>Replaces the tab's shift-type set. Rejects (returns false, no change) if ANY shift type is not a row of the tab's
    /// calendar (<see cref="ShiftCalendarQueries.ShiftTypesForCalendar"/>): the molecule's own types plus the area-wide types of the
    /// molecule's area, of the tab's job type or of none. Empty = no restriction.</summary>
    Task<bool> SetShiftTypesForTabAsync(int tabId, IReadOnlyCollection<int> shiftTypeIds);
    /// <summary>The companies assigned to a tab (empty = no restriction).</summary>
    Task<HashSet<int>> GetCompanyIdsForTabAsync(int tabId);
    /// <summary>The shift types ticked directly on a tab: the EXPLICIT picks only, not what the tab shows (a ticked category adds its shift
    /// types; see <see cref="ShiftCalendarQueries.TabShowsShiftType"/>). Empty with no ticked category = no restriction.</summary>
    Task<HashSet<int>> GetShiftTypeIdsForTabAsync(int tabId);
    /// <summary>Replaces the tab's category set: the shift categories whose shift types the tab shows (view only, never eligibility).
    /// Rejects (returns false, no change) if ANY id is not an active category of the tab's molecule (IDOR guard).
    /// Empty (with no shift-type picks) = no restriction.</summary>
    Task<bool> SetCategoriesForTabAsync(int tabId, IReadOnlyCollection<int> categoryIds);
    /// <summary>The categories ticked on a tab.</summary>
    Task<HashSet<int>> GetCategoryIdsForTabAsync(int tabId);

    /// <summary>The tab's OWN categories (not shared with other tabs), in strip order, each with the shift types put in it. A view grouping
    /// only: its members are also explicit picks of the tab (<see cref="GetShiftTypeIdsForTabAsync"/>), so the tab's shift-type set is unchanged.</summary>
    Task<List<TabOwnCategory>> GetOwnCategoriesForTabAsync(int tabId);

    /// <summary>
    /// Replaces the tab's own categories with <paramref name="categories"/> (list order = display order). Id 0 = a new category. Every member must
    /// already be a shift-type pick of the tab (call <see cref="SetShiftTypesForTabAsync"/> first), a shift type is in at most one own category, names are
    /// 1..<see cref="ShiftTabGroup.MaxNameLength"/> characters and unique within the tab (case-insensitive), at most <see cref="ShiftTabGroup.MaxPerTab"/>
    /// categories. Returns false and changes NOTHING when any rule fails or an Id is not one of the tab's. A category left out is deleted; its
    /// shift types stay on the tab, ungrouped. Announces <c>Updated</c>.
    /// </summary>
    Task<bool> SetOwnCategoriesAsync(int tabId, IReadOnlyList<TabOwnCategoryInput> categories);

    // ---- Live refresh ----
    /// <summary>FX-2 round 3: tells the open Shifts calendar of this tab that its tab strip changed. The writers above stay silent while a
    /// transaction is open on the context (the admin page's Create / Update); the page calls this ONCE after its commit. Best effort.</summary>
    Task AnnounceTabChangedAsync(int tabId, string changeType);

    // ---- Phase E: calendar-integration projections ----
    /// <summary>
    /// shiftTypeId → the set of tab ids whose EFFECTIVE shift-type set contains it, for one (molecule,
    /// jobtype), by <see cref="ShiftCalendarQueries.TabShowsShiftType"/>: a tab shows its explicit picks plus every shift type of its
    /// ticked categories; a tab that ticks NO shift type and NO category expands to every molecule+jobtype shift type ("empty =
    /// all"); HOME/OFFLINE + null-jobtype shared shift types map to EVERY tab (PF7 — never ghosted / never hidden). Powers by-user
    /// cross-over + ghosting.
    /// </summary>
    Task<Dictionary<int, HashSet<int>>> GetShiftTypeTabMapAsync(int moleculeId, int? jobTypeId);

    /// <summary>
    /// The subset of <paramref name="userIds"/> that belong — via ANY CompanyMembership — to the tab's
    /// company set. Multi-company aware (a user in-tab through a non-primary membership counts). null tab,
    /// or a tab with no companies, → empty (no prioritization). SECURITY: caller gates molecule access.
    /// </summary>
    Task<HashSet<int>> GetInTabUserIdsAsync(int? tabId, IReadOnlyCollection<int> userIds);

    // ---- Per-user last-tab memory ----
    /// <summary>The user's remembered tab for a (molecule, jobtype) (null = none / the "All" view).</summary>
    Task<int?> GetLastTabAsync(int userId, int moleculeId, int? jobTypeId);
    /// <summary>Upserts the user's remembered tab for a (molecule, jobtype) (null = explicit "All").</summary>
    Task SetLastTabAsync(int userId, int moleculeId, int? jobTypeId, int? tabId);
}

/// <summary>A tab's own category as the calendar and the Tabs page read it.</summary>
public sealed record TabOwnCategory(int Id, string Name, string? Color, int SortOrder, IReadOnlyList<int> ShiftTypeIds);

/// <summary>One own category as the Tabs page posts it: <c>Id</c> 0 = new; <c>Color</c> is sanitised by the service (strict #RRGGBB or none).</summary>
public sealed record TabOwnCategoryInput(int Id, string Name, string? Color, IReadOnlyCollection<int> ShiftTypeIds);
