using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using System.Security.Claims;

namespace ShiftManager.Services;

/// <summary>
/// One audit entry as the call site describes it (PT-22). <see cref="SubjectUserId"/> is the person the action is ABOUT
/// (the assignee of a shift, the user whose grant changed, ...), stored in the structured column
/// <c>AuditLogs.SubjectUserId</c> so that a person's history is found by id and not by matching the description text.
/// <see cref="CompanyId"/> is the desk the row belongs to; null means the viewed desk (the current tenant), as before.
/// Write names with <see cref="AuditText"/> ("name (id)") and never put a secret or a note text into
/// <see cref="Description"/> or <see cref="Details"/>.
/// </summary>
public sealed record AuditEntry(
    string Action,
    string EntityType,
    int? EntityId,
    string Description,
    string? Details = null,
    int? SubjectUserId = null,
    int? CompanyId = null);

/// <summary>
/// Service interface for audit logging
/// </summary>
/// <remarks>
/// Write rule (PT-22, owner question Q21 = A): an audit call never saves somebody else's pending work. If the caller's
/// context holds pending changes other than audit rows, the row is only ADDED and the caller's own next
/// <c>SaveChanges</c> persists it, atomically with that work (inside the caller's transaction if there is one). With
/// nothing else pending the row is saved at once, on the same connection and transaction as the caller. Every method is
/// fail-open: an audit failure is logged as an error and never breaks the operation being audited.
/// </remarks>
public interface IAuditLogService
{
    Task LogAsync(string action, string entityType, int? entityId, string description, string? details = null);
    /// <summary>Writes <paramref name="entry"/> with the current user as the actor. Nothing is written without an
    /// authenticated user (same rule as the overload above).</summary>
    Task LogAsync(AuditEntry entry);
    Task LogUserActionAsync(int userId, string action, string entityType, int? entityId, string description, string? details = null);
    /// <summary>Writes an audit entry under an EXPLICIT company (not the current tenant).
    /// Used by cross-company operations like user moves.</summary>
    Task LogUserActionAsync(int userId, int companyId, string action, string entityType, int? entityId, string description, string? details = null);
    /// <summary>Writes <paramref name="entry"/> with <paramref name="userId"/> as the actor (also an actor of another desk
    /// than the viewed one). <see cref="AuditEntry.CompanyId"/> overrides the current tenant.</summary>
    Task LogUserActionAsync(int userId, AuditEntry entry);
    Task LogSystemActionAsync(string action, string entityType, int? entityId, string description, string? details = null);
    /// <summary>Writes <paramref name="entry"/> as a system action (no user, no HTTP context needed: background jobs,
    /// login rows written before anybody is signed in). A system row has no tenant of its own: pass
    /// <see cref="AuditEntry.CompanyId"/> when there is no request, because a row needs an existing desk.</summary>
    Task LogSystemActionAsync(AuditEntry entry);
    Task<List<AuditLog>> GetRecentLogsAsync(int count = 10);
}

/// <summary>
/// Service for logging all significant actions in the system for compliance and auditing
/// </summary>
public class AuditLogService : IAuditLogService
{
    private readonly AppDbContext _db;
    private readonly ITenantResolver _tenantResolver;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<AuditLogService> _logger;

    public AuditLogService(
        AppDbContext db,
        ITenantResolver tenantResolver,
        IHttpContextAccessor httpContextAccessor,
        ILogger<AuditLogService> logger)
    {
        _db = db;
        _tenantResolver = tenantResolver;
        _httpContextAccessor = httpContextAccessor;
        _logger = logger;
    }

    /// <summary>
    /// Log an action performed by the current authenticated user
    /// </summary>
    public Task LogAsync(string action, string entityType, int? entityId, string description, string? details = null)
        => LogAsync(new AuditEntry(action, entityType, entityId, description, details));

    /// <inheritdoc />
    public async Task LogAsync(AuditEntry entry)
    {
        try
        {
            var httpContext = _httpContextAccessor.HttpContext;
            if (httpContext?.User?.Identity?.IsAuthenticated != true)
            {
                _logger.LogWarning("Attempted to log action without authenticated user: {Action}", entry.Action);
                return;
            }

            var userId = GetCurrentUserId();
            if (userId == null)
            {
                _logger.LogWarning("Could not determine user ID for audit log: {Action}", entry.Action);
                return;
            }

            await LogUserActionAsync(userId.Value, entry);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error logging action {Action} for entity {EntityType}:{EntityId}", entry.Action, entry.EntityType, entry.EntityId);
            // Don't throw - audit logging should never break the main operation
        }
    }

    /// <summary>
    /// Log an action performed by a specific user
    /// </summary>
    public Task LogUserActionAsync(int userId, string action, string entityType, int? entityId, string description, string? details = null)
        => LogUserActionAsync(userId, new AuditEntry(action, entityType, entityId, description, details));

    /// <summary>
    /// Log an action performed by a specific user under an EXPLICIT company (not the current tenant).
    /// Used by cross-company operations like user moves.
    /// </summary>
    public Task LogUserActionAsync(int userId, int companyId, string action, string entityType, int? entityId, string description, string? details = null)
        => LogUserActionAsync(userId, new AuditEntry(action, entityType, entityId, description, details, CompanyId: companyId));

