namespace ShiftManager.Tests.Helpers;

/// <summary>
/// A fixed <see cref="TimeProvider"/> for every test that touches "today" (Justice redesign plan §7.1).
/// The test project does not reference <c>Microsoft.Extensions.TimeProvider.Testing</c>, so this is the public
/// copy of the private <c>FixedClock</c> that lives in <c>AnalyticsDefaultPeriodTests</c>: a fixed
/// <see cref="GetUtcNow"/> and a custom-offset <see cref="LocalTimeZone"/>, so a "UTC is still yesterday" edge
/// can be built (UTC 2026-12-15 22:30 with a +02:00 zone is 2026-12-16 00:30 local).
/// No test reads the real clock.
/// </summary>
public sealed class FixedClock : TimeProvider
{
    private readonly DateTimeOffset _utcNow;
    private readonly TimeZoneInfo _zone;

    public FixedClock(DateTimeOffset utcNow, TimeSpan offset)
    {
        _utcNow = utcNow;
        _zone = TimeZoneInfo.CreateCustomTimeZone("fixed-clock-test", offset, "fixed-clock-test", "fixed-clock-test");
    }

    /// <summary>A clock whose local date is <paramref name="localDate"/> at noon, in a zone at UTC+00:00.</summary>
    public static FixedClock OnLocalDate(DateOnly localDate)
        => new(new DateTimeOffset(localDate.Year, localDate.Month, localDate.Day, 12, 0, 0, TimeSpan.Zero), TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _utcNow;
    public override TimeZoneInfo LocalTimeZone => _zone;
}
