using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ShiftManager.Models;

namespace ShiftManager.Services.Audit;

/// <summary>
/// PT-26 (B3 review fix 2): the one way a SUPPRESS-ONLY scope is opened around an operation that derives rows (the HOME materialiser, the rotation
/// generator). A suppress-only scope drops the automatic rows of EVERY save inside it, so it must only be opened when everything saved inside is the
/// operation's own derived work. If the caller left changes tracked and unsaved (for example the removal of a person's real shift assignments, with
/// the step after it failed and caught), the operation's first save would also save those, and a scope opened anyway would hide them: real, un-audited
/// deletions. In that case NO scope is opened: the operation's rows are captured like any other (more rows, never fewer) and a warning names what was
/// pending.
/// </summary>
public static partial class AuditBulkScopeExtensions
{
    private const int MaxNamedTypes = 5;

    /// <summary>
    /// Opens a suppress-only scope, unless <paramref name="db"/> already tracks added, modified or deleted entities (other than audit rows, which wait
    /// for the next save by design). Null when no scope is open: <c>await using var x = scope.BeginSuppressingIfClean(...)</c> accepts null.
    /// </summary>
    public static AuditBulkHandle? BeginSuppressingIfClean(
        this IAuditBulkScope? scope, DbContext db, ILogger logger, string entityType, int? entityId, string description)
    {
        if (scope == null)
            return null;

        var pending = db.ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted && e.Entity is not AuditLog)
            .Select(e => e.Metadata.ClrType.Name)
            .ToList();
        if (pending.Count == 0)
            return scope.Begin(null, entityType, entityId, description);

        LogPendingChanges(logger, description, pending.Count,
            string.Join(", ", pending.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).Take(MaxNamedTypes)));
        return null;
    }

    [LoggerMessage(EventId = 19800, Level = LogLevel.Warning,
        Message = "Audit capture not suppressed for '{Operation}': the caller left {Count} unsaved change(s) ({Types}) that the operation's save would also write; they and the operation's own rows are captured normally")]
    private static partial void LogPendingChanges(ILogger logger, string operation, int count, string types);
}
