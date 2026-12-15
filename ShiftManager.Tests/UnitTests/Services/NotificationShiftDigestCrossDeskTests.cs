using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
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
/// PT-13b (O4c, PD-1): the daily digest and the day-before reminder are about the PERSON. They read the person's
/// assignments with <c>sa.CompanyId == companyId</c> under the tenant filter on the instance, so a user was not told about
/// a shift on an instance stamped with another desk (talia: three upcoming shifts, the mail listed one). Real SQLite,
/// tenant = the desk the digest is sent for; the mail body is captured at the mail sink.
/// </summary>
public sealed class NotificationShiftDigestCrossDeskTests : IDisposable
{
    private static readonly DateOnly UtcToday = DateOnly.FromDateTime(DateTime.UtcNow);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private async Task SeedPreferenceAsync(int userId, int desk, bool digest, bool remindShifts)
    {
        _world.Db.DailyNotificationPreferences.Add(new DailyNotificationPreference
        {
            CompanyId = desk,
            UserId = userId,
            IsActive = true,
            ReceiveDailyDigest = digest,
            IncludeUpcomingShifts = true,
            IncludePendingRequests = false,
            IncludeChores = false,
            IncludeOnDuty = false,
            RemindBeforeShifts = remindShifts,
            RemindBeforeChores = false,
            RemindBeforeOnDuty = false
        });
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
    }

    private (NotificationService Service, AppDbContext Db, List<string> Bodies) Build(int deskId)
    {
        var db = _world.ForDesk(deskId);
        var bodies = new List<string>();
        var mail = new Mock<IMailService>();
        mail.Setup(m => m.SendMailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .Callback<string, string, string, int>((_, _, body, _) => bodies.Add(body))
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

        var service = new NotificationService(db, NullLogger<NotificationService>.Instance,
            new PersonShiftWorld.PinnedDeskTenant(deskId), mail.Object, localizer.Object,
            Mock.Of<IConfiguration>(), localization.Object, companyLocalization.Object);
        return (service, db, bodies);
    }

    /// <summary>Talia's three upcoming shifts (two on HQ-stamped instances) plus another desk's person on a fourth day.</summary>
    private void SeedTaliasUpcomingWeek(int firstOffset)
    {
        _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(firstOffset), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(firstOffset + 1), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(firstOffset + 2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(firstOffset + 3), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
    }

    private static int ListItems(string body)
        => body.Split("<li>", StringSplitOptions.None).Length - 1;

    [Fact]
    public async Task DailyDigest_ListsAllThreeUpcomingShifts_TwoOnInstancesStampedWithTheHqDesk()
    {
        SeedTaliasUpcomingWeek(firstOffset: 1);
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, digest: true, remindShifts: false);
        var (service, db, bodies) = Build(PersonShiftWorld.Own);
        using var _ = db;

        var sent = await service.SendDailyDigestAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);

        sent.Should().BeTrue();
        bodies.Should().ContainSingle("the digest has content: her three shifts");
        ListItems(bodies[0]).Should().Be(3, "three shifts of hers; the other desk's person and the other days' rows are not hers");
    }

    [Fact]
    public async Task DailyDigest_AnotherPersonsShiftsNeverAppear()
    {
        SeedTaliasUpcomingWeek(firstOffset: 1);
        await SeedPreferenceAsync(PersonShiftWorld.Other, PersonShiftWorld.Own, digest: true, remindShifts: false);
        var (service, db, bodies) = Build(PersonShiftWorld.Own);
        using var _ = db;

        await service.SendDailyDigestAsync(PersonShiftWorld.Other, PersonShiftWorld.Own);

        bodies.Should().ContainSingle();
        ListItems(bodies[0]).Should().Be(2, "the other person has two rows (the HQ-stamped first day, the Own-stamped last); none of talia's");
    }

    [Fact]
    public async Task DailyDigest_SingleDeskUser_StillGetsTheShiftOnTheirOwnDesk()
    {
        _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(1), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, digest: true, remindShifts: false);
        var (service, db, bodies) = Build(PersonShiftWorld.Own);
        using var _ = db;

        await service.SendDailyDigestAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);

        ListItems(bodies.Single()).Should().Be(1);
    }

    [Fact]
    public async Task DayBeforeReminder_MentionsTomorrowsShiftOnTheHqStampedInstance()
    {
        _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(1), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, digest: false, remindShifts: true);
        var (service, db, bodies) = Build(PersonShiftWorld.Own);
        using var _ = db;

        await service.SendDayBeforeRemindersAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);

        bodies.Should().ContainSingle("a reminder is about the person: tomorrow's shift is hers whichever desk stamped the instance");
        ListItems(bodies[0]).Should().Be(1);
    }

    [Fact]
    public async Task DayBeforeReminder_NeverMentionsAnotherPersonsShift()
    {
        _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(1), PersonShiftWorld.Hq, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        await SeedPreferenceAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own, digest: false, remindShifts: true);
        var (service, db, bodies) = Build(PersonShiftWorld.Own);
        using var _ = db;

        await service.SendDayBeforeRemindersAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own);

        bodies.Should().BeEmpty("nothing of hers is tomorrow, so no reminder is sent");
    }
}
