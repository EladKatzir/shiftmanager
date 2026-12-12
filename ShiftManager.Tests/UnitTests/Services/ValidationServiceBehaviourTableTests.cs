using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// C30 characterization: the timeout / retry / warm-up change must not move what <c>ValidationService</c> accepts.
/// The oracle holds the four ORIGINAL patterns and the original length gates verbatim, run with an infinite match
/// timeout (so a slow machine cannot move the oracle). Every input is checked against the service; the service must
/// answer exactly as the oracle does, and never "TimedOut" for an input the real regex can finish. If a pattern is
/// changed on purpose, change the oracle with it.
/// </summary>
public sealed class ValidationServiceBehaviourTableTests
{
    private static readonly Regex OracleEmail = new(
        @"^[a-zA-Z0-9.!#$%&'*+\/=?^_`{|}~-]+@[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(?:\.[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)*$",
        RegexOptions.IgnoreCase, Regex.InfiniteMatchTimeout);

    private static readonly Regex OraclePhone = new(
        @"^[\+]?[(]?[0-9]{1,4}[)]?[-\s\.]?[(]?[0-9]{1,4}[)]?[-\s\.]?[0-9]{1,9}[-\s\.]?[0-9]{0,9}$",
        RegexOptions.None, Regex.InfiniteMatchTimeout);

    private static readonly Regex OracleSafe = new(
        @"^[a-zA-Z0-9\s\.,;:!?'""\-_@#$%&()\/\[\]]*$",
        RegexOptions.None, Regex.InfiniteMatchTimeout);

    private static readonly Regex OracleUrl = new(
        @"^https?:\/\/(?:www\.)?[-a-zA-Z0-9@:%._\+~#=]{1,256}\.[a-zA-Z0-9()]{1,6}\b(?:[-a-zA-Z0-9()@:%_\+.~#?&\/=]*)$",
        RegexOptions.IgnoreCase, Regex.InfiniteMatchTimeout);

    private static bool Email(string? s) =>
        !string.IsNullOrWhiteSpace(s) && s.Length <= 254 && OracleEmail.IsMatch(s);

    private static bool Phone(string? s) =>
        !string.IsNullOrWhiteSpace(s) && s.Length >= 7 && s.Length <= 20 && OraclePhone.IsMatch(s);

    private static bool Safe(string? s) => string.IsNullOrEmpty(s) || OracleSafe.IsMatch(s);

    private static bool Url(string? s) =>
        !string.IsNullOrWhiteSpace(s) && s.Length <= 2048 && OracleUrl.IsMatch(s);

    private static ValidationService NewService() => new(NullLogger<ValidationService>.Instance);

    // ------------------------------------------------------------------------------------------------------
    // Pinned cases (the expected value is written down, not derived).
    // ------------------------------------------------------------------------------------------------------

    public static TheoryData<string?, bool> EmailCases => new()
    {
        { "user@example.com", true },
        { "test.name+tag@domain.co.uk", true },
        { "a@b.c", true },
        { "a@b", true },                     // a single-label domain is accepted (the seeded test personas use @test)
        { "moladmin.oren@test", true },
        { "UPPER.CASE@EXAMPLE.COM", true },
        { "x+y-z@sub-domain.io", true },
        { "user123@test-domain.org", true },
        { "o'brien@example.com", true },
        { "a@" + new string('b', 63), true },                    // 63-char label: the maximum
        { "a@" + new string('b', 64), false },                   // 64-char label: one too many
        { new string('a', 64) + "@example.com", true },
        { new string('a', 246) + "@test.com", false },           // 255 chars: over the 254 gate
        { null, false },
        { "", false },
        { "   ", false },
        { "not-an-email", false },
        { "@missing.com", false },
        { "user@", false },
        { "user@@example.com", false },
        { "user@-bad.com", false },
        { "user@bad-.com", false },
        { "user@exa..mple.com", false },
        { "user@example.com.", false },
        { "user name@example.com", false },
        { " user@example.com", false },
        { "user@example.com ", false },
        { "משתמש@example.com", false },
    };

    [Theory]
    [MemberData(nameof(EmailCases))]
    public void Email_PinnedCases(string? input, bool expected)
    {
        var service = NewService();

        service.IsValidEmail(input).Should().Be(expected);
        service.ValidateEmail(input).Should().Be(expected ? ValidationVerdict.Valid : ValidationVerdict.Invalid);
        Email(input).Should().Be(expected, "the oracle agrees with the pinned value");
    }

    public static TheoryData<string?, bool> PhoneCases => new()
    {
        { "1234567890", true },
        { "+1-234-567-8900", true },
        { "(123) 456-7890", true },
        { "+44 20 1234 5678", true },
        { "123-456-7890", true },
        { null, false },
        { "", false },
        { "123", false },
        { "123456", false },                  // 6 chars: under the gate
        { "abc", false },
        { "1234567abc", false },
        { "1" + new string('2', 20), false }, // 21 chars: over the gate
    };

