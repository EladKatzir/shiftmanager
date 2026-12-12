using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ShiftManager.Services;

/// <summary>
/// Implementation of input validation service with regex patterns and security checks.
/// </summary>
/// <remarks>
/// A regex that cannot finish inside its match timeout is never read as "the input is malformed" and never as
/// "the input is fine": the match is tried once more (the usual cause is the first-use cost of a cold process, not the
/// input), a timeout is logged as a warning without the input, and an input whose check still cannot finish is
/// refused (<see cref="ValidationVerdict.TimedOut"/> for the e-mail check, <c>false</c> for the boolean validators).
/// </remarks>
public partial class ValidationService : IValidationService
{
    // Match timeout of every regex below. Compiled regexes pay their first-use cost (JIT of the generated matcher)
    // inside the first match of a cold process, and a 100 ms wall-clock budget was too small for that on a loaded
    // host (C30: the first login POST after a start answered "Invalid email format." for a valid address).
    // Still finite: the ReDoS guard stays. Declared before the regexes (static initialisers run in textual order).
    //
    // Why 2 s is far above what any input needs: every pattern is bounded (no nested unbounded quantifier, no
    // overlapping alternation), so a match is linear in the input length times a small constant.
    //   email:  the local part and each label are delimited by '@' / '.', labels are {0,61}-bounded -> O(63 * n), n <= 254
    //   phone:  four bounded digit groups on at most 20 characters -> constant (a few thousand steps at most)
    //   safe:   one character class under '*' -> O(n)
    //   url:    host class {1,256} x TLD {1,6} x a linear tail -> O(256 * 6 * n), n <= 2048
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(2);

    // A timed-out match is tried once more, then refused. One retry only: it bounds the CPU a hostile input can cost.
    private const int MaxMatchAttempts = 2;

    // Email regex pattern (RFC 5322 simplified)
    // Validates most common email formats while rejecting obviously invalid inputs
    private static readonly Regex EmailRegex = new Regex(
        @"^[a-zA-Z0-9.!#$%&'*+\/=?^_`{|}~-]+@[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(?:\.[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase,
        MatchTimeout); // Regex timeout to prevent ReDoS attacks

    // Phone regex pattern (supports international formats)
    // Allows: +1-234-567-8900, (123) 456-7890, 123-456-7890, 1234567890, +44 20 1234 5678
    private static readonly Regex PhoneRegex = new Regex(
        @"^[\+]?[(]?[0-9]{1,4}[)]?[-\s\.]?[(]?[0-9]{1,4}[)]?[-\s\.]?[0-9]{1,9}[-\s\.]?[0-9]{0,9}$",
        RegexOptions.Compiled,
        MatchTimeout);

    // Safe string pattern (alphanumeric + common safe punctuation)
    // Prevents most injection attacks while allowing normal text with punctuation
    private static readonly Regex SafeStringRegex = new Regex(
        @"^[a-zA-Z0-9\s\.,;:!?'""\-_@#$%&()\/\[\]]*$",
        RegexOptions.Compiled,
        MatchTimeout);

    // URL regex pattern (http/https URLs)
    private static readonly Regex UrlRegex = new Regex(
        @"^https?:\/\/(?:www\.)?[-a-zA-Z0-9@:%._\+~#=]{1,256}\.[a-zA-Z0-9()]{1,6}\b(?:[-a-zA-Z0-9()@:%_\+.~#?&\/=]*)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase,
        MatchTimeout);

    // One sample per regex, each one a MATCH so the whole compiled matcher runs. WarmUp() runs these once at startup.
    // A regex added to this class needs an entry here: ValidationServiceColdStartTests.WarmUp_RunsEveryRegexOfTheService
    // fails otherwise. Declared after the regexes (textual order).
    private static readonly (string Validator, Regex Regex, string Sample)[] WarmUpSamples =
    {
        ("Email", EmailRegex, "warm.up@example.test"),
        ("Phone", PhoneRegex, "+1-234-567-8900"),
        ("SafeString", SafeStringRegex, "Warm up, 1 2 3."),
        ("Url", UrlRegex, "https://example.com/warm-up"),
    };

