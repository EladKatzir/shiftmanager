using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Results;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.Helpers;

/// <summary>One mail the code under test handed to the mail service (the test double: nothing leaves the process).</summary>
public sealed record SentMail(string To, string Subject, string Html, int RecipientUserId);

/// <summary>
/// LEG-04: builds the REAL <see cref="AnnotationNotifyService"/> over a request of <see cref="CalendarAnnotationWorld"/>:
/// the real authorizer (resolver, validator, grants), the real annotation service, the real cell labels, the real
/// in-app <see cref="NotificationService"/> and <see cref="NotificationPreferenceService"/> (so mutes and the stored
/// <c>UserNotifications</c> rows are the production ones), the real audit service and the real resx localizer (both
/// languages). Only the mail service is a double: every mail lands in <see cref="Mail"/> and nowhere else.
/// One kit = one process: the rate limiter, the clock and the mail sink are shared by every request built from it.
/// </summary>
public sealed class AnnotationNotifyTestKit
{
    public const string Secret = "leg04-unit-test-hmac-secret-0123456789abcdef";
    public const string BaseUrl = "https://shifts.example.test";

    public AnnotationNotifyTestKit()
    {
        Limiter = new AnnotationNotifyRateLimiter(Clock);
        Localizer = new StringLocalizer<SharedResources>(new ResourceManagerStringLocalizerFactory(
            Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance));
    }

    /// <summary>Every mail "sent".</summary>
    public List<SentMail> Mail { get; } = new();

    public TestClock Clock { get; } = new(new DateTimeOffset(W.D.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero));

    public AnnotationNotifyRateLimiter Limiter { get; }

    /// <summary>Fix round 2 (N-3): a mail was handed to the mail service while the send's transaction was still open
    /// (the queue is in memory: such a mail would go out even if the commit then failed).</summary>
    public bool MailHandedOverInsideATransaction { get; private set; }

    /// <summary>Fix round 1 (M-1): storing the in-app notification of this user throws (a failure in the middle of a send).</summary>
    public int? FailInAppFor { get; set; }

    /// <summary>The real resource-backed localizer (en + he-IL).</summary>
    public IStringLocalizer<SharedResources> Localizer { get; }

    /// <summary>The app's default request culture (used for a recipient who has no learned language).</summary>
    public string DefaultCulture { get; set; } = "he-IL";

    /// <summary>The service for one request of <paramref name="caller"/>.</summary>
    public AnnotationNotifyService For(W.Caller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var accessor = new HttpContextAccessor { HttpContext = caller.Http };
        return Build(caller.Db, W.Authorizer(caller),
            new AuditLogService(caller.Db, caller.Tenant, accessor, NullLogger<AuditLogService>.Instance), caller.Tenant);
    }

    public AnnotationNotifyService Build(AppDbContext db, ICalendarAnnotationAuthorizer authorizer,
        IAuditLogService audit, ITenantResolver tenant)
    {
        var names = new Mock<ICompanyLocalizationService>();
        names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType type, int _, string _) => type.NameEn);

        var mail = new Mock<IMailService>(MockBehavior.Strict);
        mail.Setup(m => m.SendMailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync((string to, string subject, string html, int userId) =>
            {
                if (db.Database.CurrentTransaction is not null)
                    MailHandedOverInsideATransaction = true;
                Mail.Add(new SentMail(to, subject, html, userId));
                return OperationResult.Ok();
            });

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ApiKeyHmacSecret"] = Secret,
            ["BaseUrl"] = BaseUrl
        }).Build();

        var labels = new CellLabelService(db, W.Validator(db), W.JobTypes(db), names.Object, tenant, Localizer);
        var realNotifications = new NotificationService(db, NullLogger<NotificationService>.Instance, tenant, mail.Object,
            Localizer, configuration, Mock.Of<ILocalizationService>(), names.Object);
        // The real service, except that FailInAppFor's notification throws. Only CreateNotificationAsync is used.
        var notificationsMock = new Mock<INotificationService>(MockBehavior.Strict);
        notificationsMock.Setup(n => n.CreateNotificationAsync(It.IsAny<int>(), It.IsAny<ShiftManager.Models.Support.NotificationType>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string?>()))
            .Returns((int userId, ShiftManager.Models.Support.NotificationType type, string title, string message, int? id, string? kind) =>
                userId == FailInAppFor
                    ? throw new InvalidOperationException("LEG-04 test: the notification store failed")
                    : realNotifications.CreateNotificationAsync(userId, type, title, message, id, kind));
        var notifications = notificationsMock.Object;
        var preferences = new NotificationPreferenceService(db, NullLogger<NotificationPreferenceService>.Instance);
        var localization = Options.Create(new RequestLocalizationOptions
        {
            DefaultRequestCulture = new RequestCulture(DefaultCulture)
        });

        return new AnnotationNotifyService(db, authorizer, labels, notifications, preferences, mail.Object,
            Localizer, configuration, audit, Limiter, Clock, localization, NullLogger<AnnotationNotifyService>.Instance);
    }

    /// <summary>A clock the test moves.</summary>
    public sealed class TestClock : TimeProvider
    {
        public TestClock(DateTimeOffset now) => Now = now;

        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
