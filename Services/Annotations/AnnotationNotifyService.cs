using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using ShiftManager.Data;
using ShiftManager.Resources;

namespace ShiftManager.Services.Annotations;

/// <inheritdoc cref="IAnnotationNotifyService"/>
public sealed class AnnotationNotifyService : IAnnotationNotifyService
{
    /// <summary>The notification's <c>RelatedEntityType</c> prefix for a Cell Note source.</summary>
    public const string NoteSource = "CellNote";

    /// <summary>The notification's <c>RelatedEntityType</c> prefix for a Free Text source.</summary>
    public const string FreeTextSource = "FreeText";

    public AnnotationNotifyService(AppDbContext db, ICalendarAnnotationAuthorizer authorizer,
        ICellLabelService labels, INotificationService notifications,
        INotificationPreferenceService preferences, IMailService mail, IStringLocalizer<SharedResources> localizer,
        IConfiguration configuration, IAuditLogService audit, AnnotationNotifyRateLimiter limiter, TimeProvider time,
        IOptions<RequestLocalizationOptions> localization, ILogger<AnnotationNotifyService> logger)
    {
    }

    /// <summary>The local link of a notification of this kind (ids only), or null for anything else.</summary>
    public static string? DeepLinkFor(string? relatedEntityType, int? relatedEntityId) =>
        throw new NotImplementedException();

    public Task<NotifyPreview> PreviewAsync(CellAnchor anchor, int? noteId, int userId) =>
        throw new NotImplementedException();

    public Task<NotifySendResult> SendAsync(string? previewToken, int userId) =>
        throw new NotImplementedException();
}
