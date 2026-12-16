using System.Collections.Frozen;
using ShiftManager.Models;

namespace ShiftManager.Services;

// The Justice redesign contract (plan 10_PLAN_JUSTICE_REDESIGN, section 4.2). One query in, one view-model out, for all
// three tabs (Shifts, Chores, On-call); one server-side renderer draws it. THIS FILE IS FROZEN after batch B1 merges:
// B2 (renderer), B3 (Shifts + Chores builders) and B4 (On-call builder) build against it and never change it.
//
// Figures are RAW base units everywhere: shifts and days as counts, chores as weighted MINUTES (shown as hours). A group
// row holds its WHOLE total, not a per-person figure; per-person, difference and percent are derived from the raw figures,
// so the page, the drawer and the CSV print the same numbers. Nothing here is localized: user-visible text leaves the
// service as data (FairnessName, numbers, dates) and the partials localize it.

/// <summary>The three tabs.</summary>
public enum FairnessTab { Shifts = 0, Chores = 1, OnCall = 2 }

/// <summary>Period kinds (<c>PeriodKind</c> is taken by JusticeTarget).</summary>
public enum FairnessPeriodKind { Week, TwoWeeks, Month, Custom }

/// <summary>What a figure counts. Minutes are rendered as hours.</summary>
public enum FairnessUnit { Shifts, Minutes, Days }

/// <summary>The breakdown columns of the Shifts tab, in column order (R4).</summary>
public enum ShiftBucket { Morning, Afternoon, Middle, Night, Other }

/// <summary>Over / under the average (person rows) or the fair share (group rows).</summary>
public enum FlagDirection { None, Over, Under }

/// <summary>What a row is.</summary>
public enum FairnessRowKind { Person, JobType, Molecule, Desk }

/// <summary>The sentence above a table; kinds are checked in this order (plan 4.4, 7.5).</summary>
public enum FairnessSummaryKind { NoPeople, NoWork, TooFew, OneGroup, Even, Outliers }

/// <summary>Which second period a comparison uses (R11).</summary>
public enum FairnessCompareKind { Previous, MonthEarlier, Custom }

/// <summary>Shifts tab only: one row per person, or one row per desk (R10).</summary>
public enum FairnessRowsMode { People, Desks }

// The group-row basis is the existing ShiftManager.Models.FairnessBasis { BySize = 0, EqualShare = 1 } (R9).

/// <summary>A resolved period. <see cref="WasCapped"/> = the requested range was longer than 92 days and was shortened.</summary>
public sealed record FairnessPeriod(FairnessPeriodKind Kind, DateOnly From, DateOnly To, bool WasCapped);

/// <summary>The second period of a comparison (R11); the same shape rules as <see cref="FairnessPeriod"/>.</summary>
public sealed record FairnessCompare(FairnessCompareKind Kind, DateOnly From, DateOnly To, bool WasCapped);

/// <summary>
/// The Chores drill path. <see cref="JobType"/>: null = area level; 0 = "No job type"; otherwise the JobType id.
/// <c>cjt=0</c> is a real value, distinct from "no cjt": always test <c>HasValue</c>, never <c>&gt; 0</c>.
/// </summary>
public sealed record ChoresPath(int? JobType, int? MoleculeId, int? CompanyId);

/// <summary>Everything a builder needs to build one tab.</summary>
public sealed record FairnessQuery(
    FairnessTab Tab,
    FairnessPeriod Period,
    int? MoleculeId,                                      // Shifts: scope
    int? JobTypeId,                                       // Shifts: the RESOLVED job type (plan 4.7, Shifts step 0)
    int? AreaId,                                          // Chores / On-call scope
    ChoresPath? Chores,
    int? PreferredMoleculeId = null,                      // Chores drawer start (fmol), plan 4.7 Chores step 0
    int? ViewerJobTypeId = null,                          // the viewer's own AppUser.JobTypeId, for defaults
    FairnessBasis Basis = FairnessBasis.BySize,           // R9: used by group tables only
    FairnessRowsMode Rows = FairnessRowsMode.People,      // R10: Shifts only
    int? DeskId = null,                                   // R10: Shifts People mode filtered to one desk (a Desks-mode drill)
    FairnessCompare? Compare = null);                     // R11: null = no comparison

/// <summary>
/// What the viewer may open. A row is shown with its numbers when the viewer may read the scope; it is a link only when
/// its id is in the matching drillable set (A5: read vs drill). <see cref="AllPeopleVisible"/> is the On-call rule: the
/// area is one the On-call calendar already shows this viewer, so every pool member may be named.
/// </summary>
public sealed record FairnessAccess(
    IReadOnlySet<int> DrillableMoleculeIds,
    IReadOnlySet<int> DrillableCompanyIds,
    bool AllPeopleVisible)
{
    /// <summary>Nothing drillable, nobody named beyond the plain read rule.</summary>
    public static readonly FairnessAccess None = new(FrozenSet<int>.Empty, FrozenSet<int>.Empty, false);

    /// <summary>
    /// Used ONLY inside the service (the helper re-base, plan 4.9), never rendered: the helper needs every member of a
    /// comparison group to compute that group's average. Names every On-call pool member. The drillable id sets are empty,
    /// so a GROUP level built with it would show its rows locked; the helper builds person levels only.
    /// </summary>
    public static readonly FairnessAccess Unrestricted = new(FrozenSet<int>.Empty, FrozenSet<int>.Empty, true);
}

