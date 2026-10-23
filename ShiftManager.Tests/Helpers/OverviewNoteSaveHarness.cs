using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// An <see cref="OverviewModel"/> wired to record what <c>OnPostSaveNoteAsync</c> sends to its two side channels:
/// the audit log (<see cref="IAuditLogService.LogAsync"/>) and the SignalR notifier
/// (<see cref="ICalendarNotificationService.NotifyNoteChangedAsync"/>). The caller holds WriteOverviewNotes, the
/// viewed desk is <see cref="CompanyId"/>, and <see cref="TargetUserId"/> belongs to that desk, so a save reaches the
/// audit and broadcast steps. The text-entry service is a mock: <c>noteAlreadyExisted</c> decides whether it reports
/// the saved row as updated (it had been saved before) or created.
/// </summary>
internal sealed class OverviewNoteSaveHarness : IAsyncDisposable
{
    public const int CompanyId = 1;
    public const int CallerId = 99;
    public const int TargetUserId = 7;
    public const int SavedNoteId = 42;

    private readonly SqliteDbContextFixture _fixture;

    private OverviewNoteSaveHarness(
        SqliteDbContextFixture fixture,
        OverviewModel model,
        Mock<ICalendarTextEntryService> textEntries,
        List<(string Action, string EntityType, int? EntityId, string Description, string? Details)> auditEntries,
        List<(string Group, CalendarNoteChangedEvent Event)> noteEvents)
    {
        _fixture = fixture;
        Model = model;
        TextEntries = textEntries;
        AuditEntries = auditEntries;
        NoteEvents = noteEvents;
    }

    public OverviewModel Model { get; }

    /// <summary>The mocked text-entry service, so a test can verify what the page handed to the save / delete call.</summary>
    public Mock<ICalendarTextEntryService> TextEntries { get; }

    /// <summary>Every <c>LogAsync(action, entityType, entityId, description, details)</c> call, in order.</summary>
    public List<(string Action, string EntityType, int? EntityId, string Description, string? Details)> AuditEntries { get; }

    /// <summary>Every <c>NotifyNoteChangedAsync(group, event)</c> call, in order.</summary>
    public List<(string Group, CalendarNoteChangedEvent Event)> NoteEvents { get; }

    public static async Task<OverviewNoteSaveHarness> CreateAsync(bool noteAlreadyExisted = false)
    {
        var fixture = await SqliteDbContextFixture.CreateAsync();
        fixture.Db.Companies.Add(new Company { Id = CompanyId, Name = "A", Slug = "a", DisplayName = "A" });
        fixture.Db.Users.Add(new AppUser
        {
            Id = TargetUserId, Email = "t@test", DisplayName = "Target", CompanyId = CompanyId, IsActive = true
        });
        await fixture.Db.SaveChangesAsync();

        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(CallerId, "WriteOverviewNotes")).ReturnsAsync(true);

        var tenantResolver = new Mock<ITenantResolver>();
        tenantResolver.Setup(t => t.GetCurrentTenantId()).Returns(CompanyId);

        var textEntries = new Mock<ICalendarTextEntryService>();
        textEntries
            .Setup(s => s.SetOverviewNoteAsync(TargetUserId, It.IsAny<DateOnly>(), CompanyId, It.IsAny<string>(), CallerId))
            .ReturnsAsync(() => new CalendarTextEntry
            {
                Id = SavedNoteId,
                UserId = TargetUserId,
                CompanyId = CompanyId,
                UpdatedAt = noteAlreadyExisted ? DateTime.UtcNow : null,
            });
        textEntries
            .Setup(s => s.DeleteOverviewNoteAsync(TargetUserId, It.IsAny<DateOnly>(), CompanyId))
            .ReturnsAsync(true);

        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));

        var auditEntries = new List<(string Action, string EntityType, int? EntityId, string Description, string? Details)>();
        var audit = new Mock<IAuditLogService>();
        audit
            .Setup(a => a.LogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Callback<string, string, int?, string, string?>((action, entityType, entityId, description, details) =>
                auditEntries.Add((action, entityType, entityId, description, details)))
            .Returns(Task.CompletedTask);

        var noteEvents = new List<(string Group, CalendarNoteChangedEvent Event)>();
        var notifications = new Mock<ICalendarNotificationService>();
        notifications
            .Setup(n => n.NotifyNoteChangedAsync(It.IsAny<string>(), It.IsAny<CalendarNoteChangedEvent>()))
            .Callback<string, CalendarNoteChangedEvent>((group, evt) => noteEvents.Add((group, evt)))
            .Returns(Task.CompletedTask);

        var model = new OverviewModel(
            db: fixture.Db,
            textEntryService: textEntries.Object,
            grantService: grants.Object,
            companyContext: Mock.Of<ICompanyContext>(),
            localizer: localizer.Object,
            companyLocalizationService: Mock.Of<ICompanyLocalizationService>(),
            tenantResolver: tenantResolver.Object,
            auditLogService: audit.Object,
            notificationService: notifications.Object,
            calendarBuilder: Mock.Of<IOverviewCalendarBuilder>(),
            logger: NullLogger<OverviewModel>.Instance)
        {
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.NameIdentifier, CallerId.ToString(CultureInfo.InvariantCulture)) }, "test")),
                },
            },
        };

        return new OverviewNoteSaveHarness(fixture, model, textEntries, auditEntries, noteEvents);
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();
}
