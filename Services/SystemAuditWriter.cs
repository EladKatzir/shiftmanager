using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShiftManager.Data;
using ShiftManager.Services.Housekeeping;

namespace ShiftManager.Services;

/// <summary>
/// PT-27/28/30 and PT-29: writes an audit row for a background job. A job has no request and no tenant, and every audit row needs an
/// existing desk (<c>AuditLogs.CompanyId</c> has a foreign key to <c>Companies</c>), so a global job row is filed under the lowest desk
/// id. Never throws: an audit failure is logged and the job carries on (same rule as <see cref="IAuditLogService"/>).
/// </summary>
public interface ISystemAuditWriter
{
    /// <summary>
    /// Writes <paramref name="entry"/> as a system action under the lowest desk id. <see cref="AuditEntry.CompanyId"/> is ignored: a job's
    /// row is never filed under a desk read from anywhere else. Returns false when nothing could be written (no desk, or a failure).
    /// </summary>
    Task<bool> WriteAsync(AuditEntry entry, CancellationToken ct = default);
}

/// <summary>See <see cref="ISystemAuditWriter"/>.</summary>
public sealed class SystemAuditWriter : ISystemAuditWriter
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<SystemAuditWriter> _logger;

    public SystemAuditWriter(IServiceScopeFactory scopes, ILogger<SystemAuditWriter> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    public async Task<bool> WriteAsync(AuditEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            // SECURITY-AUDITED: a system job has no tenant. This reads one number, the smallest desk id, to file the job's own row under;
            // it returns no desk data and the id never comes from a request.
            var deskId = await db.Companies.IgnoreQueryFilters().OrderBy(c => c.Id).Select(c => (int?)c.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (deskId is null)
            {
                HousekeepingLog.AuditRowNoDesk(_logger);
                return false;
            }

            var audit = scope.ServiceProvider.GetRequiredService<IAuditLogService>();
            await audit.LogSystemActionAsync(entry with { CompanyId = deskId }).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            HousekeepingLog.AuditRowFailed(_logger, ex, entry.Action);
            return false;
        }
    }
}
