using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// C30 - the first login POST after an app start answered "Invalid email format." for a valid address with no log
/// line. Cause (diag-C30): <c>ValidationService</c> ran its compiled regexes with a 100 ms wall-clock match timeout
/// and read a <see cref="RegexMatchTimeoutException"/> as "invalid input". The first match of a cold process pays
/// the first-use cost inside that window.
///
/// A real timeout needs a wall-clock stall, which no test may depend on. These tests force it deterministically
/// through the service's matcher seam (the <c>internal</c> constructor): the matcher throws the same exception the
/// regex engine throws, on the calls the test chooses.
/// </summary>
public sealed class ValidationServiceColdStartTests
{
    private const string EmailInput = "marker.person@secret-domain.example";
    private const string PhoneInput = "+972-50-555-0199";
    private const string SafeInput = "Marker-Person Secret 12345";
    private const string UrlInput = "https://secret-domain.com/marker-person";

    // Distinctive pieces that must never appear in anything a log entry carries.
    private static readonly string[] Leaks =
    {
        EmailInput, "marker.person", "secret-domain", PhoneInput, "555-0199",
        SafeInput, "Marker-Person", UrlInput, "marker-person",
    };

    // ------------------------------------------------------------------------------------------------------
    // The defect, as the pre-fix code shows it (these fail on the old service).
    // ------------------------------------------------------------------------------------------------------

    [Fact]
    public void AValidAddress_IsAccepted_WhenOnlyTheFirstMatchTimesOut()
    {
        var service = Build(out _, timeoutsFirst: 1);

        service.IsValidEmail(EmailInput).Should().BeTrue(
            "the first-use cost of a cold process must not turn a valid address into 'invalid'");
    }

    [Fact]
    public void ATimeout_IsNotSilent_ItIsLoggedAsAWarning()
    {
        var service = Build(out var log, timeoutsFirst: int.MaxValue);

        service.IsValidEmail(EmailInput).Should().BeFalse("an unfinished check never accepts the input");

        log.Entries.Should().NotBeEmpty("the old code swallowed the timeout and wrote nothing (the 'no log line' symptom)");
        log.Entries.Should().OnlyContain(e => e.Level == LogLevel.Warning && e.EventId == 19300);
    }

    [Fact]
    public void ARepeatedTimeout_IsTimedOut_NotInvalid()
    {
        var service = Build(out _, timeoutsFirst: int.MaxValue);

        service.ValidateEmail(EmailInput).Should().Be(ValidationVerdict.TimedOut,
            "a caller must be able to tell 'could not check' from 'checked and refused'");
        service.IsValidEmail(EmailInput).Should().BeFalse();
    }

    [Fact]
    public void ARealRefusal_IsInvalid_AndWritesNoLog()
    {
        var service = Build(out var log, timeoutsFirst: 0);

        service.ValidateEmail("not-an-email").Should().Be(ValidationVerdict.Invalid);
        service.ValidateEmail(null).Should().Be(ValidationVerdict.Invalid);
        service.ValidateEmail(new string('a', 255)).Should().Be(ValidationVerdict.Invalid);
        service.ValidateEmail(EmailInput).Should().Be(ValidationVerdict.Valid);
        log.Entries.Should().BeEmpty("only a timeout is logged; ordinary refusals are not");
    }

    [Fact]
    public void TheMatchIsRetriedOnce_NotMoreOften()
    {
        var calls = 0;
        var service = new ValidationService(NullLogger<ValidationService>.Instance, (regex, input) =>
        {
            calls++;
            throw new RegexMatchTimeoutException(input, regex.ToString(), regex.MatchTimeout);
        });

        service.ValidateEmail(EmailInput).Should().Be(ValidationVerdict.TimedOut);

        calls.Should().Be(2, "one retry after the first timeout bounds the CPU a hostile input can cost");
    }

    // ------------------------------------------------------------------------------------------------------
    // What the log may carry.
    // ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Email", EmailInput)]
    [InlineData("Phone", PhoneInput)]
    [InlineData("SafeString", SafeInput)]
    [InlineData("Url", UrlInput)]
    public void EveryValidator_RefusesARepeatedTimeout_AndWarnsWithoutTheInput(string validator, string input)
    {
        var service = Build(out var log, timeoutsFirst: int.MaxValue);

        Run(service, validator, input).Should().BeFalse("an unvalidated input is never accepted");

        log.Entries.Should().HaveCount(2, "one warning per timed-out attempt (attempt 1 of 2, attempt 2 of 2)");
        foreach (var entry in log.Entries)
        {
            entry.Level.Should().Be(LogLevel.Warning);
            entry.EventId.Should().Be(19300);
            entry.Exception.Should().BeNull("RegexMatchTimeoutException.Input carries the user's input");
            entry.Everything.Should().Contain(validator, "the log names the validator");
            entry.Everything.Should().Contain("2000", "the log carries the timeout that fired (ms)");
            foreach (var leak in Leaks)
                entry.Everything.Should().NotContain(leak, "no input value or personal data may reach the log");
        }
    }

    [Theory]
    [InlineData("Email", EmailInput)]
    [InlineData("Phone", PhoneInput)]
    [InlineData("SafeString", SafeInput)]
    [InlineData("Url", UrlInput)]
    public void EveryValidator_AcceptsAValidInput_AfterAFirstUseTimeout(string validator, string input)
    {
        var service = Build(out var log, timeoutsFirst: 1);

        Run(service, validator, input).Should().BeTrue();

        log.Entries.Should().ContainSingle("the one timeout is logged").Which.Level.Should().Be(LogLevel.Warning);
        log.Entries[0].Everything.Should().NotContain(input);
    }

