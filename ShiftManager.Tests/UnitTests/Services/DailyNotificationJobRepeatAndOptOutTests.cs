using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Results;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-13b / D11 re-review (I-1, I-2, I-3). Once the daily digest job finds people (D11), three latent defects of the mail
/// path go live; each is pinned here against the real job, a real SQLite database, a real tenant resolver without HttpContext
/// and the real <see cref="NotificationService"/>.
/// <list type="bullet">
/// <item>I-1: the finder's window is +-15 minutes (30 minutes wide) and the job ticks every 15 minutes, so a person is "due"
/// at two ticks; nothing recorded "already sent today". The durable record used is the e-mail log row the real pipeline writes
/// for every delivered mail (<c>EmailBackgroundProcessor</c> -> <c>MailService.SendMailDirectAsync</c> -> the finally block ->
/// <c>EmailApiLogService.LogEmailApiCallAsync</c>): same address, same subject (it carries the date), delivered today.
/// The mail sink below writes that same row through the real <see cref="EmailApiLogService"/>, so the dedupe is proven
/// across job instances (a restart inside the window does not resend).</item>
/// <item>I-2: the one-click opt-out (<c>/N/Quiet</c>) created a preference row with the model default
/// <c>ReceiveDailyDigest = true</c>: a person who asked for fewer e-mails was subscribed to a NEW daily e-mail.</item>
/// <item>I-3: a deactivated user kept their preference rows and was still mailed.</item>
/// </list>
/// </summary>
public sealed class DailyNotificationJobRepeatAndOptOutTests : IDisposable
{
    private static readonly DateOnly UtcToday = DateOnly.FromDateTime(DateTime.UtcNow);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();
    private readonly List<(string To, string Subject, string Body)> _mails = new();

    /// <summary>When false the sink "fails to deliver": the pipeline logs a Success = false row.</summary>
    private bool _deliveryOk = true;

    public void Dispose() => _world.Dispose();

    private static string Email(int userId) => $"u{userId}@p009.test";

    private static TimeOnly NowUtc(double plusHours = 0) => TimeOnly.FromDateTime(DateTime.UtcNow.AddHours(plusHours));

    private async Task SeedPreferenceAsync(int userId, int desk, double plusHours = 0, bool digestContent = true, bool reminder = false)
    {
        _world.Db.DailyNotificationPreferences.Add(new DailyNotificationPreference
        {
            CompanyId = desk,
            UserId = userId,
            IsActive = true,
            ReceiveDailyDigest = true,
            PreferredTime = NowUtc(plusHours),
            IncludeUpcomingShifts = digestContent,
            IncludePendingRequests = false,
            IncludeChores = false,
            IncludeOnDuty = false,
            RemindBeforeShifts = reminder,
            RemindBeforeChores = false,
            RemindBeforeOnDuty = false
        });
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
    }

    private async Task SetPreferredTimeAsync(TimeOnly time, int? desk = null)
    {
        var rows = await _world.Db.DailyNotificationPreferences.IgnoreQueryFilters()
            .Where(p => desk == null || p.CompanyId == desk).ToListAsync();
        foreach (var row in rows) row.PreferredTime = time;
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
    }

