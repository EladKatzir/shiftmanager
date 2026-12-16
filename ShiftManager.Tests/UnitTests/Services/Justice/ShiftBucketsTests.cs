using System.Globalization;
using FluentAssertions;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// G1 — shift-span bucketing (plan §4.3). The 29 rows of the table were traced by hand through rules 1-7:
/// wrap (22:00-06:00, 19:00-07:00), end 00:00 (16:00-00:00, 12:00-00:00), 23:59 (00:00-23:59, 23:00-23:59,
/// 16:00-23:59), all-day (08:00-08:00) and ties (04:00-12:00, 20:00-04:00, 23:30-00:30 -> Other).
/// </summary>
public class ShiftBucketsTests
{
    private static TimeOnly T(string hhmm) => TimeOnly.ParseExact(hhmm, "HH:mm", CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("08:00", "16:00", ShiftBucket.Morning)]      // fits
    [InlineData("16:00", "00:00", ShiftBucket.Afternoon)]    // E = 1440, fits
    [InlineData("00:00", "08:00", ShiftBucket.Night)]        // fits
    [InlineData("22:00", "06:00", ShiftBucket.Night)]        // 120 vs 360
    [InlineData("06:00", "14:00", ShiftBucket.Morning)]      // 120 vs 360
    [InlineData("12:00", "16:00", ShiftBucket.Morning)]      // fits (before the Middle rule)
    [InlineData("16:00", "20:00", ShiftBucket.Afternoon)]    // fits
    [InlineData("12:00", "20:00", ShiftBucket.Middle)]       // inside 12-21
    [InlineData("13:00", "21:00", ShiftBucket.Middle)]
    [InlineData("12:00", "21:00", ShiftBucket.Middle)]       // edges inclusive
    [InlineData("12:30", "20:30", ShiftBucket.Middle)]
    [InlineData("11:00", "19:00", ShiftBucket.Morning)]      // 300 vs 180
    [InlineData("14:00", "22:00", ShiftBucket.Afternoon)]    // 120 vs 360
    [InlineData("10:00", "18:00", ShiftBucket.Morning)]      // 360 vs 120
    [InlineData("15:00", "23:00", ShiftBucket.Afternoon)]    // 60 vs 420
    [InlineData("12:00", "00:00", ShiftBucket.Afternoon)]    // 240 vs 480
    [InlineData("04:00", "12:00", ShiftBucket.Other)]        // tie 240 / 240
    [InlineData("20:00", "04:00", ShiftBucket.Other)]        // tie 240 / 240
    [InlineData("23:30", "00:30", ShiftBucket.Other)]        // tie 30 / 30
    [InlineData("08:00", "20:00", ShiftBucket.Morning)]      // 480 vs 240
    [InlineData("20:00", "08:00", ShiftBucket.Night)]        // 240 vs 480
    [InlineData("07:00", "19:00", ShiftBucket.Morning)]      // 60 / 480 / 180
    [InlineData("19:00", "07:00", ShiftBucket.Night)]        // 300 vs 420
    [InlineData("00:00", "00:00", ShiftBucket.Other)]        // D = 1440
    [InlineData("00:00", "23:59", ShiftBucket.Other)]        // E -> 1440, D = 1440
    [InlineData("08:00", "08:00", ShiftBucket.Other)]        // D = 1440
    [InlineData("23:00", "23:59", ShiftBucket.Afternoon)]    // E -> 1440, fits
    [InlineData("16:00", "23:59", ShiftBucket.Afternoon)]    // fits
    [InlineData("21:00", "23:00", ShiftBucket.Afternoon)]    // fits
    public void Bucket_GoldenTable_G1(string start, string end, ShiftBucket expected)
    {
        ShiftBuckets.Bucket(T(start), T(end)).Should().Be(expected, $"{start}-{end}");
    }

    [Fact]
    public void Bucket_EveryThirtyMinutePair_ReturnsADefinedBucketWithoutThrowing()
    {
        for (var s = 0; s < 48; s++)
        {
            for (var e = 0; e < 48; e++)
            {
                var start = new TimeOnly(s / 2, s % 2 * 30);
                var end = new TimeOnly(e / 2, e % 2 * 30);

                var bucket = ShiftBuckets.Bucket(start, end);

                Enum.IsDefined(typeof(ShiftBucket), bucket).Should().BeTrue($"{start:HH:mm}-{end:HH:mm}");
            }
        }
    }

    [Fact]
    public void Bucket_DependsOnlyOnStartAndEnd()
    {
        // Seconds are ignored (stored values are "HH:mm"), and nothing else - no clock, no state - may matter.
        var plain = ShiftBuckets.Bucket(new TimeOnly(8, 0, 0), new TimeOnly(16, 0, 0));
        var withSeconds = ShiftBuckets.Bucket(new TimeOnly(8, 0, 45), new TimeOnly(16, 0, 30));
        var again = ShiftBuckets.Bucket(new TimeOnly(8, 0), new TimeOnly(16, 0));

        plain.Should().Be(ShiftBucket.Morning);
        withSeconds.Should().Be(plain);
        again.Should().Be(plain);
    }
}
