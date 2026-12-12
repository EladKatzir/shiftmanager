using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// FLK-1: the ScopeKey parse must be a pure function of its input. It used to run two <see cref="Regex"/> patterns with
/// a 100 ms match timeout and turn a timeout into "malformed" (false). The timeout clock is wall time, so a thread that
/// was not scheduled, or was paused by a GC, for 100 ms in the middle of a match refused a VALID key: 400 INVALID_SCOPE
/// at an endpoint (the one-off NoteEndpointTests failure), 404 in the resolver, "unparseable scope key" (500) when a
/// stored note is loaded, a staged Draft change rejected at commit.
/// <para>Pinned here: (1) no Regex with a finite match timeout on the annotation path (incl. the hub's switch-on join
/// parse, <c>CalendarHubGroupNameParseTests</c>), so no timeout can be read as "malformed"; (2) every input is accepted or refused exactly as by the original grammar (an oracle copy of the two
/// patterns, without a timeout) over a generated corpus; (3) hostile long inputs are refused (bounded work).</para>
/// </summary>
public sealed class CalendarRefParseRobustnessTests
{
    // ---- (1) no timeout can turn a valid key into "malformed" ------------------------------------------------------

    // ShiftManager.Hubs (FLK-1 hub group): the switch-on join parse of CalendarHub (a timeout there silently refused the
    // join, leaving the user without live updates).
    private static readonly string[] AnnotationPathNamespaces =
    {
        "ShiftManager.Services.Annotations",
        "ShiftManager.Pages.Api.Calendar.Annotations",
        "ShiftManager.Hubs"
    };

    [Fact]
    public void NoRegexOnTheAnnotationPath_HasAFiniteMatchTimeout()
    {
        var types = typeof(CalendarRef).Assembly.GetTypes();
        AnnotationPathNamespaces.Where(ns => !types.Any(t => t.Namespace == ns))
            .Should().BeEmpty("every inspected namespace must exist, or the check silently inspects nothing");

        var offenders = types
            .Where(t => t.Namespace is { } ns && AnnotationPathNamespaces.Contains(ns) && !t.ContainsGenericParameters)
            .SelectMany(t => t
                .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(f => typeof(Regex).IsAssignableFrom(f.FieldType))
                .Select(f => (Type: t, Field: f, Regex: f.GetValue(null) as Regex)))
            .Where(x => x.Regex is not null && x.Regex.MatchTimeout != Regex.InfiniteMatchTimeout)
            .Select(x => string.Create(CultureInfo.InvariantCulture,
                $"{x.Type.FullName}.{x.Field.Name} ({x.Regex!.MatchTimeout.TotalMilliseconds} ms)"))
            .ToList();

        offenders.Should().BeEmpty(
            "a match timeout is wall time: a stalled thread makes a VALID scope key time out, and a timeout read as " +
            "'malformed' refuses the request (FLK-1)");
    }

    // ---- (2) the accepted language is exactly the original grammar ----------------------------------------------------

    // The original patterns, verbatim, as the oracle (no timeout: the oracle itself must not flake).
    private const string OracleId = "[1-9][0-9]*";
    private static readonly Regex OracleShifts = new(
        $@"\Ashifts:(?<m>{OracleId}):(?:(?<tech>tech)|(?<jt>{OracleId}))(?::tab(?<tab>{OracleId}))?\z",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, Regex.InfiniteMatchTimeout);
    private static readonly Regex OracleSingleId = new(
        $@"\A(?<kind>chores|onduty|overview):(?<id>{OracleId})\z",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, Regex.InfiniteMatchTimeout);

    private static bool OracleId32(string digits, out int id) =>
        int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

    /// <summary>What the original TryParse returned for <paramref name="key"/> when no timeout occurred.</summary>
    private static CalendarRef? Oracle(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return null;
        var shifts = OracleShifts.Match(key);
        if (shifts.Success)
        {
            if (!OracleId32(shifts.Groups["m"].Value, out var m))
                return null;
            int? jt = null;
            if (!shifts.Groups["tech"].Success)
            {
                if (!OracleId32(shifts.Groups["jt"].Value, out var parsed))
                    return null;
                jt = parsed;
            }
            int? tab = null;
            if (shifts.Groups["tab"].Success)
            {
                if (!OracleId32(shifts.Groups["tab"].Value, out var parsed))
                    return null;
                tab = parsed;
            }
            return CalendarRef.Shifts(m, jt, tab);
        }
        var single = OracleSingleId.Match(key);
        if (!single.Success || !OracleId32(single.Groups["id"].Value, out var id))
            return null;
        return single.Groups["kind"].Value switch
        {
            "chores" => CalendarRef.Chores(id),
            "onduty" => CalendarRef.OnDuty(id),
            _ => CalendarRef.Overview(id)
        };
    }