    private void SeedTomorrowsShiftOf(int userId, int desk)
        => _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(1), desk, (userId, desk));

    /// <summary>What the real pipeline does after it delivers (or fails to deliver) a queued mail.</summary>
    private void LogLikeThePipeline(string to, string subject, int desk, bool success)
    {
        using var db = new AppDbContext(_world.World.Options, new PersonShiftWorld.PinnedDeskTenant(desk));
        new EmailApiLogService(db, NullLogger<EmailApiLogService>.Instance)
            .LogEmailApiCallAsync("test://mail", "POST", new Dictionary<string, string>(), "", success ? 200 : 500,
                null, null, to, subject, success, success ? null : "HTTP 500", 1, null, desk)
            .GetAwaiter().GetResult();
    }

    /// <summary>The job as the host builds it. Every call is a NEW job and a NEW service provider (= a process restart).</summary>
    private DailyNotificationJob BuildJob()
    {
        var texts = new Dictionary<string, string>
        {
            ["Email_DailyDigestSubject"] = "Daily Digest - {0}",
            ["Email_ReminderSubject"] = "Reminder: Assignments Tomorrow ({0})"
        };
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(x => x[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, texts.TryGetValue(k, out var t) ? t : k));
        localizer.Setup(x => x[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));

        var localization = new Mock<ILocalizationService>();
        localization.Setup(l => l.FormatMediumDate(It.IsAny<DateOnly>())).Returns<DateOnly>(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        localization.Setup(l => l.FormatTime(It.IsAny<TimeOnly>())).Returns<TimeOnly>(t => t.ToString("HH:mm", CultureInfo.InvariantCulture));
        localization.Setup(l => l.FormatDateTime(It.IsAny<DateTime>())).Returns<DateTime>(d => d.ToString("s", CultureInfo.InvariantCulture));

        var companyLocalization = new Mock<ICompanyLocalizationService>();
        companyLocalization.Setup(c => c.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);

        var services = new ServiceCollection();
        services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor()); // HttpContext == null: a background job
        services.AddScoped<ITenantResolver>(sp => new TenantResolver(sp.GetRequiredService<IHttpContextAccessor>()));
        services.AddScoped(sp => new AppDbContext(_world.World.Options, sp.GetRequiredService<ITenantResolver>()));
        services.AddScoped<IMailService>(sp =>
        {
            var tenant = sp.GetRequiredService<ITenantResolver>();
            var mail = new Mock<IMailService>();
            mail.Setup(m => m.SendMailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
                .Callback<string, string, string, int>((to, subject, body, _) =>
                {
                    _mails.Add((to, subject, body));
                    LogLikeThePipeline(to, subject, tenant.GetCurrentTenantId(), _deliveryOk);
                })
                .ReturnsAsync(() => OperationResult.Ok());
            return mail.Object;
        });
        services.AddScoped<INotificationService>(sp => new NotificationService(
            sp.GetRequiredService<AppDbContext>(), NullLogger<NotificationService>.Instance,
            sp.GetRequiredService<ITenantResolver>(), sp.GetRequiredService<IMailService>(), localizer.Object,
            Mock.Of<IConfiguration>(), localization.Object, companyLocalization.Object));

        return new DailyNotificationJob(services.BuildServiceProvider(), NullLogger<DailyNotificationJob>.Instance);
    }

    private static Task RunAsync(DailyNotificationJob job) => job.ProcessDailyDigestsAsync(CancellationToken.None);

    // ---- I-1: at most one digest and one day-before reminder per person per day ---------------------------------------

    [Fact]
    public async Task TwoTicksInsideTheWindow_MailTheDigestOnce_EvenAcrossARestart()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);

        await RunAsync(BuildJob());
        await RunAsync(BuildJob()); // the next tick, 15 minutes later, in a NEW process: still inside the +-15 minute window

        _mails.Should().ContainSingle("the second tick finds the person due again but the digest was already delivered today");
    }

    [Fact]
    public async Task TwoTicksInsideTheWindow_MailTheDayBeforeReminderOnce()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, digestContent: false, reminder: true);

        await RunAsync(BuildJob());
        await RunAsync(BuildJob());

        _mails.Should().ContainSingle().Which.Subject.Should().StartWith("Reminder");
    }

    [Fact]
    public async Task DigestAndReminder_AreEachMailedOnce_OverTwoTicks()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, reminder: true);

        await RunAsync(BuildJob());
        _mails.Should().HaveCount(2, "one digest and one reminder on the first tick");
        await RunAsync(BuildJob());

        _mails.Select(m => m.Subject.Split(' ')[0]).Should().BeEquivalentTo(new[] { "Daily", "Reminder:" },
            "a delivered digest does not block the reminder, and neither is repeated");
    }

    [Fact]
    public async Task AFailedDelivery_IsTriedAgainOnTheNextTick()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);

        _deliveryOk = false;
        await RunAsync(BuildJob());
        _deliveryOk = true;
        await RunAsync(BuildJob());
        await RunAsync(BuildJob());

        _mails.Should().HaveCount(2, "the failed attempt, then exactly one successful delivery; only a delivered mail counts as sent");
    }

    [Fact]
    public async Task APersonWithADifferentTimeOnEachDesk_GetsOneDigestPerDay_NotOnePerDesk()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        // Tick 1: only the Own-desk preference is due. Tick 2 (later in the day): only the Foreign-desk one is.
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Foreign, plusHours: 12);

        await RunAsync(BuildJob());
        await SetPreferredTimeAsync(NowUtc(12), PersonShiftWorld.Own);
        await SetPreferredTimeAsync(NowUtc(), PersonShiftWorld.Foreign);
        await RunAsync(BuildJob());

        _mails.Should().ContainSingle("one digest per PERSON per day, whichever desk's preference was due");
    }

    [Fact]
    public async Task AnotherPersonsDeliveredDigest_NeverBlocksMine()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        SeedTomorrowsShiftOf(PersonShiftWorld.Other, PersonShiftWorld.Foreign);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);

        await RunAsync(BuildJob());
        await SeedPreferenceAsync(PersonShiftWorld.Other, PersonShiftWorld.Foreign); // joins the window on the next tick
        await RunAsync(BuildJob());

        _mails.Select(m => m.To).Should().Equal(Email(PersonShiftWorld.Viewer), Email(PersonShiftWorld.Other));
    }

    [Fact]
    public async Task ADeliveryFromBeforeTodayWithTheSameSubject_DoesNotBlockTodaysDigest()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        LogLikeThePipeline(Email(PersonShiftWorld.Viewer), $"Daily Digest - {UtcToday:yyyy-MM-dd}", PersonShiftWorld.Own, success: true);
        foreach (var log in await _world.Db.EmailApiLogs.IgnoreQueryFilters().ToListAsync())
            log.Timestamp = DateTime.UtcNow.Date.AddMinutes(-5);
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();

        await RunAsync(BuildJob());

        _mails.Should().ContainSingle("only a mail delivered since today's UTC midnight counts as 'already sent today'");
    }

    // ---- I-2: the one-click opt-out must not subscribe anyone to the digest -------------------------------------------

    private NotificationPreferenceService Preferences()
        => new(_world.Db, NullLogger<NotificationPreferenceService>.Instance);

    [Fact]
    public async Task QuietOptOut_WithNoPriorRow_CreatesTheRowWithTheDigestAndTheRemindersOff()
    {
        await Preferences().SetEngagementModeAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, EngagementMode.Quiet);

        var row = await _world.Db.DailyNotificationPreferences.IgnoreQueryFilters()
            .SingleAsync(p => p.UserId == PersonShiftWorld.Viewer && p.CompanyId == PersonShiftWorld.Own);
        row.EngagementMode.Should().Be(EngagementMode.Quiet);
        row.ReceiveDailyDigest.Should().BeFalse("the person never opted in to a digest; she asked for FEWER e-mails");
        row.RemindBeforeShifts.Should().BeFalse();
        row.RemindBeforeChores.Should().BeFalse();
        row.RemindBeforeOnDuty.Should().BeFalse();
    }

    [Fact]
    public async Task QuietOptOut_ThenTheJob_SendsThatPersonNothing()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await Preferences().SetEngagementModeAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, EngagementMode.Quiet);
        // Make the row "due" now, so that only the digest flag keeps the mail away.
        await SetPreferredTimeAsync(NowUtc());

        await RunAsync(BuildJob());

        _mails.Should().BeEmpty();
    }

    [Fact]
    public async Task QuietOptOut_KeepsAnExistingDigestSubscription_AsItWas()
    {
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);

        await Preferences().SetEngagementModeAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, EngagementMode.Quiet);

        var row = await _world.Db.DailyNotificationPreferences.IgnoreQueryFilters()
            .SingleAsync(p => p.UserId == PersonShiftWorld.Viewer && p.CompanyId == PersonShiftWorld.Own);
        row.ReceiveDailyDigest.Should().BeTrue("Quiet changes instant e-mails only; an existing, deliberate digest subscription is untouched");
    }

    // ---- D21: a person in Quiet mode gets no digest and no reminder (the opt-out wins) --------------------------------

    [Fact]
    public async Task AQuietPerson_WithAnOldDigestSubscription_GetsNoDigest()
    {
        // The old rows: created by the opt-out path before I-2, digest ON, now Quiet. No data is touched; the send path refuses.
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await Preferences().SetEngagementModeAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, EngagementMode.Quiet);

        await RunAsync(BuildJob());

        _mails.Should().BeEmpty("Quiet means no daily digest: the opt-out wins over a digest subscription");
    }

    [Fact]
    public async Task AQuietPerson_GetsNoDayBeforeReminder()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, digestContent: false, reminder: true);
        await Preferences().SetEngagementModeAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, EngagementMode.Quiet);

        await RunAsync(BuildJob());

        _mails.Should().BeEmpty();
    }

    [Fact]
    public async Task APersonQuietOnHerHomeDesk_IsNotMailedUnderHerSecondDesk_EitherDeskIsDue()
    {
        // Engagement is stored on the home desk's row (the opt-out link resolves the person's own desk); a second-desk row that
        // is still "Engaged" must not bring the digest back: the opt-out is the PERSON's.
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Foreign);
        await Preferences().SetEngagementModeAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, EngagementMode.Quiet);

        await RunAsync(BuildJob());

        _mails.Should().BeEmpty();
    }

    [Fact]
    public async Task AReEngagedPerson_GetsTheDigestAgain()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await Preferences().SetEngagementModeAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, EngagementMode.Quiet);
        await Preferences().SetEngagementModeAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, EngagementMode.Engaged);

        await RunAsync(BuildJob());

        _mails.Should().ContainSingle("undoing the opt-out (Engaged) restores the subscription the person still has");
    }

    private NotificationService FinderOn(int desk)
    {
        var db = new AppDbContext(_world.World.Options, new PersonShiftWorld.PinnedDeskTenant(desk));
        return new NotificationService(db, NullLogger<NotificationService>.Instance, new PersonShiftWorld.PinnedDeskTenant(desk),
            Mock.Of<IMailService>(), Mock.Of<IStringLocalizer<SharedResources>>(), Mock.Of<IConfiguration>(),
            Mock.Of<ILocalizationService>(), Mock.Of<ICompanyLocalizationService>());
    }

    [Fact]
    public async Task TheFinder_LeavesOutAQuietPerson_AndKeepsAnEngagedOne()
    {
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Colleague, PersonShiftWorld.Own);
        await Preferences().SetEngagementModeAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, EngagementMode.Quiet);

        var due = await FinderOn(PersonShiftWorld.Own).GetUsersForDailyDigestAsync(NowUtc(), PersonShiftWorld.Own);

        due.Should().Equal(PersonShiftWorld.Colleague);
    }

    [Fact]
    public async Task TheFinder_LeavesOutADeactivatedPerson()
    {
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Colleague, PersonShiftWorld.Own);
        await DeactivateAsync(PersonShiftWorld.Viewer);

        var due = await FinderOn(PersonShiftWorld.Own).GetUsersForDailyDigestAsync(NowUtc(), PersonShiftWorld.Own);

        due.Should().Equal(PersonShiftWorld.Colleague);
    }

    // ---- I-3: a deactivated user gets neither the digest nor the reminder ---------------------------------------------

    private async Task DeactivateAsync(int userId)
    {
        (await _world.Db.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == userId)).IsActive = false;
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task ADeactivatedUser_GetsNoDigest()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await DeactivateAsync(PersonShiftWorld.Viewer);

        await RunAsync(BuildJob());

        _mails.Should().BeEmpty("deactivating a user keeps the preference rows; they must not be mailed");
    }

    [Fact]
    public async Task ADeactivatedUser_GetsNoDayBeforeReminder()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, digestContent: false, reminder: true);
        await DeactivateAsync(PersonShiftWorld.Viewer);

        await RunAsync(BuildJob());

        _mails.Should().BeEmpty();
    }
}
