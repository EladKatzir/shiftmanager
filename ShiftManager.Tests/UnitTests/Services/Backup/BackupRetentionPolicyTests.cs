using FluentAssertions;
using Microsoft.Extensions.Configuration;
using ShiftManager.Services.Backup;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 (R171): the retention rule, on names and times only. Defaults are the owner's: nightly 7 daily + 4 weekly +
/// 3 monthly, manual last 5, pre-restore and pre-purge last 3 each, pre-migration last 3 (Q27 = B).
/// "Today" in the walks is Wednesday 2026-12-16; weeks start on Monday.
/// </summary>
public sealed class BackupRetentionPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 3, 5, 0);
    private static readonly BackupRetentionOptions Defaults = new();

    private static BackupFileEntry Nightly(DateTime ts, string reason = "scheduled") =>
        new($"app.db.backup-{ts:yyyyMMdd-HHmmss}-{reason}.zip", BackupClass.Nightly, ts, 1000);

    private static BackupFileEntry Of(BackupClass kind, DateTime ts)
    {
        var name = kind switch
        {
            BackupClass.Manual => $"backup_{ts:yyyyMMdd_HHmmss}.db.zip",
            BackupClass.PreRestore => $"pre_restore_{ts:yyyyMMdd_HHmmss}.db.zip",
            BackupClass.PrePurge => $"pre_purge_{ts:yyyyMMdd_HHmmss}.db.zip",
            BackupClass.PreMigration => $"app.db.pre-migration-{ts:yyyyMMdd-HHmmss}",
            BackupClass.Unverified => $"app.db.unverified-{ts:yyyyMMdd-HHmmss}-scheduled.zip",
            _ => Nightly(ts).Name,
        };
        return new BackupFileEntry(name, kind, ts, 1000);
    }

    private static List<BackupFileEntry> EveryNight(int nights, DateTime lastNight)
    {
        var all = new List<BackupFileEntry>();
        for (var i = nights - 1; i >= 0; i--)
            all.Add(Nightly(lastNight.Date.AddDays(-i).AddHours(3)));
        return all;
    }

    private static List<string> Survivors(IReadOnlyList<BackupFileEntry> files, IReadOnlyList<string> deleted) =>
        files.Select(f => f.Name).Where(n => !deleted.Contains(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();

    // ---- nightly: 7 daily + 4 weekly + 3 monthly ---------------------------------------------------------------

    private static readonly DateTime[] ExpectedNightlySurvivorDays =
    {
        new(2026, 10, 31),                                                    // newest of October (3rd month)
        new(2026, 11, 29),                                                    // newest of the week Mon 23 Nov - Sun 29 Nov (4th week)
        new(2026, 11, 30),                                                    // newest of November (2nd month)
        new(2026, 12, 6),                                                     // newest of the week Mon 30 Nov - Sun 6 Dec (3rd week)
        new(2026, 12, 10), new(2026, 12, 11), new(2026, 12, 12),              // the last 7 days
        new(2026, 12, 13), new(2026, 12, 14), new(2026, 12, 15), new(2026, 12, 16),
    };

    [Fact]
    public void Nightly_OneBackupPerNightFor120Nights_LeavesExactlyTheSevenDailyFourWeeklyThreeMonthly()
    {
        var all = EveryNight(120, Now);

        var deleted = BackupRetentionPolicy.SelectForDeletion(all, Defaults, Now);

        var expected = ExpectedNightlySurvivorDays.Select(d => Nightly(d.AddHours(3)).Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Survivors(all, deleted).Should().Equal(expected);
        expected.Count.Should().BeLessThanOrEqualTo(7 + 4 + 3);
    }

    [Fact]
    public void Nightly_RunningThePolicyEveryNightForFourMonths_EndsOnTheSameSurvivors()
    {
        // The real job prunes after every backup: deleting early must never remove something a later run would keep.
        var folder = new List<BackupFileEntry>();
        for (var i = 119; i >= 0; i--)
        {
            var night = Now.Date.AddDays(-i).AddHours(3);
            folder.Add(Nightly(night));
            var deleted = BackupRetentionPolicy.SelectForDeletion(folder, Defaults, night.AddMinutes(5));
            folder.RemoveAll(f => deleted.Contains(f.Name));

            folder.Count.Should().BeLessThanOrEqualTo(7 + 4 + 3, "after the night of {0}", night);
        }

        folder.Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal)
            .Should().Equal(ExpectedNightlySurvivorDays.Select(d => Nightly(d.AddHours(3)).Name).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void Nightly_SeveralBackupsOnOneDay_KeepsOnlyTheNewestOfThatDay()
    {
        var startup = Nightly(new DateTime(2026, 12, 16, 1, 0, 0), "startup");
        var scheduled = Nightly(new DateTime(2026, 12, 16, 3, 0, 0));
        var yesterdayA = Nightly(new DateTime(2026, 12, 15, 9, 0, 0), "startup");
        var yesterdayB = Nightly(new DateTime(2026, 12, 15, 3, 0, 0));
        var all = new[] { startup, scheduled, yesterdayA, yesterdayB };

        var deleted = BackupRetentionPolicy.SelectForDeletion(all, Defaults, Now);

        // 16th: the 03:00 one is newer than the 01:00 one. 15th: the 09:00 startup backup is the newest.
        deleted.Should().BeEquivalentTo(new[] { startup.Name, yesterdayB.Name });
    }

    [Fact]
    public void Nightly_OnlyOldBackups_TheNewestIsStillKept()
    {
        var old1 = Nightly(new DateTime(2025, 1, 1, 3, 0, 0));
        var old2 = Nightly(new DateTime(2025, 1, 2, 3, 0, 0));

        var deleted = BackupRetentionPolicy.SelectForDeletion(new[] { old1, old2 }, Defaults, Now);

        deleted.Should().BeEquivalentTo(new[] { old1.Name }, "the newest backup of a kind is never deleted, however old it is");
    }

    [Fact]
    public void Nightly_FutureTimestamps_AreNeverDeleted_AndTonightsBackupKeepsItsPlace()
    {
        // The clock was set back after these were written (PT-29 fix round 1, I-1). They never count as "today", so
        // tonight's backup keeps its place; and a backup dated in the future is never deleted: with the clock wrong
        // the rotation cannot tell which backup is the old one.
        var tonight = Nightly(new DateTime(2026, 12, 16, 3, 0, 0));
        var older = Nightly(new DateTime(2026, 12, 15, 3, 0, 0));
        var future1 = Nightly(new DateTime(2026, 12, 30, 3, 0, 0));
        var future2 = Nightly(new DateTime(2026, 12, 31, 3, 0, 0));

        var deleted = BackupRetentionPolicy.SelectForDeletion(new[] { tonight, older, future1, future2 }, Defaults, Now);

        deleted.Should().BeEmpty();
    }

    [Theory]
    [InlineData(1, 0, 0, 1)]   // only the newest of today
    [InlineData(2, 0, 0, 2)]
    [InlineData(0, 0, 0, 1)]   // a zero or negative daily count is read as 1: the newest is always kept
    [InlineData(-5, -1, -1, 1)]
    public void Nightly_SmallOrInvalidCounts_NeverDeleteTheNewest(int daily, int weekly, int monthly, int expectedDailySurvivors)
    {
        var all = EveryNight(10, Now);

        var deleted = BackupRetentionPolicy.SelectForDeletion(all, new BackupRetentionOptions(daily, weekly, monthly), Now);

        var survivors = Survivors(all, deleted);
        survivors.Should().Contain(Nightly(Now.Date.AddHours(3)).Name);
        // weekly/monthly of 0 add nothing; with them both 0 the survivors are exactly the daily window.
        survivors.Count.Should().Be(expectedDailySurvivors);
    }

    [Fact]
    public void Nightly_CountsComeFromTheOptions()
    {
        var all = EveryNight(120, Now);

        var deleted = BackupRetentionPolicy.SelectForDeletion(all, new BackupRetentionOptions(Daily: 3, Weekly: 1, Monthly: 1), Now);

        // 14, 15, 16 Dec (daily); the 16th again (current week, current month).
        Survivors(all, deleted).Should().Equal(
            new[] { new DateTime(2026, 12, 14), new DateTime(2026, 12, 15), new DateTime(2026, 12, 16) }
                .Select(d => Nightly(d.AddHours(3)).Name).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void Nightly_WeeksStartOnMonday_SoSundayNightClosesTheWeek()
    {
        // Today is Wed 16 Dec. Sun 13 Dec is the last night of the previous week; Mon 7 Dec the first of the one before.
        var sun13 = Nightly(new DateTime(2026, 12, 13, 3, 0, 0));
        var mon7 = Nightly(new DateTime(2026, 12, 7, 3, 0, 0));
        var wed9 = Nightly(new DateTime(2026, 12, 9, 3, 0, 0));
        var tue8 = Nightly(new DateTime(2026, 12, 8, 3, 0, 0));
        var tonight = Nightly(new DateTime(2026, 12, 16, 3, 0, 0));
        var all = new[] { sun13, mon7, wed9, tue8, tonight };

        var deleted = BackupRetentionPolicy.SelectForDeletion(all, new BackupRetentionOptions(Daily: 1, Weekly: 3, Monthly: 0), Now);

        // Week of 7-13 Dec: Sunday 13 is its newest. Mon 7, Tue 8, Wed 9 are in no window.
        deleted.Should().BeEquivalentTo(new[] { mon7.Name, tue8.Name, wed9.Name });
    }

    // ---- the other kinds ----------------------------------------------------------------------------------------

    [Fact]
    public void Manual_KeepsTheNewestFive()
    {
        var all = Enumerable.Range(0, 9).Select(i => Of(BackupClass.Manual, Now.AddDays(-i))).ToList();

        var deleted = BackupRetentionPolicy.SelectForDeletion(all, Defaults, Now);

        deleted.Should().BeEquivalentTo(all.Skip(5).Select(f => f.Name));
        deleted.Should().HaveCount(4);
    }

    [Theory]
    [InlineData(BackupClass.PreRestore)]
    [InlineData(BackupClass.PrePurge)]
    [InlineData(BackupClass.PreMigration)]
    [InlineData(BackupClass.Unverified)]
    public void SafetyCopies_KeepTheNewestThree(BackupClass kind)
    {
        var all = Enumerable.Range(0, 7).Select(i => Of(kind, Now.AddHours(-i))).ToList();

        var deleted = BackupRetentionPolicy.SelectForDeletion(all, Defaults, Now);

        deleted.Should().BeEquivalentTo(all.Skip(3).Select(f => f.Name));
    }

    [Fact]
    public void EachKind_IsCountedOnItsOwn()
    {
        // Ten of every kind, all much newer than the nightly ones: no kind can push another one out.
        var all = new List<BackupFileEntry>();
        foreach (var kind in Enum.GetValues<BackupClass>())
            for (var i = 0; i < 10; i++)
                all.Add(Of(kind, Now.AddHours(-i)));

        var deleted = BackupRetentionPolicy.SelectForDeletion(all, new BackupRetentionOptions(Daily: 1, Weekly: 0, Monthly: 0), Now);

        var survivors = Survivors(all, deleted);
        survivors.Count(n => n.StartsWith("app.db.backup-", StringComparison.Ordinal)).Should().Be(1);   // daily=1: tonight's only
        survivors.Count(n => n.StartsWith("backup_", StringComparison.Ordinal)).Should().Be(5);
        survivors.Count(n => n.StartsWith("pre_restore_", StringComparison.Ordinal)).Should().Be(3);
        survivors.Count(n => n.StartsWith("pre_purge_", StringComparison.Ordinal)).Should().Be(3);
        survivors.Count(n => n.StartsWith("app.db.pre-migration-", StringComparison.Ordinal)).Should().Be(3);
        survivors.Count(n => n.StartsWith("app.db.unverified-", StringComparison.Ordinal)).Should().Be(3);   // PT-29 D15: its own counter
    }

    [Fact]
    public void SingleCountKinds_NeverDeleteTheNewest_EvenWithACountOfZero()
    {
        var all = new[] { Of(BackupClass.Manual, Now.AddDays(-2)), Of(BackupClass.Manual, Now.AddDays(-1)) };

        var deleted = BackupRetentionPolicy.SelectForDeletion(all, new BackupRetentionOptions(Manual: 0), Now);

        deleted.Should().BeEquivalentTo(new[] { all[0].Name });
    }

    [Fact]
    public void Empty_And_SingleFile_SelectNothing()
    {
        BackupRetentionPolicy.SelectForDeletion(Array.Empty<BackupFileEntry>(), Defaults, Now).Should().BeEmpty();
        BackupRetentionPolicy.SelectForDeletion(new[] { Of(BackupClass.PrePurge, Now.AddYears(-3)) }, Defaults, Now).Should().BeEmpty();
    }

    [Fact]
    public void ResultIsSortedByName_SoTheOutcomeDoesNotDependOnTheInputOrder()
    {
        var all = EveryNight(60, Now);
        var shuffled = all.OrderBy(f => f.Name.GetHashCode(StringComparison.Ordinal)).ToList();

        var a = BackupRetentionPolicy.SelectForDeletion(all, Defaults, Now);
        var b = BackupRetentionPolicy.SelectForDeletion(shuffled, Defaults, Now);

        b.Should().Equal(a);
        a.Should().BeInAscendingOrder(StringComparer.Ordinal);
    }

    // ---- options ------------------------------------------------------------------------------------------------

    [Fact]
    public void Options_DefaultsAreTheOwnersDecision()
    {
        var o = new BackupRetentionOptions();

        (o.Daily, o.Weekly, o.Monthly, o.Manual, o.Safety, o.PreMigration).Should().Be((7, 4, 3, 5, 3, 3));
    }

    [Fact]
    public void Options_FromConfiguration_ReadsBackupRetentionKeys_AndKeepsDefaultsForTheRest()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Backup:Retention:Daily"] = "10",
                ["Backup:Retention:Manual"] = "8",
                ["Backup:Retention:Weekly"] = "not a number",
                ["Backup:RetentionDays"] = "14",   // the dead key of appsettings.Production.json: never read
            })
            .Build();

        var o = BackupRetentionOptions.From(config);

        (o.Daily, o.Weekly, o.Monthly, o.Manual, o.Safety, o.PreMigration).Should().Be((10, 4, 3, 8, 3, 3));
    }

    [Fact]
    public void Options_Normalised_ClampsToTheRangeThatNeverDeletesTheNewest()
    {
        var n = new BackupRetentionOptions(0, -1, -2, 0, -3, 0).Normalised();

        (n.Daily, n.Weekly, n.Monthly, n.Manual, n.Safety, n.PreMigration).Should().Be((1, 0, 0, 1, 1, 1));
    }

    [Fact]
    public void Options_Describe_NamesEveryCount()
    {
        var text = new BackupRetentionOptions().Describe();

        text.Should().Contain("7").And.Contain("4").And.Contain("3").And.Contain("5");
        text.Should().Contain("daily").And.Contain("weekly").And.Contain("monthly");
    }
}