    // ------------------------------------------------------------------------------------------------------
    // The timeout itself.
    // ------------------------------------------------------------------------------------------------------

    [Fact]
    public void EveryRegexOfTheService_HasATwoSecondTimeout_NeverInfinite()
    {
        var regexes = DeclaredRegexes();

        regexes.Should().HaveCountGreaterThanOrEqualTo(4, "the service declares email, phone, safe-string and url");
        foreach (var (name, regex) in regexes)
        {
            regex.MatchTimeout.Should().NotBe(Regex.InfiniteMatchTimeout, $"{name} keeps its ReDoS guard");
            regex.MatchTimeout.Should().Be(TimeSpan.FromSeconds(2),
                $"{name}: 100 ms is inside the cold-start window of a loaded host; 2 s is not");
        }
    }

    // ------------------------------------------------------------------------------------------------------
    // Warm-up.
    // ------------------------------------------------------------------------------------------------------

    [Fact]
    public void WarmUp_RunsEveryRegexOfTheService()
    {
        var seen = new List<Regex>();
        var service = new ValidationService(NullLogger<ValidationService>.Instance, (regex, input) =>
        {
            seen.Add(regex);
            return regex.IsMatch(input);
        });

        service.WarmUp();

        foreach (var (name, regex) in DeclaredRegexes())
            seen.Should().Contain(r => ReferenceEquals(r, regex),
                $"WarmUp must run {name}; a regex added to ValidationService needs a warm-up sample too");
    }

    [Fact]
    public void WarmUp_UsesASampleThatMatches_SoTheWholeMatchPathIsExercised()
    {
        var results = new List<(Regex Regex, bool Matched)>();
        var service = new ValidationService(NullLogger<ValidationService>.Instance, (regex, input) =>
        {
            var matched = regex.IsMatch(input);
            results.Add((regex, matched));
            return matched;
        });

        service.WarmUp();

        results.Should().NotBeEmpty();
        results.Should().OnlyContain(r => r.Matched, "a sample that fails at its first character would not warm the matcher");
    }

    [Fact]
    public void WarmUp_ReportsItsCompletion()
    {
        var service = Build(out var log, timeoutsFirst: 0);

        service.WarmUp();

        log.Entries.Should().ContainSingle(e => e.EventId == 19301 && e.Level == LogLevel.Information);
        log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public void WarmUp_NeverThrows_LogsTheFailure_AndStillWarmsTheOtherRegexes()
    {
        var seen = new List<Regex>();
        var log = new RecordingLogger();
        var service = new ValidationService(log, (regex, input) =>
        {
            seen.Add(regex);
            if (regex.ToString().Contains("[0-9]{1,4}"))
                throw new InvalidOperationException("boom");
            return regex.IsMatch(input);
        });

        var act = () => service.WarmUp();

        act.Should().NotThrow("a warm-up failure must never fail the startup");
        log.Entries.Should().Contain(e => e.EventId == 19302 && e.Level == LogLevel.Warning && e.Everything.Contains("Phone"));
        foreach (var (name, regex) in DeclaredRegexes())
            seen.Should().Contain(r => ReferenceEquals(r, regex), $"{name} is still warmed after another validator failed");
    }

    // ------------------------------------------------------------------------------------------------------
    // Helpers.
    // ------------------------------------------------------------------------------------------------------

    private static ValidationService Build(out RecordingLogger log, int timeoutsFirst)
    {
        log = new RecordingLogger();
        var calls = 0;
        return new ValidationService(log, (regex, input) =>
        {
            if (Interlocked.Increment(ref calls) <= timeoutsFirst)
                throw new RegexMatchTimeoutException(input, regex.ToString(), regex.MatchTimeout);
            return regex.IsMatch(input);
        });
    }

    private static bool Run(ValidationService service, string validator, string input) => validator switch
    {
        "Email" => service.IsValidEmail(input),
        "Phone" => service.IsValidPhone(input),
        "SafeString" => service.IsSafeString(input),
        "Url" => service.IsValidUrl(input),
        _ => throw new ArgumentOutOfRangeException(nameof(validator)),
    };

    /// <summary>Every static Regex field or property of the service (so a new one is seen without editing a test).</summary>
    private static List<(string Name, Regex Regex)> DeclaredRegexes()
    {
        const BindingFlags all = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var type = typeof(ValidationService);
        var found = new List<(string, Regex)>();
        foreach (var field in type.GetFields(all).Where(f => f.FieldType == typeof(Regex)))
            found.Add((field.Name, (Regex)field.GetValue(null)!));
        foreach (var prop in type.GetProperties(all).Where(p => p.PropertyType == typeof(Regex)))
            found.Add((prop.Name, (Regex)prop.GetValue(null)!));
        type.GetMethods(all | BindingFlags.Instance)
            .Where(m => m.GetCustomAttributes(typeof(GeneratedRegexAttribute), false).Length > 0)
            .Should().BeEmpty("a [GeneratedRegex] method is not seen by this structural test; use a static Regex field");
        return found;
    }

    private sealed record Entry(LogLevel Level, int EventId, string Message, string Everything, Exception? Exception);

    private sealed class RecordingLogger : ILogger<ValidationService>
    {
        private readonly List<Entry> _entries = new();

        public IReadOnlyList<Entry> Entries
        {
            get { lock (_entries) return _entries.ToList(); }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            var pieces = new List<string> { message };
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
                pieces.AddRange(pairs.Select(p => $"{p.Key}={p.Value}"));
            if (exception is not null)
                pieces.Add(exception.ToString());
            lock (_entries)
                _entries.Add(new Entry(logLevel, eventId.Id, message, string.Join(" | ", pieces), exception));
        }
    }
}
