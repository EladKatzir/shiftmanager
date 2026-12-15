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
}
