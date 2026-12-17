namespace ShiftManager.Models;

/// <summary>
/// Hierarchy level a Justice query is scoped to.
/// Mirrors the org hierarchy: Project > Area > Molecule > Company.
/// Global = no scope filter (used for default per-user targets).
/// </summary>
public enum JusticeScope
{
    Global = 0,
    Project = 1,
    Area = 2,
    Molecule = 3,
    Company = 4
}

/// <summary>
/// Which row dimension the Justice Table is grouping by.
/// Different from JusticeScope — Scope is the filter, Level is the row aggregation.
/// E.g., Scope=Molecule + Level=CompaniesInMolecule means "filter to one molecule,
/// show one row per company inside it".
/// </summary>
public enum JusticeLevel
{
    UsersInCompany = 0,
    CompaniesInMolecule = 1,
    MoleculesInArea = 2,
    /// <summary>
    /// All active users pooled across every company in a molecule.
    /// Each row carries a <c>GroupLabel</c> tagging
    /// which company the user belongs to.
    /// Precondition: the query scope is a molecule (<c>Scope == Molecule</c>) and the scope id is set.
    /// </summary>
    UsersInMolecule = 3
}

/// <summary>
/// Work item category of a <c>JusticeTarget</c> row (a per-person quota). The targets table is dormant since the Justice redesign
/// (plan 10): nothing reads it and no data is deleted. The Justice page no longer measures work against a capacity or a quota; it
/// compares each group with its fair share by eligible headcount (see <see cref="FairnessBasis"/>), and the three tabs
/// (Shifts, Chores, On-call) are <c>FairnessTab</c> values.
/// </summary>
public enum JusticeWorkType
{
    All = 0,
    Shift = 1,
    Chore = 2,
    OnDuty = 3
}

/// <summary>
/// Period bucket for per-user expected counts.
/// E.g., "3 chores per month per user" -> PeriodKind=PerMonth, ExpectedCount=3.
/// </summary>
public enum PeriodKind
{
    PerWeek = 0,
    PerMonth = 1,
    PerQuarter = 2
}

/// <summary>
/// How the expected figure (the "fair share") of a GROUP row of the Justice table is derived (plan 10, section 4.4). A person row is
/// always compared with the average of the eligible people at its level, whatever the basis.
/// BySize (default) = the level's total split by headcount: a group's fair share is the level total times its share of the level's
/// eligible people, so a desk with 7 of 27 eligible people should carry 7/27 of the work.
/// EqualShare = the level total split evenly across the groups that have eligible people: every such group is expected to carry the
/// same total, whatever its size. A group with no eligible people is left out of the division.
/// </summary>
public enum FairnessBasis { BySize = 0, EqualShare = 1 }