    private readonly ILogger<ValidationService> _logger;

    // The single place a regex is run. A seam so tests can force a RegexMatchTimeoutException deterministically
    // (a real timeout needs a wall-clock stall, which no test may depend on).
    private readonly Func<Regex, string, bool> _isMatch;

    public ValidationService() : this(NullLogger<ValidationService>.Instance)
    {
    }

    public ValidationService(ILogger<ValidationService> logger)
        : this(logger, static (regex, input) => regex.IsMatch(input))
    {
    }

    internal ValidationService(ILogger<ValidationService> logger, Func<Regex, string, bool> isMatch)
    {
        _logger = logger;
        _isMatch = isMatch;
    }

    public bool IsValidEmail(string? email) => ValidateEmail(email) == ValidationVerdict.Valid;

    public ValidationVerdict ValidateEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
            return ValidationVerdict.Invalid;

        // Length check (RFC 5321: max 254 chars for email address)
        if (email.Length > 254)
            return ValidationVerdict.Invalid;

        return Match("Email", EmailRegex, email);
    }

    public bool IsValidPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
            return false;

        // Length check (reasonable phone number length)
        if (phone.Length < 7 || phone.Length > 20)
            return false;

        return Match("Phone", PhoneRegex, phone) == ValidationVerdict.Valid;
    }

    public bool IsSafeString(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return true; // Empty strings are safe

        return Match("SafeString", SafeStringRegex, input) == ValidationVerdict.Valid;
    }

    /// <summary>
    /// Normalizes input text for safe comparison and search.
    /// Applies Unicode NFC normalization to handle Hebrew niqqud consistently (fixes A-13).
    /// </summary>
    public string NormalizeForSearch(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        // NFC normalization ensures consistent representation of Hebrew characters with niqqud
        return input.Normalize(NormalizationForm.FormC).Trim();
    }

    public bool IsValidUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        // Length check
        if (url.Length > 2048)
            return false;

        return Match("Url", UrlRegex, url) == ValidationVerdict.Valid;
    }

    public void WarmUp()
    {
        var started = Stopwatch.GetTimestamp();
        var warmed = 0;
        foreach (var (validator, regex, sample) in WarmUpSamples)
        {
            try
            {
                // Counted only when the sample actually matched: a timed-out or non-matching sample did not warm it.
                if (Match(validator, regex, sample) == ValidationVerdict.Valid)
                    warmed++;
            }
            catch (Exception ex)
            {
                // One validator failing to warm must not stop the others, and never fails the startup.
                LogWarmUpFailed(_logger, ex, validator);
            }
        }

        LogWarmUpCompleted(_logger, warmed, WarmUpSamples.Length, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    /// <summary>
    /// Runs one regex, retrying once after a timeout. A timeout is logged (validator name and times only, never the
    /// input: it may be an e-mail address or other personal data) and, if the retry times out too, reported as
    /// <see cref="ValidationVerdict.TimedOut"/> so the caller refuses the input without calling it malformed.
    /// </summary>
    private ValidationVerdict Match(string validator, Regex regex, string input)
    {
        for (var attempt = 1; ; attempt++)
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                return _isMatch(regex, input) ? ValidationVerdict.Valid : ValidationVerdict.Invalid;
            }
            catch (RegexMatchTimeoutException)
            {
                // The exception is not passed to the logger: its Input property carries the user's input.
                LogMatchTimedOut(_logger, validator, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                    (long)regex.MatchTimeout.TotalMilliseconds, attempt, MaxMatchAttempts);

                if (attempt >= MaxMatchAttempts)
                    return ValidationVerdict.TimedOut;
            }
        }
    }
}