    [Theory]
    [MemberData(nameof(PhoneCases))]
    public void Phone_PinnedCases(string? input, bool expected)
    {
        NewService().IsValidPhone(input).Should().Be(expected);
        Phone(input).Should().Be(expected);
    }

    public static TheoryData<string?, bool> SafeCases => new()
    {
        { null, true },
        { "", true },
        { "Hello World", true },
        { "Test 123, with punctuation!", true },
        { "user@email.com", true },
        { "It's a test", true },
        { "a-b_c (d) [e] f/g", true },
        { "<script>alert(1)</script>", false },
        { "{\"key\": \"value\"}", false },
        { "command `backtick`", false },
        { "semi;colon and pipe|", false },
        { "line\nbreak", true },               // \s admits a newline
        { "שלום", false },
    };

    [Theory]
    [MemberData(nameof(SafeCases))]
    public void SafeString_PinnedCases(string? input, bool expected)
    {
        NewService().IsSafeString(input).Should().Be(expected);
        Safe(input).Should().Be(expected);
    }

    public static TheoryData<string?, bool> UrlCases => new()
    {
        { "https://example.com", true },
        { "http://test.org/path?q=1", true },
        { "https://www.example.co.uk/page", true },
        { "https://example.com/" + new string('a', 2000), true },
        { "https://example.com/" + new string('a', 2040), false },   // over the 2048 gate
        { null, false },
        { "", false },
        { "ftp://bad.com", false },
        { "not-a-url", false },
        { "https://", false },
        { "https://nodots", false },
        { "https://example.com/<script>", false },
    };

    [Theory]
    [MemberData(nameof(UrlCases))]
    public void Url_PinnedCases(string? input, bool expected)
    {
        NewService().IsValidUrl(input).Should().Be(expected);
        Url(input).Should().Be(expected);
    }

    // ------------------------------------------------------------------------------------------------------
    // The oracle over generated inputs: seeds, every single-character edit of each seed, and seeded random strings.
    // ------------------------------------------------------------------------------------------------------

    private static readonly string[] EmailSeeds =
    {
        "user@example.com", "a@b", "x.y+z@sub.domain.co.uk", "moladmin.oren@test", "UP@CASE.IO",
        "a-b@c-d.e-f", "one@two.three.four.five", "weird!#$%&'*+/=?^_`{|}~-@x.y",
    };

    private static readonly string[] PhoneSeeds =
    {
        "1234567890", "+1-234-567-8900", "(123) 456-7890", "+44 20 1234 5678", "123.456.7890", "+(12)3-45-6789",
    };

    private static readonly string[] SafeSeeds =
    {
        "Hello World", "Test 123, with punctuation!", "a-b_c (d) [e] f/g", "x@y.z #1 $2 %3 &4", "It's \"quoted\"",
    };

    private static readonly string[] UrlSeeds =
    {
        "https://example.com", "http://a.b/c?d=e&f=g#h", "https://www.x-y.co.uk/p_q~r", "HTTPS://EXAMPLE.COM:8080/a",
    };

    // Includes: ASCII edge characters, whitespace, NUL, a Hebrew letter, an Arabic-Indic digit, the Kelvin sign
    // (U+212A, which case-insensitive matching folds to 'k'), a dotless i and a full-width letter.
    private const string Alphabet = "aZ09-._+@!#$%&'*/=?^`{|}~ ()[]\\,;:\"<>\t\n\r\0\u05D0\u0661\u212A\u0131\uFF21";

    [Fact]
    public void Email_MatchesTheOracle_OverGeneratedInputs()
    {
        var service = NewService();
        foreach (var input in Corpus(EmailSeeds, 11))
        {
            service.ValidateEmail(input).Should().Be(Email(input) ? ValidationVerdict.Valid : ValidationVerdict.Invalid,
                $"for {Show(input)}");
            service.IsValidEmail(input).Should().Be(Email(input), $"for {Show(input)}");
        }
    }

    [Fact]
    public void Phone_MatchesTheOracle_OverGeneratedInputs()
    {
        var service = NewService();
        foreach (var input in Corpus(PhoneSeeds, 12))
            service.IsValidPhone(input).Should().Be(Phone(input), $"for {Show(input)}");
    }

    [Fact]
    public void SafeString_MatchesTheOracle_OverGeneratedInputs()
    {
        var service = NewService();
        foreach (var input in Corpus(SafeSeeds, 13))
            service.IsSafeString(input).Should().Be(Safe(input), $"for {Show(input)}");
    }

