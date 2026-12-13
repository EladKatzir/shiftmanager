using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Services;

/// <inheritdoc cref="IOnCallBroadcaster"/>
/// <remarks>
/// <para><b>One reader of the switch, first.</b> Every entry point asks <see cref="IAnnotationFeature"/> before it touches the database
/// or the hub, so with FF_CALENDAR_ANNOTATIONS off a duty writer pays nothing and the hub sees nothing (today's behaviour: the
/// notifier method has never had a caller).</para>
/// <para><b>Which group.</b> The On-Call page of area A lists the duties of the people whose HOME desk lies in A
/// (<c>OnCallModel.BuildDutyTypeBasedCalendarAsync</c>), so that is the group a duty change goes to: the area of the duty person's
/// home desk, never the writer's desk or the page the writer was on. A person without a home desk, a molecule or an area is on no
/// page of any one area, and nobody is waiting for it.</para>
/// <para><b>Best effort.</b> The row is stored before this runs; a throwing hub (or a failed lookup) is logged and swallowed, so a
/// notification can never turn a stored write into an error.</para>
/// </remarks>
public sealed partial class OnCallBroadcaster : IOnCallBroadcaster
{
    private readonly ICalendarNotificationService _notifications;
    private readonly IAnnotationFeature _feature;
    private readonly AppDbContext _db;
    private readonly ILogger<OnCallBroadcaster> _logger;

    public OnCallBroadcaster(ICalendarNotificationService notifications, IAnnotationFeature feature, AppDbContext db,
        ILogger<OnCallBroadcaster> logger)
    {
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _feature = feature ?? throw new ArgumentNullException(nameof(feature));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public async Task NotifyAsync(int areaId, CalendarOnCallChangedEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (areaId <= 0)
            return;
        try
        {
            if (!await _feature.IsEnabledAsync())
                return;
            await _notifications.NotifyOnCallChangedAsync(CalendarGroups.OnCall(areaId), evt);
        }
        catch (Exception ex)
        {
            LogSendFailed(_logger, ex, areaId);
        }
    }

    /// <inheritdoc/>
    public async Task NotifyDutyAsync(OnDuty duty, string changeType)
    {
        ArgumentNullException.ThrowIfNull(duty);
        try
        {
            if (!await _feature.IsEnabledAsync())
                return;
            if (await AreaOfAsync(duty.UserId) is not int areaId)
                return;
            // Ids, the date, the type and the change type: the duty's Notes never leave the server through this event.
            var evt = new CalendarOnCallChangedEvent(duty.Id, duty.UserId, null, duty.Date, (int)duty.Type, duty.Type.ToString(), changeType);
            await _notifications.NotifyOnCallChangedAsync(CalendarGroups.OnCall(areaId), evt);
        }
        catch (Exception ex)
        {
            LogDutySendFailed(_logger, ex, duty.Id);
        }
    }

    /// <inheritdoc/>
    public async Task<int?> ResolveAreaAsync(int userId)
    {
        try
        {
            return await _feature.IsEnabledAsync() ? await AreaOfAsync(userId) : null;
        }
        catch (Exception ex)
        {
            LogResolveFailed(_logger, ex, userId);
            return null;
        }
    }

    /// <summary>The area of <paramref name="userId"/>'s home desk, or null (no such user, no desk, a desk outside any molecule).</summary>
    private async Task<int?> AreaOfAsync(int userId)
    {
        if (userId <= 0)
            return null;
        // SECURITY-AUDITED: SAFE - one user by explicit id (a duty's person belongs to another desk than the writer's, so the
        // request's desk filter must not hide it); only the id of the area of their home desk is selected, nothing about the
        // person. Company and Molecule carry no tenant filter.
        return await (from u in _db.Users.IgnoreQueryFilters().AsNoTracking()
                      where u.Id == userId
                      join c in _db.Companies.AsNoTracking() on u.CompanyId equals c.Id
                      where c.Molecule != null
                      select (int?)c.Molecule!.AreaId).FirstOrDefaultAsync();
    }

    [LoggerMessage(EventId = 19400, Level = LogLevel.Warning,
        Message = "OnCallChanged broadcast to area {AreaId} failed; the write is stored and peers recover through the page refresh")]
    private static partial void LogSendFailed(ILogger logger, Exception ex, int areaId);

    [LoggerMessage(EventId = 19401, Level = LogLevel.Warning,
        Message = "OnCallChanged broadcast for duty {OnDutyId} failed; the write is stored and peers recover through the page refresh")]
    private static partial void LogDutySendFailed(ILogger logger, Exception ex, int onDutyId);

    [LoggerMessage(EventId = 19402, Level = LogLevel.Warning,
        Message = "Resolving the On-Call area of user {UserId} for a duty broadcast failed; no event is sent for it")]
    private static partial void LogResolveFailed(ILogger logger, Exception ex, int userId);
}
