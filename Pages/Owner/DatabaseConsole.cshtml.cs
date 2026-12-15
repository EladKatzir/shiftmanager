using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Services;
using System.Data;
using System.Data.Common;

namespace ShiftManager.Pages.Owner;

/// <summary>
/// Database Console - Execute SQL queries and view database schema
/// </summary>
[Authorize(Policy = "Grant:SystemConfiguration")]
public class DatabaseConsoleModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly ILogger<DatabaseConsoleModel> _logger;
    private readonly IConfiguration _configuration;
    private readonly IAuditLogService? _auditLogService;

    public DatabaseConsoleModel(
        AppDbContext db,
        ILogger<DatabaseConsoleModel> logger,
        IConfiguration configuration,
        IAuditLogService? auditLogService = null)
    {
        _auditLogService = auditLogService;
        _db = db;
        _logger = logger;
        _configuration = configuration;
    }

    [BindProperty]
    public string Query { get; set; } = string.Empty;

    public List<string> Tables { get; set; } = new();
    // QueryResult / Error properties removed — feedback now flows through TempData → _Layout FeedbackModal bridge.
    public List<Dictionary<string, object?>> ResultRows { get; set; } = new();
    public List<string> ResultColumns { get; set; } = new();
    public int RowsAffected { get; set; }
    public bool IsResultTruncated { get; set; }

    public async Task OnGetAsync()
    {
        await LoadTablesAsync();
    }

    /// <summary>PT-25b: a refused console query (a write, or several statements) is itself worth a row - who tried what.</summary>
    private Task AuditRefusedAsync(string query)
        => _auditLogService.TryLogCurrentUserAsync(User, new AuditEntry("DatabaseQueryRefused", "Database", null,
            $"Refused a query that is not a single read-only SELECT: {AuditQueryText(query)}"));

    /// <summary>The query text for an audit row: one line, cut to 500 characters (with an ellipsis when cut).</summary>
    private static string AuditQueryText(string query)
    {
        var oneLine = string.Join(' ', query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return oneLine.Length <= 500 ? oneLine : oneLine[..500] + "…";
    }

    public async Task<IActionResult> OnPostAsync()
    {
        try
        {
            await LoadTablesAsync();

            if (string.IsNullOrWhiteSpace(Query))
            {
                TempData["ErrorMessage"] = "Please enter a SQL query."; TempData["ErrorId"] = HttpContext.TraceIdentifier;
                return Page();
            }

            // Security: Only allow single SELECT statements
            var trimmedQuery = Query.Trim();
            var upperQuery = trimmedQuery.ToUpper();

            if (!upperQuery.StartsWith("SELECT"))
            {
                await AuditRefusedAsync(trimmedQuery);
                TempData["ErrorMessage"] = "For safety, only SELECT queries are allowed in the console."; TempData["ErrorId"] = HttpContext.TraceIdentifier;
                return Page();
            }

            // Security: Reject multi-statement queries (prevents "SELECT 1; DROP TABLE x" injection)
            if (trimmedQuery.Contains(';'))
            {
                await AuditRefusedAsync(trimmedQuery);
                TempData["ErrorMessage"] = "For safety, queries containing semicolons are not allowed. Please use a single SELECT statement."; TempData["ErrorId"] = HttpContext.TraceIdentifier;
                return Page();
            }

            // Use a dedicated read-only connection to prevent any write operations
            var connString = _configuration.GetConnectionString("Default");
            if (string.IsNullOrEmpty(connString))
            {
                TempData["ErrorMessage"] = "Database connection string not configured."; TempData["ErrorId"] = HttpContext.TraceIdentifier;
                return Page();
            }

            // Force read-only mode on the SQLite connection
            var builder = new SqliteConnectionStringBuilder(connString)
            {
                Mode = SqliteOpenMode.ReadOnly
            };

            await using var readOnlyConnection = new SqliteConnection(builder.ConnectionString);
            await readOnlyConnection.OpenAsync();

            // Enforce a row limit to prevent OOM on large result sets.
            // Wrap in a subquery with LIMIT 1001 (1 extra to detect truncation at 1000).
            const int maxRows = 1000;
            var hasUserLimit = System.Text.RegularExpressions.Regex.IsMatch(upperQuery, @"\bLIMIT\s+\d+");
            var effectiveQuery = hasUserLimit ? trimmedQuery : $"SELECT * FROM ({trimmedQuery}) LIMIT {maxRows + 1}";

            using var command = readOnlyConnection.CreateCommand();
            command.CommandText = effectiveQuery;
            command.CommandType = CommandType.Text;

            using var reader = await command.ExecuteReaderAsync();

            // Get column names
            ResultColumns = new List<string>();
            for (int i = 0; i < reader.FieldCount; i++)
            {
                ResultColumns.Add(reader.GetName(i));
            }

            // Get rows (read up to maxRows + 1 to detect truncation)
            ResultRows = new List<Dictionary<string, object?>>();
            while (await reader.ReadAsync())
            {
                var row = new Dictionary<string, object?>();
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }
                ResultRows.Add(row);
            }

            // Detect and handle truncation
            if (!hasUserLimit && ResultRows.Count > maxRows)
            {
                ResultRows = ResultRows.Take(maxRows).ToList();
                IsResultTruncated = true;
            }

            // PT-25b: who ran which query. The query text (cut to 500 characters) and the row count; NEVER the result.
            await _auditLogService.TryLogCurrentUserAsync(User, new AuditEntry("DatabaseQueryExecuted", "Database", null,
                $"Ran a read-only query ({ResultRows.Count} rows returned): {AuditQueryText(trimmedQuery)}"));

            var truncatedNote = IsResultTruncated ? $" (limited to {maxRows:N0} rows)" : "";
            TempData["SuccessMessage"] = $"Query executed successfully. {ResultRows.Count} rows returned{truncatedNote}.";
            _logger.LogInformation("Database query executed: {Query}, Rows: {RowCount}, Truncated: {Truncated}",
                trimmedQuery.Substring(0, Math.Min(trimmedQuery.Length, 100)), ResultRows.Count, IsResultTruncated);

            return Page();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error executing database query");
            TempData["ErrorMessage"] = $"Error executing query: {ex.Message}"; TempData["ErrorId"] = HttpContext.TraceIdentifier;
            return Page();
        }
    }

    private async Task LoadTablesAsync()
    {
        try
        {
            var connection = _db.Database.GetDbConnection();
            await connection.OpenAsync();

            using var command = connection.CreateCommand();
            command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name;";

            using var reader = await command.ExecuteReaderAsync();
            Tables = new List<string>();
            while (await reader.ReadAsync())
            {
                Tables.Add(reader.GetString(0));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading database tables");
        }
    }
}
