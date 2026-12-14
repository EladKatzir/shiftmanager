using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Hubs;

namespace ShiftManager.Tests.UnitTests.Hubs;

/// <summary>
/// FLK-1 (hub group): the switch-on join parses its group name with <see cref="CalendarHub.TryParseCanonicalGroup"/>. It
/// used to be a Regex with a 100 ms match timeout whose timeout silently refused the join (no log), so a stalled thread
/// left a user without live updates. Pinned here: every input is accepted or refused exactly as by the original pattern
/// (an oracle copy, without a timeout), with the same parts, over a generated corpus; the longest canonical names parse;
/// hostile long inputs are refused. The "no finite Regex timeout on the hub path" rule is in
/// <c>CalendarRefParseRobustnessTests.NoRegexOnTheAnnotationPath_HasAFiniteMatchTimeout</c>; the tenant/view decision
/// after the parse is covered by <see cref="CalendarHubJoinTests"/>.
/// </summary>
public sealed class CalendarHubGroupNameParseTests
{
    // The original pattern, verbatim, as the oracle (no timeout: the oracle itself must not flake).
    private static readonly Regex Oracle = new(
        @"\A(?:(?<kind>overview|chores|oncall|team)-(?<id>[1-9][0-9]{0,9})|shifts-(?<m>[1-9][0-9]{0,9})-(?<jt>0|[1-9][0-9]{0,9}))\z",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, Regex.InfiniteMatchTimeout);

    /// <summary>What the original parse produced: null = refused; otherwise (kind, id, job type) as the hub read them.</summary>
    private static (string Kind, string Id, string? JobType)? Expected(string? name)
    {
        if (name is null)
            return null;
        var match = Oracle.Match(name);
        if (!match.Success)
            return null;
        return match.Groups["m"].Success
            ? ("shifts", match.Groups["m"].Value, match.Groups["jt"].Value)
            : (match.Groups["kind"].Value, match.Groups["id"].Value, null);
    }

    private static readonly string[] Seeds =
    {
        "shifts-1-1", "shifts-1-0", "shifts-12-345", "shifts-9999999999-9999999999", "shifts-2147483647-0",
        "overview-1", "overview-9999999999", "chores-12", "oncall-7", "oncall-2147483648", "team-1", "team-9999999999"
    };

    private static readonly string[] Tokens =
    {
        "shifts", "overview", "chores", "oncall", "team", "notes", "-", "-", "-", "0", "1", "7", "9", "00", "01", "10",
        "2147483647", "2147483648", "9999999999", "99999999999", "x", " ", "Shifts", "\n", ":", "١", "１"
    };

    private static readonly char[] EditAlphabet =
        "-shiftovercwal0123456789 S\n\t:+.١１‏ \0".ToCharArray();

    private static IEnumerable<string> Corpus()
    {
        var random = new Random(20261212);
        for (var i = 0; i < 20_000; i++)
        {
            var sb = new StringBuilder();
            var count = random.Next(1, 7);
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
    public void TheGroupNameParse_AcceptsAndRefusesExactlyWhatTheOriginalPatternDid_WithTheSameParts()
    {
        var mismatches = new List<string>();
        var accepted = 0;
        var total = 0;
        foreach (var name in Corpus())
        {
            total++;
            var expected = Expected(name);
            var ok = CalendarHub.TryParseCanonicalGroup(name, out var group);
            if (ok)
                accepted++;
            var actual = ok ? (group.Kind, group.Id, group.JobType) : ((string, string, string?)?)null;
            if (!Equals(actual, expected))
            {
                mismatches.Add(string.Create(CultureInfo.InvariantCulture,
                    $"'{Escape(name)}': parser {Show(actual)}, pattern {Show(expected)}"));
            }
        }

        mismatches.Take(20).Should().BeEmpty();
        total.Should().BeGreaterThan(30_000);
        accepted.Should().BeGreaterThan(Seeds.Length, "the corpus exercises the accepting side too");
    }

    [Theory]
    [InlineData("shifts-9999999999-9999999999", "shifts", "9999999999", "9999999999")] // 28 characters: the longest
    [InlineData("shifts-1-0", "shifts", "1", "0")]
    [InlineData("overview-9999999999", "overview", "9999999999", null)]
    [InlineData("chores-1", "chores", "1", null)]
    [InlineData("oncall-2147483647", "oncall", "2147483647", null)]
    [InlineData("team-1", "team", "1", null)]                                         // FX-2 round 3: the Team page's group
    [InlineData("team-9999999999", "team", "9999999999", null)]
    public void TheCanonicalNames_Parse(string name, string kind, string id, string? jobType)
    {
        CalendarHub.TryParseCanonicalGroup(name, out var group).Should().BeTrue();
        group.Should().Be(new CalendarHub.CanonicalGroupName(kind, id, jobType));
    }

    public static TheoryData<string, string> HostileInputs => new()
    {
        { "100k digits as a molecule", "shifts-" + new string('1', 100_000) + "-1" },
        { "1M digits as a job type", "shifts-1-" + new string('9', 1_000_000) },
        { "1M dashes", new string('-', 1_000_000) },
        { "500k zeros", "overview-" + new string('0', 500_000) },
        { "repeated parts", "shifts-1" + string.Concat(Enumerable.Repeat("-1", 200_000)) },
        { "a canonical name padded to 1M", "chores-1" + new string(' ', 1_000_000) },
        { "one digit past the longest", "shifts-9999999999-99999999990" },
        { "11-digit id", "oncall-12345678901" }
    };

    [Theory]
    [MemberData(nameof(HostileInputs))]
    public void HostileLongInputs_AreRefused(string label, string name)
    {
        CalendarHub.TryParseCanonicalGroup(name, out var group).Should().BeFalse(label);
        group.Should().Be(default(CalendarHub.CanonicalGroupName));
        Expected(name).Should().BeNull("the original pattern refuses it too");
    }

    [Fact]
    public void Null_IsRefused()
    {
        CalendarHub.TryParseCanonicalGroup(null, out _).Should().BeFalse();
    }

    private static string Show((string Kind, string Id, string? JobType)? parts) =>
        parts is { } p ? $"({p.Kind}, {p.Id}, {p.JobType ?? "null"})" : "refused";

    private static string Escape(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
            sb.Append(c is >= ' ' and <= '~' ? c.ToString() : string.Create(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}"));
        return sb.ToString();
    }
}