    /// <inheritdoc />
    public async Task LogUserActionAsync(int userId, AuditEntry entry)
    {
        try
        {
            // Fetch the actor's name and e-mail — still create the audit entry even if the user was deleted.
            // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here — the lookup is by the primary key of the ACTING user (the
            // authenticated caller's own id, or the actor id the calling code supplies) and reads only Email and DisplayName
            // for the denormalised actor columns of the audit row; nothing read is returned to a caller. The tenant filter
            // would hide an actor who acts on a desk that is not his home desk (an Owner, a multi-desk member), and the row
            // then named him "User #n (deleted)".
            var actor = await _db.Users.IgnoreQueryFilters().AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.Email, u.DisplayName })
                .FirstOrDefaultAsync();
            string actorEmail, actorName;
            if (actor == null)
            {
                _logger.LogWarning("User {UserId} not found for audit log — creating log with placeholder", userId);
                actorEmail = $"deleted-user-{userId}";
                actorName = $"User #{userId} (deleted)";
            }
            else
            {
                actorEmail = actor.Email;
                actorName = actor.DisplayName;
            }

            var httpContext = _httpContextAccessor.HttpContext;
            var ipAddress = httpContext?.Connection?.RemoteIpAddress?.ToString() ?? "Unknown";
            var userAgent = httpContext?.Request?.Headers["User-Agent"].ToString() ?? "Unknown";

            var auditLog = new AuditLog
            {
                CompanyId = entry.CompanyId ?? _tenantResolver.GetCurrentTenantId(),
                UserId = userId,
                UserEmail = actorEmail,
                UserDisplayName = actorName,
                Action = entry.Action,
                EntityType = entry.EntityType,
                EntityId = entry.EntityId,
                SubjectUserId = entry.SubjectUserId,
                Description = entry.Description,
                Details = entry.Details,
                Timestamp = DateTime.UtcNow,
                IpAddress = ipAddress,
                UserAgent = userAgent
            };

            await PersistAsync(auditLog);

            _logger.LogInformation("Audit log created: {Action} by {UserEmail} on {EntityType}:{EntityId}",
                entry.Action, actorEmail, entry.EntityType, entry.EntityId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error logging user action {Action} for user {UserId}", entry.Action, userId);
            // Don't throw - audit logging should never break the main operation
        }
    }

    /// <summary>
    /// Log a system action (not performed by a specific user)
    /// </summary>
    public Task LogSystemActionAsync(string action, string entityType, int? entityId, string description, string? details = null)
        => LogSystemActionAsync(new AuditEntry(action, entityType, entityId, description, details));

    /// <inheritdoc />
    public async Task LogSystemActionAsync(AuditEntry entry)
    {
        try
        {
            var auditLog = new AuditLog
            {
                CompanyId = entry.CompanyId ?? _tenantResolver.GetCurrentTenantId(),
                UserId = null,
                UserEmail = "System",
                UserDisplayName = "System",
                Action = entry.Action,
                EntityType = entry.EntityType,
                EntityId = entry.EntityId,
                SubjectUserId = entry.SubjectUserId,
                Description = entry.Description,
                Details = entry.Details,
                Timestamp = DateTime.UtcNow,
                IpAddress = "System",
                UserAgent = "System"
            };

            await PersistAsync(auditLog);

            _logger.LogInformation("System audit log created: {Action} on {EntityType}:{EntityId}",
                entry.Action, entry.EntityType, entry.EntityId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error logging system action {Action}", entry.Action);
            // Don't throw - audit logging should never break the main operation
        }
    }

    /// <summary>
    /// The one write path (Q21 = A). The row joins the caller's own save when the caller has other pending work; it is
    /// saved at once when it does not. Throws when the immediate save fails; the caller of this method swallows it
    /// (fail-open) and the failed row has been taken out of the change tracker, so it cannot make the caller's next
    /// <c>SaveChanges</c> fail.
    /// </summary>
    private async Task PersistAsync(AuditLog row)
    {
        var callerHasPendingWork = HasPendingChangesOtherThanAuditRows();
        _db.AuditLogs.Add(row);
        if (callerHasPendingWork)
        {
            // Not ours to save: the caller's own SaveChanges writes it together with the work it describes — in the
            // caller's transaction if one is open, and not at all if that save fails.
            return;
        }

        try
        {
            await _db.SaveChangesAsync();
        }
        catch
        {
            _db.Entry(row).State = EntityState.Detached;
            throw;
        }
    }

    private bool HasPendingChangesOtherThanAuditRows()
    {
        foreach (var entry in _db.ChangeTracker.Entries())
        {
            if (entry.Entity is AuditLog)
                continue;
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Get recent audit logs for dashboard display.
    /// TENANT-SAFE: AuditLog has a global query filter (CompanyId == currentTenantId) in AppDbContext,
    /// so this query automatically scopes to the current tenant without explicit WHERE.
    /// </summary>
    public async Task<List<AuditLog>> GetRecentLogsAsync(int count = 10)
    {
        try
        {
            return await _db.AuditLogs
                .OrderByDescending(log => log.Timestamp)
                .Take(count)
                .AsNoTracking()
                .ToListAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving recent audit logs");
            return new List<AuditLog>();
        }
    }

    /// <summary>
    /// Get the current user ID from claims
    /// </summary>
    private int? GetCurrentUserId()
    {
        var httpContext = _httpContextAccessor.HttpContext;
        if (httpContext?.User?.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var userIdClaim = httpContext.User.FindFirst(ClaimTypes.NameIdentifier);
        if (userIdClaim != null && int.TryParse(userIdClaim.Value, out int userId))
        {
            return userId;
        }

        return null;
    }
}
