using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Results;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-13b follow-up (D11): the daily digest job runs with NO HttpContext, so the real <see cref="TenantResolver"/> answers 0
/// and the tenant filter on <c>DailyNotificationPreferences</c> hid every row: the job found nobody and nobody got a digest.
/// This drives the real job (<c>ProcessDailyDigestsAsync</c>) against a real SQLite database through a real DI scope with the
/// real tenant resolver and a real <see cref="NotificationService"/>; only the mail sink is captured.
/// The multi-desk rule: a person with a preference row on two desks (one row per user and desk) gets ONE digest per run.
/// </summary>
public sealed class DailyNotificationJobDigestTests : IDisposable
{
    private static readonly DateOnly UtcToday = DateOnly.FromDateTime(DateTime.UtcNow);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();
    private readonly List<(string To, string Body)> _mails = new();

    public void Dispose() => _world.Dispose();

    private async Task SeedPreferenceAsync(int userId, int desk)
    {
        _world.Db.DailyNotificationPreferences.Add(new DailyNotificationPreference
        {
            CompanyId = desk,
            UserId = userId,
            IsActive = true,
            ReceiveDailyDigest = true,
            // The job reads the UTC clock; the window is +-15 minutes, so "now" is always inside it.
            PreferredTime = TimeOnly.FromDateTime(DateTime.UtcNow),
            IncludeUpcomingShifts = true,
            IncludePendingRequests = false,
            IncludeChores = false,
            IncludeOnDuty = false,
            RemindBeforeShifts = false,
            RemindBeforeChores = false,
            RemindBeforeOnDuty = false
        });
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
    }

    /// <summary>The job as the host builds it: scoped real tenant resolver (no HttpContext), scoped context and notification service.</summary>
    private DailyNotificationJob BuildJob()
    {
        var mail = new Mock<IMailService>();
        mail.Setup(m => m.SendMailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .Callback<string, string, string, int>((to, _, body, _) => _mails.Add((to, body)))
            .ReturnsAsync(OperationResult.Ok());

        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(x => x[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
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
        services.AddScoped<INotificationService>(sp => new NotificationService(
            sp.GetRequiredService<AppDbContext>(), NullLogger<NotificationService>.Instance,
            sp.GetRequiredService<ITenantResolver>(), mail.Object, localizer.Object,
            Mock.Of<IConfiguration>(), localization.Object, companyLocalization.Object));

        return new DailyNotificationJob(services.BuildServiceProvider(), NullLogger<DailyNotificationJob>.Instance);
    }

    private void SeedTomorrowsShiftOf(int userId, int desk)
        => _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(1), desk, (userId, desk));

    [Fact]
    public async Task TheJob_WithNoTenantContext_FindsTheUserOnTheirDesk_AndSendsTheDigest()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);

        await BuildJob().ProcessDailyDigestsAsync(CancellationToken.None);

        _mails.Should().ContainSingle("the digest reaches the user although the job has no HttpContext (tenant 0)");
        _mails[0].To.Should().Be($"u{PersonShiftWorld.Viewer}@p009.test");
    }

    [Fact]
    public async Task TheJob_TwoUsersOnTwoDifferentDesks_BothGetTheirDigest()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        SeedTomorrowsShiftOf(PersonShiftWorld.Other, PersonShiftWorld.Foreign);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Other, PersonShiftWorld.Foreign);

        await BuildJob().ProcessDailyDigestsAsync(CancellationToken.None);

        _mails.Select(m => m.To).Should().BeEquivalentTo(new[]
        {
            $"u{PersonShiftWorld.Viewer}@p009.test",
            $"u{PersonShiftWorld.Other}@p009.test"
        }, "each desk's user is found under their own desk's tenant");
    }

    [Fact]
    public async Task TheJob_AUserWithAPreferenceOnTwoDesks_GetsExactlyOneDigestPerRun()
    {
        SeedTomorrowsShiftOf(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Foreign);

        await BuildJob().ProcessDailyDigestsAsync(CancellationToken.None);

        _mails.Should().ContainSingle("one digest per person per run, not one per desk preference row");
    }

    [Fact]
    public async Task TheJob_ADeskWithNoPreferenceRows_SendsNothing_AndDoesNotThrow()
    {
        await BuildJob().ProcessDailyDigestsAsync(CancellationToken.None);

        _mails.Should().BeEmpty();
    }
}