/// <summary>
/// A name the partial localizes: <see cref="ResourceKey"/> wins; else <see cref="TextHe"/> under a Hebrew UI culture when
/// it is not empty; else <see cref="Text"/>.
/// </summary>
public sealed record FairnessName(string? ResourceKey, string? Text, string? TextHe);

/// <summary>One built tab.</summary>
public sealed record FairnessView(
    FairnessQuery Query,
    FairnessName ScopeName,
    IReadOnlyList<FairnessTable> Tables,           // Shifts 1 · Chores 1 (the current level) · On-call 1 per duty type
    IReadOnlyList<FairnessCrumb> Breadcrumb,       // Chores only (includes auto-skipped levels)
    IReadOnlyList<FairnessOption> JobTypeOptions,  // Shifts only; empty on Tech
    bool IsTech)
{
    /// <summary>An empty view: what a builder answers when its scope does not exist or has no people.</summary>
    public static FairnessView Empty(FairnessQuery q) => new(q, new FairnessName(null, "", null), [], [], [], false);
}

/// <summary>A where-to-focus item: the hole plus what the partial needs to localize its label.</summary>
public sealed record FocusItem(UnfilledHole Hole, FairnessName What, int? MoleculeId);

/// <summary>One table: one level of one tab.</summary>
public sealed record FairnessTable(
    string Id,
    FairnessName Title,
    FairnessUnit Unit,
    FairnessRowKind RowKind,
    IReadOnlyList<ShiftBucket> BreakdownColumns,   // Shifts (both modes): all five; else empty
    IReadOnlyList<FairnessRow> Rows,               // counted (eligible) rows; group rows with People = 0 are greyed here too
    IReadOnlyList<FairnessRow> NotCounted,         // greyed people: non-chore-doers (people level) / explicit-Off (on-call)
    int NotCountedPeople,                          // group levels: count only, shown as a caption
    bool NotCountedCollapsed,                      // on-call true; chores false
    decimal LevelTotal,                            // Σ Total of the counted rows (raw base unit)
    int CountedPeople,                             // Σ eligible people (person tables: number of counted people)
    int GroupsWithPeople,                          // group tables: rows with People > 0; person tables: = CountedPeople
    decimal Average,                               // per-person average = LevelTotal ÷ CountedPeople (0 when none)
    decimal? EqualShare,                           // group tables: LevelTotal ÷ GroupsWithPeople; null on person tables
    bool BasisApplies,                             // true only on group tables (R9)
    FairnessBasis Basis,                           // the basis the Expected values use (BySize on person tables)
    bool FlagsEnabled,
    decimal ScaleMax,
    FairnessSummary Summary,
    FairnessTableThen? Then);                      // compare mode only (R11)

/// <summary>A compared table's other-period level figures.</summary>
public sealed record FairnessTableThen(FairnessCompare Period, decimal LevelTotal, decimal Average, decimal? EqualShare);

/// <summary>One row of a table.</summary>
public sealed record FairnessRow(
    string DomId,                  // "p{userId}" | "j{jobTypeId or 0}" | "m{id}" | "d{id}"; unique per table, matches rows across periods
    string? ExportKey,             // Company.Name / Molecule.Name (the English name); null on person and job-type rows
    int Id,
    FairnessRowKind Kind,
    string Name,
    FairnessName? Tag,
    decimal Done,                  // RAW base unit; a group row holds its WHOLE total (not per person)
    decimal Planned,
    int People,                    // person rows 1; group rows = the group's eligible people
    int? ItemCount,                // Chores only: number of chores (exact count next to the hours)
    decimal Expected,              // person rows: the table Average; group rows: the fair share under the basis (raw)
    decimal Difference,            // Total − Expected (raw)
    decimal? DifferencePercent,    // Difference ÷ Expected × 100; null when Expected = 0
    FlagDirection Flag,
    IReadOnlyList<FairnessCell> Breakdown,
    IReadOnlyList<FairnessDetail> Details,
    bool IsDrillable,
    bool IsLocked,
    string? AvatarUrl,
    FairnessRowThen? Then)         // compare mode only
{
    public decimal Total => Done + Planned;
    public decimal PerPerson => People > 0 ? Total / People : 0m;
}

/// <summary>A compared row's other-period figures. <see cref="Change"/> = now total − then total.</summary>
public sealed record FairnessRowThen(decimal Total, decimal Expected, decimal Change, IReadOnlyList<FairnessCell> Breakdown);

/// <summary>One breakdown cell (a time-range column) of a Shifts row.</summary>
public sealed record FairnessCell(ShiftBucket Bucket, int Done, int Planned, decimal Expected, decimal Difference, FlagDirection Flag)
{
    public int Total => Done + Planned;
}

/// <summary>The exact shift types behind a bucket (the expanded row).</summary>
public sealed record FairnessDetail(ShiftBucket Bucket, string Name, int Done, int Planned);

/// <summary>One crumb of the Chores path.</summary>
public sealed record FairnessCrumb(FairnessRowKind Level, int? Id, FairnessName Name, bool AutoSkipped);

/// <summary>An option of a select (the Shifts job-type picker).</summary>
public sealed record FairnessOption(int Id, string Name);

/// <summary>The sentence data of a table: who is over and who is under, and how many more were cut.</summary>
public sealed record FairnessSummary(
    FairnessSummaryKind Kind,
    IReadOnlyList<FairnessMention> Over,
    IReadOnlyList<FairnessMention> Under,
    int MoreOver,
    int MoreUnder);

/// <summary>A named outlier. <see cref="Difference"/> is the raw difference from the row's expected figure.</summary>
public sealed record FairnessMention(string Name, decimal Difference);