    [Fact]
    public void Url_MatchesTheOracle_OverGeneratedInputs()
    {
        var service = NewService();
        foreach (var input in Corpus(UrlSeeds, 14))
            service.IsValidUrl(input).Should().Be(Url(input), $"for {Show(input)}");
    }

    // ------------------------------------------------------------------------------------------------------
    // Adversarial inputs at the length gates: the service must finish, answer as the oracle does, and never
    // report TimedOut (the patterns are bounded; this is the guard that a pattern edit keeps them so).
    // ------------------------------------------------------------------------------------------------------

    public static TheoryData<string> AdversarialEmails => new()
    {
        "a@" + new string('a', 252),
        "a@" + string.Concat(Enumerable.Repeat("a-", 126)),
        "a@" + string.Concat(Enumerable.Repeat("a.", 125)) + "!",
        "a@" + string.Concat(Enumerable.Repeat("a.", 126)),
        new string('a', 253) + "@",
        new string('!', 200) + "@" + new string('b', 53),
        "a@a" + new string('-', 250) + "!",
        string.Concat(Enumerable.Repeat("a@", 127)),
        "a@" + string.Concat(Enumerable.Repeat(new string('b', 62) + ".", 3)) + "!",
    };

    [Theory]
    [MemberData(nameof(AdversarialEmails))]
    public void Email_AdversarialInputs_FinishAndMatchTheOracle(string input)
    {
        input.Length.Should().BeLessThanOrEqualTo(254, "the service's own length gate bounds what reaches the regex");

        var verdict = NewService().ValidateEmail(input);

        verdict.Should().NotBe(ValidationVerdict.TimedOut);
        verdict.Should().Be(Email(input) ? ValidationVerdict.Valid : ValidationVerdict.Invalid);
    }

    public static TheoryData<string> AdversarialUrls => new()
    {
        "https://" + string.Concat(Enumerable.Repeat("a.", 1000)) + "!",
        "https://" + new string('a', 256) + ".c" + new string('-', 1700) + "!",
        "https://a." + new string('a', 2000) + "!",
        "https://" + string.Concat(Enumerable.Repeat("a.b", 600)) + " ",
        "https://www." + string.Concat(Enumerable.Repeat("a.", 120)) + "abcdefg" + new string('/', 1700) + "<",
    };

    [Theory]
    [MemberData(nameof(AdversarialUrls))]
    public void Url_AdversarialInputs_FinishAndMatchTheOracle(string input)
    {
        input.Length.Should().BeLessThanOrEqualTo(2048);

        NewService().IsValidUrl(input).Should().Be(Url(input));
    }

    [Fact]
    public void SafeString_AHugeInput_FinishesAndIsRefusedAtTheFirstUnsafeCharacter()
    {
        var huge = new string('a', 2_000_000) + "<";

        NewService().IsSafeString(huge).Should().BeFalse();
        NewService().IsSafeString(new string('a', 2_000_000)).Should().BeTrue();
    }

    [Fact]
    public void Phone_TheLongestAcceptedInputs_FinishAndMatchTheOracle()
    {
        foreach (var input in new[] { new string('1', 20), "(" + new string('1', 4) + ")" + new string('2', 4) + "-" + new string('3', 9) + new string('4', 1),
                     new string('1', 19) + "x", "+" + new string('9', 19) })
            NewService().IsValidPhone(input).Should().Be(Phone(input), $"for {Show(input)}");
    }

    // ------------------------------------------------------------------------------------------------------

    private static IEnumerable<string> Corpus(string[] seeds, int randomSeed)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var seed in seeds)
        {
            if (seen.Add(seed)) yield return seed;
            for (var i = 0; i < seed.Length; i++)
            {
                var deleted = seed.Remove(i, 1);
                if (seen.Add(deleted)) yield return deleted;
                foreach (var c in Alphabet)
                {
                    var replaced = seed.Remove(i, 1).Insert(i, c.ToString());
                    if (seen.Add(replaced)) yield return replaced;
                    var inserted = seed.Insert(i, c.ToString());
                    if (seen.Add(inserted)) yield return inserted;
                }
            }
            foreach (var c in Alphabet)
            {
                var appended = seed + c;
                if (seen.Add(appended)) yield return appended;
            }
        }

        var rng = new Random(randomSeed);
        for (var n = 0; n < 6000; n++)
        {
            var len = rng.Next(0, 41);
            var chars = new char[len];
            for (var i = 0; i < len; i++) chars[i] = Alphabet[rng.Next(Alphabet.Length)];
            var s = new string(chars);
            if (seen.Add(s)) yield return s;
        }
    }

    private static string Show(string? s) =>
        s is null ? "null" : "\"" + s.Replace("\n", "\\n").Replace("\r", "\\r").Replace("\0", "\\0") + "\"";
}
