using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// C30 review follow-up (M1, M2).
/// M1: "accepted" must never be the enum's default. <c>default(ValidationVerdict)</c>, an uninitialised field or a
/// loose mock without a <c>ValidateEmail</c> setup (the common test shape) must mean "refused".
/// M2: the 19301 line says how many validators were really warmed: a sample counts only when it returned
/// <see cref="ValidationVerdict.Valid"/>, not when it merely did not throw.
/// </summary>
public sealed class ValidationServiceReviewFollowUpTests
{
    // ------------------------------------------------------------------------------------------------------
    // M1
    // ------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheDefaultVerdict_IsNotValid_AndIsInvalid()
    {
        default(ValidationVerdict).Should().NotBe(ValidationVerdict.Valid, "an unset verdict must fail closed");
        default(ValidationVerdict).Should().Be(ValidationVerdict.Invalid);
        ((int)ValidationVerdict.Invalid).Should().Be(0);
    }

    [Fact]
    public void AnUnconfiguredLooseMock_DoesNotAcceptAnAddress()
    {
        var mock = new Mock<IValidationService>(); // loose: ValidateEmail returns default(ValidationVerdict)

        mock.Object.ValidateEmail("someone@example.test").Should().NotBe(ValidationVerdict.Valid);
    }

    // ------------------------------------------------------------------------------------------------------
    // M2
    // ------------------------------------------------------------------------------------------------------

    [Fact]
    public void WarmUp_DoesNotCountASampleThatTimedOut()
    {
        var log = new RecordingLogger();
        var service = new ValidationService(log, (regex, input) =>
        {
            if (regex.ToString().Contains("[0-9]{1,4}")) // the phone regex, on every attempt
                throw new RegexMatchTimeoutException(input, regex.ToString(), regex.MatchTimeout);
            return regex.IsMatch(input);
        });

        service.WarmUp();

        log.Messages.Should().ContainSingle(m => m.Contains("Input validators warmed"))
            .Which.Should().Contain("warmed: 3 of 4");
    }

    [Fact]
    public void WarmUp_DoesNotCountASampleThatDidNotMatch()
    {
        var log = new RecordingLogger();
        var service = new ValidationService(log, (regex, input) =>
        {
            if (regex.ToString().StartsWith("^https?", StringComparison.Ordinal)) // the url regex
                return false;
            return regex.IsMatch(input);
        });

        service.WarmUp();

        log.Messages.Should().ContainSingle(m => m.Contains("Input validators warmed"))
            .Which.Should().Contain("warmed: 3 of 4");
    }

    [Fact]
    public void WarmUp_CountsEveryValidator_WhenAllSamplesMatch()
    {
        var log = new RecordingLogger();
        var service = new ValidationService(log, (regex, input) => regex.IsMatch(input));

        service.WarmUp();

        log.Messages.Should().ContainSingle(m => m.Contains("Input validators warmed"))
            .Which.Should().Contain("warmed: 4 of 4");
    }

    private sealed class RecordingLogger : ILogger<ValidationService>
    {
        private readonly List<string> _messages = new();

        public IReadOnlyList<string> Messages
        {
            get { lock (_messages) return _messages.ToList(); }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_messages) _messages.Add(formatter(state, exception));
        }
    }
}
