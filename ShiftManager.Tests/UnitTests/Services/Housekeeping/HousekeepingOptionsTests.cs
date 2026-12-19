using FluentAssertions;
using Microsoft.Extensions.Configuration;
using ShiftManager.Services.Housekeeping;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Housekeeping;

/// <summary>PT-27/28/30: the <c>Housekeeping</c> configuration section. Every default is the safe one.</summary>
public sealed class HousekeepingOptionsTests
{
    private const string Root = @"C:\App";

    private static HousekeepingOptions From(params (string Key, string? Value)[] values) =>
        HousekeepingOptions.From(
            new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => "Housekeeping:" + v.Key, v => v.Value)).Build(),
            Root);

    [Fact]
    public void Defaults_AreDryRun_0330_TheArchivesFolderUnderTheContentRoot_MonthlyVacuum()
    {
        var o = From();

        o.Mode.Should().Be(HousekeepingMode.DryRun);
        o.RunAt.Should().Be(new TimeOnly(3, 30));
        o.ArchiveDirectory.Should().Be(Path.Combine(Root, "Archives", "housekeeping"));
        o.Vacuum.Should().Be(HousekeepingVacuumMode.Monthly);
        o.VacuumWindowStart.Should().Be(new TimeOnly(3, 30));
        o.VacuumWindowEnd.Should().Be(new TimeOnly(5, 0));
        o.NotificationRetentionDays.Should().Be(90);
        o.RevisionsKept.Should().Be(20);
        o.RevisionRetentionDays.Should().Be(90);
        o.TelemetryRetentionDays.Should().Be(30);
    }

    [Theory]
    [InlineData("Off", HousekeepingMode.Off)]
    [InlineData("off", HousekeepingMode.Off)]
    [InlineData("DryRun", HousekeepingMode.DryRun)]
    [InlineData("Apply", HousekeepingMode.Apply)]
    [InlineData(" apply ", HousekeepingMode.Apply)]
    [InlineData("Applyy", HousekeepingMode.DryRun)]
    [InlineData("7", HousekeepingMode.DryRun)]
    [InlineData("-1", HousekeepingMode.DryRun)]
    [InlineData("", HousekeepingMode.DryRun)]
    [InlineData(null, HousekeepingMode.DryRun)]
    public void Mode_IsReadByName_AndAnythingUnknownIsADryRun(string? value, HousekeepingMode expected)
    {
        From(("Mode", value)).Mode.Should().Be(expected);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("many")]
    [InlineData("")]
    public void RevisionsKept_BelowOne_OrUnreadable_FallsBackTo20_SoApplyCanNeverKeepNothing(string value)
    {
        From(("RevisionsKept", value)).RevisionsKept.Should().Be(20);
    }

    [Theory]
    [InlineData("Off", HousekeepingVacuumMode.Off)]
    [InlineData("monthly", HousekeepingVacuumMode.Monthly)]
    [InlineData("daily", HousekeepingVacuumMode.Monthly)]
    [InlineData("9", HousekeepingVacuumMode.Monthly)]
    public void Vacuum_IsOffOrMonthly_Default_Monthly(string value, HousekeepingVacuumMode expected)
    {
        From(("Vacuum", value)).Vacuum.Should().Be(expected);
    }

    [Theory]
    [InlineData("04:15", 4, 15)]
    [InlineData("4:05", 4, 5)]
    [InlineData("23:59", 23, 59)]
    [InlineData("25:00", 3, 30)]
    [InlineData("noon", 3, 30)]
    [InlineData("", 3, 30)]
    public void RunAt_IsALocalTime_OrTheDefault(string value, int hour, int minute)
    {
        From(("RunAt", value)).RunAt.Should().Be(new TimeOnly(hour, minute));
    }

    [Theory]
    [InlineData("03:30-05:00", 3, 30, 5, 0)]
    [InlineData("02:00\u201304:30", 2, 0, 4, 30)]
    [InlineData(" 1:00 - 2:00 ", 1, 0, 2, 0)]
    [InlineData("05:00-03:30", 3, 30, 5, 0)]
    [InlineData("garbage", 3, 30, 5, 0)]
    public void VacuumWindow_IsStartDashEnd_OrTheDefault(string value, int sh, int sm, int eh, int em)
    {
        var o = From(("VacuumWindow", value));

        o.VacuumWindowStart.Should().Be(new TimeOnly(sh, sm));
        o.VacuumWindowEnd.Should().Be(new TimeOnly(eh, em));
    }

    [Fact]
    public void ArchiveDirectory_RelativeIsAnchoredAtTheContentRoot_AbsoluteIsKept()
    {
        From(("ArchiveDirectory", "Keep\\Zips")).ArchiveDirectory.Should().Be(Path.GetFullPath(@"C:\App\Keep\Zips"));
        From(("ArchiveDirectory", @"D:\Archive")).ArchiveDirectory.Should().Be(@"D:\Archive");
    }

    [Theory]
    [InlineData("45", 45)]
    [InlineData("0", 90)]
    [InlineData("-3", 90)]
    [InlineData("many", 90)]
    public void TheCounts_MustBePositive_OtherwiseTheDefault(string value, int expected)
    {
        From(("NotificationRetentionDays", value)).NotificationRetentionDays.Should().Be(expected);
    }

    [Fact]
    public void TheSettings_ReadTheConfigurationAtEveryUse_SoAFlipNeedsNoRestart()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Housekeeping:Mode"] = "DryRun" }).Build();
        var settings = new HousekeepingSettings(config, Root);
        settings.Current.Mode.Should().Be(HousekeepingMode.DryRun);

        config["Housekeeping:Mode"] = "Apply";

        settings.Current.Mode.Should().Be(HousekeepingMode.Apply);
    }

    [Fact]
    public void TheShippedAppsettings_ShipApply_WithTheDocumentedDefaults()
    {
        var json = CssTestHelpers.ReadRepoFile("appsettings.json");
        var config = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build();

        var o = HousekeepingOptions.From(config, Root);

        config["Housekeeping:Mode"].Should().Be("Apply", "the owner switched the shipped mode from DryRun to Apply after the delete rules were reviewed");
        o.Mode.Should().Be(HousekeepingMode.Apply);
        o.RunAt.Should().Be(new TimeOnly(3, 30));
        o.Vacuum.Should().Be(HousekeepingVacuumMode.Monthly);
        config["AuditLog:RetentionDays"].Should().BeNull("Q26 = A: the 365-day delete is retired, the key is gone");
    }
}
