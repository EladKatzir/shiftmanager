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
}

/// <summary>How a table is selected for archiving.</summary>
public enum HousekeepingTableKind
{
    /// <summary>Whole months: everything older than the previous month.</summary>
    Log = 0,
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
    };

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
