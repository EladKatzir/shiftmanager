using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShiftManager.Data;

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

    public Task<bool> WriteAsync(AuditEntry entry, CancellationToken ct = default) =>
        throw new NotImplementedException();
}
