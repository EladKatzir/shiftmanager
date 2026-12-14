using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// FX-FINAL (final server review M-4): <see cref="AnnotationNotifyRateLimiter"/> keeps a queue per sender. A sender who
/// stopped sending left an (expired) queue in the dictionary for the life of the process. Expired senders are now
/// dropped, so the memory follows the people who sent in the last hour, not everyone who ever did — and the sliding-hour
/// behaviour is exactly what it was.
/// </summary>
public sealed class AnnotationNotifyRateLimiterPruneTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SendersWhoseLastSendLeftTheHour_AreForgotten_WhenSomeoneElseSendsLater()
    {
        var clock = new AnnotationNotifyTestKit.TestClock(Start);
        var limiter = new AnnotationNotifyRateLimiter(clock);
        for (var user = 1; user <= 50; user++)
            limiter.TryAcquire(user).Should().BeTrue();
        limiter.TrackedSenders.Should().Be(50);

        clock.Now = Start.AddMinutes(61);
        limiter.TryAcquire(1000).Should().BeTrue();

        limiter.TrackedSenders.Should().Be(1, "the 50 earlier senders have nothing left in the sliding hour");
    }

    [Fact]
    public void ASenderStillInsideTheirHour_IsKept_AndStillCounted()
    {
        var clock = new AnnotationNotifyTestKit.TestClock(Start);
        var limiter = new AnnotationNotifyRateLimiter(clock);
        for (var i = 0; i < AnnotationNotifyRateLimiter.MaxSendsPerHour; i++)
            limiter.TryAcquire(7).Should().BeTrue();

        clock.Now = Start.AddMinutes(30);
        limiter.TryAcquire(8).Should().BeTrue();

        limiter.TrackedSenders.Should().Be(2);
        limiter.TryAcquire(7).Should().BeFalse("30 minutes later user 7 is still at the limit");
        clock.Now = Start.AddMinutes(61);
        limiter.TryAcquire(7).Should().BeTrue("the sliding hour has passed");
    }

    [Fact]
    public void TheMemory_StaysBounded_OverALongRunOfDistinctSenders()
    {
        var clock = new AnnotationNotifyTestKit.TestClock(Start);
        var limiter = new AnnotationNotifyRateLimiter(clock);
        for (var hour = 0; hour < 48; hour++)
        {
            clock.Now = Start.AddHours(hour);
            for (var user = 0; user < 20; user++)
                limiter.TryAcquire(hour * 100 + user);
        }

        limiter.TrackedSenders.Should().BeLessThanOrEqualTo(40,
            "only the senders of the current and the previous hour can still be in a sliding window; 960 senders were seen");
    }
}
