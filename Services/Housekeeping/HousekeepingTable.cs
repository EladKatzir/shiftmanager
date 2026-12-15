namespace ShiftManager.Services.Housekeeping;

/// <summary>PT-27 (PD-9): the tables the monthly archive covers. The enum name is the archive folder name.</summary>
public enum HousekeepingTable
{
    /// <summary>Audit rows (R170): the current and the previous month stay in the database, older months are zipped. <c>ArchiveCreated</c> rows are never archived.</summary>
    AuditLogs = 0,

    /// <summary>API request log (R171, same rule as the audit log).</summary>
    ApiRequestLogs = 1,

    /// <summary>Outgoing e-mail API log (R171).</summary>
    EmailApiLogs = 2,

    /// <summary>Griffin (SSO) API log (R171).</summary>
    GriffinApiLogs = 3,

    /// <summary>Revisions of a Free Text (PT-28): everything but the newest N of a note and what was edited within the last 90 days.</summary>
    FreeTextRevisions = 4,

    /// <summary>Revisions of a cell note (PT-28): same rule as <see cref="FreeTextRevisions"/>.</summary>
    CellNoteRevisions = 5,
}

/// <summary>How a table is selected for archiving.</summary>
public enum HousekeepingTableKind
{
    /// <summary>Whole months: everything older than the previous month.</summary>
    Log = 0,

    /// <summary>Note revisions (PT-28): a month, once it lies wholly before the 90-day line, minus the newest N of each note and minus revisions of an open draft.</summary>
    Revisions = 1,
}

/// <summary>One archived table: its SQL name, the column its month is read from, and the rows that are never archived.</summary>
/// <param name="Table">The table.</param>
/// <param name="Kind">How eligible rows are chosen.</param>
/// <param name="SqlTable">The table name in SQLite (checked against the EF model by a test).</param>
/// <param name="TimestampColumn">The UTC timestamp column; the month of a row is the month of this value.</param>
/// <param name="ExtraWhere">A SQL condition (alias <c>r</c>) every archived row must also satisfy; <c>null</c> for none.</param>
public sealed record HousekeepingTableSpec(
    HousekeepingTable Table,
    HousekeepingTableKind Kind,
    string SqlTable,
    string TimestampColumn,
    string? ExtraWhere = null)
{
    /// <summary>The folder under the archive root (the enum name).</summary>
    public string FolderName => Table.ToString();
}

/// <summary>The descriptors of the archived tables.</summary>
public static class HousekeepingTables
{
    private static readonly HousekeepingTableSpec[] Specs =
    {
        // The Owner archives (Services/ArchiveService.cs) are indexed by their ArchiveCreated rows: those rows are never deleted.
        new(HousekeepingTable.AuditLogs, HousekeepingTableKind.Log, "AuditLogs", "Timestamp", "r.\"Action\" <> 'ArchiveCreated'"),
        new(HousekeepingTable.ApiRequestLogs, HousekeepingTableKind.Log, "ApiRequestLogs", "Timestamp"),
        new(HousekeepingTable.EmailApiLogs, HousekeepingTableKind.Log, "EmailApiLogs", "Timestamp"),
        new(HousekeepingTable.GriffinApiLogs, HousekeepingTableKind.Log, "GriffinApiLogs", "Timestamp"),
        new(HousekeepingTable.FreeTextRevisions, HousekeepingTableKind.Revisions, "CalendarFreeTextRevisions", "EditedAt", RevisionRule("CalendarFreeTextRevisions", "FreeTextId")),
        new(HousekeepingTable.CellNoteRevisions, HousekeepingTableKind.Revisions, "CalendarCellNoteRevisions", "EditedAt", RevisionRule("CalendarCellNoteRevisions", "CellNoteId")),
    };

    /// <summary>
    /// The revisions that may be archived (alias <c>r</c>): edited before <c>@revCutoff</c> (90 days ago) AND not among the newest
    /// <c>@revKeep</c> (20) versions of their note (the newest version is the current text and is always among them) AND not made in a draft
    /// session that is still Active (<c>DraftSessionStatus.Active = 0</c>).
    /// </summary>
    private static string RevisionRule(string table, string noteColumn) =>
        $"r.\"EditedAt\" < @revCutoff " +
        $"AND (SELECT COUNT(*) FROM \"{table}\" n WHERE n.\"{noteColumn}\" = r.\"{noteColumn}\" AND n.\"Version\" > r.\"Version\") >= @revKeep " +
        $"AND (r.\"ViaDraftSessionId\" IS NULL OR NOT EXISTS (SELECT 1 FROM \"DraftSessions\" d WHERE d.\"Id\" = r.\"ViaDraftSessionId\" AND d.\"Status\" = 0))";

    public static IReadOnlyList<HousekeepingTableSpec> All => Specs;

    public static HousekeepingTableSpec Get(HousekeepingTable table) =>
        Specs.FirstOrDefault(s => s.Table == table) ?? throw new ArgumentOutOfRangeException(nameof(table), table, null);

    private static readonly System.Text.RegularExpressions.Regex ArchiveId =
        new(@"^\d{4}-\d{2}(?:-\d{1,3})?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

    /// <summary>An archive id as a request may carry it: <c>yyyy-MM</c>, or <c>yyyy-MM-N</c> for a supplement. Nothing else (no path, no extension).</summary>
    public static bool IsArchiveId(string? id) => !string.IsNullOrEmpty(id) && ArchiveId.IsMatch(id);

    /// <summary>The table named exactly like an enum member (case-sensitive; a number is not a name), or <c>null</c>.</summary>
    public static HousekeepingTable? TryParse(string? name) =>
        name is not null && Specs.FirstOrDefault(s => string.Equals(s.FolderName, name, StringComparison.Ordinal)) is { } spec
            ? spec.Table
            : null;
}