    private static readonly string[] Seeds =
    {
        "shifts:1:1", "shifts:1:tech", "shifts:1:1:tab2", "shifts:6:tech:tab5", "shifts:12:345:tab6789",
        "shifts:2147483647:2147483647:tab2147483647", "chores:1", "chores:2147483647", "onduty:3", "overview:40",
        "overview:2147483647"
    };

    private static readonly string[] Tokens =
    {
        "shifts", "chores", "onduty", "overview", "tech", "tab", ":", ":", ":", "0", "1", "7", "9", "10", "01",
        "2147483647", "2147483648", "99999999999", "x", " ", "T", "Tech", "TAB", "\n", "-", "+", "١", "１"
    };

    private static readonly char[] EditAlphabet =
        ":shiftcorendyuvwab0123456789 T\n\t-+.١１‏ \0".ToCharArray();

    private static IEnumerable<string> Corpus()
    {
        var random = new Random(20261212);
        for (var i = 0; i < 20_000; i++)
        {
            var sb = new StringBuilder();
            var count = random.Next(1, 9);
            for (var t = 0; t < count; t++)
                sb.Append(Tokens[random.Next(Tokens.Length)]);
            yield return sb.ToString();
        }

        foreach (var seed in Seeds)
        {
            yield return seed;
            for (var pos = 0; pos <= seed.Length; pos++)
            {
                if (pos < seed.Length)
                    yield return seed.Remove(pos, 1);
                foreach (var c in EditAlphabet)
                {
                    yield return seed.Insert(pos, c.ToString());
                    if (pos < seed.Length)
                        yield return seed.Remove(pos, 1).Insert(pos, c.ToString());
                }
            }
        }
    }

    [Fact]
    public void TryParse_AcceptsAndRefusesExactlyWhatTheOriginalGrammarDid()
    {
        var mismatches = new List<string>();
        var accepted = 0;
        var total = 0;
        foreach (var key in Corpus())
        {
            total++;
            var expected = Oracle(key);
            var ok = CalendarRef.TryParse(key, out var actual);
            if (ok)
                accepted++;
            if (ok != expected is not null || (ok && !Equals(actual, expected)))
            {
                mismatches.Add(string.Create(CultureInfo.InvariantCulture,
                    $"'{Escape(key)}': parser {(ok ? actual!.ScopeKey : "refused")}, grammar {(expected?.ScopeKey ?? "refused")}"));
            }
            if (ok)
                actual!.ScopeKey.Should().Be(key, "an accepted key is canonical: its ScopeKey is the input itself");
        }

        mismatches.Take(20).Should().BeEmpty();
        total.Should().BeGreaterThan(30_000);
        accepted.Should().BeGreaterThan(Seeds.Length, "the corpus exercises the accepting side too");
    }

    [Theory]
    [InlineData("shifts:2147483647:2147483647:tab2147483647")] // 42 characters: the longest canonical key
    [InlineData("shifts:2147483647:tech:tab2147483647")]
    [InlineData("overview:2147483647")]
    [InlineData("chores:2147483647")]
    [InlineData("onduty:2147483647")]
    public void TheLongestCanonicalKeys_StillParse(string key)
    {
        CalendarRef.TryParse(key, out var calendar).Should().BeTrue();
        calendar!.ScopeKey.Should().Be(key);
    }

    // ---- (3) hostile inputs ---------------------------------------------------------------------------------------

    public static TheoryData<string, string> HostileInputs => new()
    {
        { "100k digits as a molecule", "shifts:" + new string('1', 100_000) + ":1" },
        { "1M digits as a job type", "shifts:1:" + new string('9', 1_000_000) },
        { "100k digits as a tab", "shifts:1:1:tab" + new string('1', 100_000) },
        { "1M colons", new string(':', 1_000_000) },
        { "500k zeros", "chores:" + new string('0', 500_000) },
        { "repeated tab parts", "shifts:1:1" + string.Concat(Enumerable.Repeat(":tab1", 100_000)) },
        { "repeated tech", "shifts:1:" + string.Concat(Enumerable.Repeat("tech", 250_000)) },
        { "a valid key padded to 1M", "shifts:1:1" + new string(' ', 1_000_000) },
        { "one char past the longest key", "shifts:2147483647:2147483647:tab21474836470" }
    };

    [Theory]
    [MemberData(nameof(HostileInputs))]
    public void HostileLongInputs_AreRefused(string label, string key)
    {
        CalendarRef.TryParse(key, out var calendar).Should().BeFalse(label);
        calendar.Should().BeNull();
        Oracle(key).Should().BeNull("the original grammar refuses it too");
    }

    private static string Escape(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
            sb.Append(c is >= ' ' and <= '~' ? c.ToString() : string.Create(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}"));
        return sb.ToString();
    }
}
