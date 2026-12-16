namespace ShiftManager.Services;

/// <summary>
/// Pure shift-span bucketing for the Shifts tab (plan 4.3): which of Morning / Afternoon / Middle / Night / Other a shift
/// type's whole time span belongs to. Minutes run on a 48-hour line so a shift that wraps midnight is one contiguous span.
/// HOME / HOME_AM / HOME_PM / OFFLINE never reach this: they are filtered out before counting.
/// </summary>
public static class ShiftBuckets
{
    private const int Day = 1440;
    private const int NightEnd = 480;       // Night   [0, 480]
    private const int MorningEnd = 960;     // Morning [480, 960]
    private const int AfternoonEnd = 1440;  // Afternoon [960, 1440]
    private const int MiddleStart = 720;    // Middle zone [720, 1260]
    private const int MiddleEnd = 1260;

    /// <summary>Seconds are ignored: stored values are "HH:mm".</summary>
    public static ShiftBucket Bucket(TimeOnly start, TimeOnly end)
    {
        var s = start.Hour * 60 + start.Minute;
        var e = end.Hour * 60 + end.Minute;

        // 23:59 is treated as 24:00.
        if (e >= Day - 1) e = Day;
        // Wrap, and an End of 00:00 = 24:00.
        if (e <= s) e += Day;

        // All-day (00:00-00:00, 00:00-23:59, 08:00-08:00).
        if (e - s >= Day) return ShiftBucket.Other;

        // Fits inside one window of day 0. (s < 1440 always, so a +1440 copy can never contain the whole shift.)
        if (s >= 0 && e <= NightEnd) return ShiftBucket.Night;
        if (s >= NightEnd && e <= MorningEnd) return ShiftBucket.Morning;
        if (s >= MorningEnd && e <= AfternoonEnd) return ShiftBucket.Afternoon;

        // Inside the middle zone 12:00-21:00 (edges inclusive).
        if (s >= MiddleStart && e <= MiddleEnd) return ShiftBucket.Middle;

        // Otherwise the window with the largest overlap wins; a tie for the maximum is Other.
        var night = Overlap(s, e, 0, NightEnd) + Overlap(s, e, Day, Day + NightEnd);
        var morning = Overlap(s, e, NightEnd, MorningEnd) + Overlap(s, e, Day + NightEnd, Day + MorningEnd);
        var afternoon = Overlap(s, e, MorningEnd, AfternoonEnd) + Overlap(s, e, Day + MorningEnd, Day + AfternoonEnd);

        var max = Math.Max(night, Math.Max(morning, afternoon));
        var winners = (night == max ? 1 : 0) + (morning == max ? 1 : 0) + (afternoon == max ? 1 : 0);
        if (winners != 1) return ShiftBucket.Other;

        return night == max ? ShiftBucket.Night : morning == max ? ShiftBucket.Morning : ShiftBucket.Afternoon;
    }

    private static int Overlap(int s, int e, int windowStart, int windowEnd)
        => Math.Max(0, Math.Min(e, windowEnd) - Math.Max(s, windowStart));
}
