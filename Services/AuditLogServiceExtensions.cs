using System.Security.Claims;
using System.Text.Json;

namespace ShiftManager.Services;

/// <summary>
/// PT-25: audit calls for a class whose audit service is an OPTIONAL constructor parameter (so a test that builds the class with the
/// old argument list still compiles; the host always supplies the service). With no service the call does nothing and completes
/// synchronously; with one it is exactly the call it names. The write rule, the actor and the desk are the service's, not changed here.
/// Named <c>Try*</c> so a reader does not take them for the interface's own methods; the source scan of
/// <c>AuditDescriptionsNoBareIdsSourceTests</c> reads them like the real ones.
/// </summary>
public static class AuditLogServiceExtensions
{
    /// <summary><see cref="IAuditLogService.LogAsync(AuditEntry)"/> when there is a service.</summary>
    public static Task TryLogAsync(this IAuditLogService? service, AuditEntry entry)
        => service is null ? Task.CompletedTask : service.LogAsync(entry);

    /// <summary><see cref="IAuditLogService.LogUserActionAsync(int, AuditEntry)"/> when there is a service.</summary>
    public static Task TryLogUserActionAsync(this IAuditLogService? service, int actorUserId, AuditEntry entry)
        => service is null ? Task.CompletedTask : service.LogUserActionAsync(actorUserId, entry);

    /// <summary><see cref="IAuditLogService.LogSystemActionAsync(AuditEntry)"/> when there is a service.</summary>
    public static Task TryLogSystemActionAsync(this IAuditLogService? service, AuditEntry entry)
        => service is null ? Task.CompletedTask : service.LogSystemActionAsync(entry);

    /// <summary>
    /// PT-25b: the row of an action the SIGNED-IN person took on a page. The actor is the person's <c>NameIdentifier</c> claim; a
    /// principal without a readable id falls back to <see cref="IAuditLogService.LogAsync(AuditEntry)"/> (the service's own lookup of the
    /// current user). With no service this does nothing.
    /// </summary>
    public static Task TryLogCurrentUserAsync(this IAuditLogService? service, ClaimsPrincipal? user, AuditEntry entry)
    {
        if (service is null)
            return Task.CompletedTask;
        return int.TryParse(user?.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var actorId)
            ? service.LogUserActionAsync(actorId, entry)
            : service.LogAsync(entry);
    }

    /// <summary>
    /// PT-25b: the row of a change made through the REST API. The actor is the API key's OWNER (the <c>UserId</c> claim the API
    /// authentication sets), the desk is the key's own desk (the <c>CompanyId</c> claim), and <c>Details</c> is
    /// <c>{"apiKeyId":N}</c> - the key's id, never the key. No service, or no readable owner, writes nothing from here (an
    /// unauthenticated call never reaches a write endpoint).
    /// </summary>
    public static Task TryLogApiKeyActionAsync(this IAuditLogService? service, ClaimsPrincipal? user, string action, string entityType,
        int? entityId, string description, int? subjectUserId = null)
    {
        if (service is null || !int.TryParse(user?.FindFirst("UserId")?.Value, out var ownerId))
            return Task.CompletedTask;
        var details = int.TryParse(user?.FindFirst("ApiKeyId")?.Value, out var apiKeyId)
            ? JsonSerializer.Serialize(new { apiKeyId })
            : null;
        int? desk = int.TryParse(user?.FindFirst("CompanyId")?.Value, out var companyId) && companyId > 0 ? companyId : null;
        return service.LogUserActionAsync(ownerId, new AuditEntry(action, entityType, entityId, description, details, subjectUserId, desk));
    }
}
