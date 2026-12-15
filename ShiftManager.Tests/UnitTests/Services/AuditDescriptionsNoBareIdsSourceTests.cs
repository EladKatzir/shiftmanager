using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-23 (O9a) regression guard: no audit call in <c>Pages/</c>, <c>Services/</c> or <c>Controllers/</c> describes a person,
/// a desk or a shift by a BARE id ("Assigned user 662 to shift instance 126"). A reference to one of those is written with
/// <c>AuditText</c> / <c>AuditNameLookup</c> ("Talia Katz (618)"), or with the name in quotes next to the id.
///
/// The rule is a source scan of the description argument of every <c>LogAsync</c> / <c>LogUserActionAsync</c> /
/// <c>LogSystemActionAsync</c> call: a reference word (user, trainee, approver, company, desk, shift instance, shift type)
/// followed by an interpolation that is just an id (<c>{userId}</c>, <c>{request.UserId}</c>, <c>{SelectedUserId.Value}</c>)
/// fails the test. The scanner itself is pinned first, so a clean result cannot come from a scanner that sees nothing.
/// </summary>
public sealed class AuditDescriptionsNoBareIdsSourceTests
{
    private static readonly string[] Roots = { "Pages", "Services", "Controllers" };

    private static readonly Regex AuditCall = new(
        @"\b_?\w*[aA]udit\w*\.(?:Try)?(?:LogAsync|LogUserActionAsync|LogSystemActionAsync|LogCurrentUserAsync|LogApiKeyActionAsync)\s*\(", RegexOptions.Compiled);

    private static readonly Regex Reference = new(
        @"(?i)\b(?:user|trainee|approver|company|desk|shift instance|shift type)\s+#?\{(?<expr>[^{}]*)\}", RegexOptions.Compiled);

    // The interpolation is only an id: userId, request.UserId, u.Id, SelectedUserId.Value, uid.
    private static readonly Regex JustAnId = new(@"(?:^|[^A-Za-z0-9_])(?:\w*Id|id|uid)(?:\.Value)?\s*$", RegexOptions.Compiled);

    private static readonly string[] WrittenWithAName = { "AuditText.", "await AuditLabel", "auditLabel", "AuditNameLookup." };

    // ---- the scanner ---------------------------------------------------------------------------------------------------

    private sealed record Violation(int Line, string Text);

    /// <summary>Every audit call in <paramref name="source"/> whose arguments hold a bare-id reference.</summary>
    private static List<Violation> FindViolations(string source, out int callCount)
    {
        var found = new List<Violation>();
        callCount = 0;
        foreach (Match call in AuditCall.Matches(source))
        {
            callCount++;
            var lineStart = source.LastIndexOf('\n', call.Index) + 1;
            if (source.AsSpan(lineStart, call.Index - lineStart).TrimStart().StartsWith("//"))
                continue;

            var end = EndOfArguments(source, call.Index + call.Length);
            var args = source.Substring(call.Index + call.Length, end - (call.Index + call.Length));
            foreach (Match reference in Reference.Matches(args))
            {
                var expr = reference.Groups["expr"].Value.Trim();
                if (WrittenWithAName.Any(w => expr.StartsWith(w, StringComparison.Ordinal)))
                    continue;
                if (!JustAnId.IsMatch(expr))
                    continue;
                var line = source.Take(call.Index).Count(c => c == '\n') + 1;
                found.Add(new Violation(line, Regex.Replace(reference.Value, @"\s+", " ")));
            }
        }
        return found;
    }

    /// <summary>The index of the ')' that closes a call whose '(' is just before <paramref name="start"/>; string literals
    /// (regular, verbatim, interpolated with nested quotes) are skipped, so a ')' inside text does not count.</summary>
    private static int EndOfArguments(string s, int start)
    {
        var depth = 1;
        var i = start;
        while (i < s.Length && depth > 0)
        {
            var c = s[i];
            if (c == '"')
            {
                i = SkipString(s, i);
                continue;
            }
            if (c == '(') depth++;
            else if (c == ')') depth--;
            i++;
        }
        return Math.Max(start, i - 1);
    }

    /// <summary>Index just after the string literal whose opening quote is at <paramref name="open"/>.</summary>
    private static int SkipString(string s, int open)
    {
        var interpolated = false;
        var verbatim = false;
        for (var b = open - 1; b >= 0 && (s[b] == '$' || s[b] == '@'); b--)
        {
            interpolated |= s[b] == '$';
            verbatim |= s[b] == '@';
        }

        var i = open + 1;
        while (i < s.Length)
        {
            var c = s[i];
            if (!verbatim && c == '\\')
            {
                i += 2;
                continue;
            }
            if (c == '"')
            {
                if (verbatim && i + 1 < s.Length && s[i + 1] == '"')
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            if (interpolated && c == '{')
            {
                if (i + 1 < s.Length && s[i + 1] == '{')
                {
                    i += 2;
                    continue;
                }
                i = SkipInterpolation(s, i + 1);
                continue;
            }
            i++;
        }
        return s.Length;
    }

    /// <summary>Index just after the '}' that closes an interpolation whose content starts at <paramref name="start"/>.</summary>
    private static int SkipInterpolation(string s, int start)
    {
        var depth = 1;
        var i = start;
        while (i < s.Length && depth > 0)
        {
            var c = s[i];
            if (c == '"')
            {
                i = SkipString(s, i);
                continue;
            }
            if (c == '{') depth++;
            else if (c == '}') depth--;
            i++;
        }
        return i;
    }

    // ---- the scanner is pinned ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("_audit.LogAsync(\"A\", \"E\", 1, $\"Assigned user {userId} to shift instance {shiftInstanceId}\");", 2)]
    [InlineData("_audit.LogUserActionAsync(1, \"A\", \"E\", 1, $\"Removed user {req.UserId} on chore type {req.ChoreTypeId}\");", 1)]
    [InlineData("_audit.LogAsync(action: \"A\", entityType: \"E\", entityId: 1, description: $\"Created chore '{t}' for user {data.AssigneeId} on {d:yyyy-MM-dd}\");", 1)]
    [InlineData("_audit.LogAsync(\"A\", \"E\", 1, $\"Assigned user {SelectedUserId.Value} to it\");", 1)]
    [InlineData("_audit.LogSystemActionAsync(\"A\", \"E\", 1, $\"User #{uid} moved from company #{companyId}\");", 2)]
    [InlineData("_audit.LogAsync(\"A\", \"E\", 1, $\"Set {(on ? \"x\" : \"y\")} for user {u.Id}\");", 1)]
    [InlineData("_auditLogService.TryLogUserActionAsync(actor, new AuditEntry(\"A\", \"E\", 1, $\"Approved leave of user {request.UserId}\"));", 1)]
    public void TheScanner_FlagsEveryBareIdReference(string source, int expected)
    {
        FindViolations(source, out var calls).Should().HaveCount(expected);
        calls.Should().Be(1);
    }

    [Theory]
    [InlineData("_audit.LogAsync(\"A\", \"E\", 1, $\"Assigned {AuditText.Person(id, name)} to {AuditText.Instance(i, n, d)}\");")]
    [InlineData("_audit.LogAsync(\"A\", \"E\", 1, $\"Assigned user '{user.DisplayName}' (UserId={user.Id})\");")]
    [InlineData("_audit.LogAsync(\"A\", \"E\", 1, $\"User {u.Email} enabled\");")]
    [InlineData("_audit.LogAsync(\"A\", \"E\", 1, $\"Renamed shift type {await AuditLabelAsync(st)}: a -> b\");")]
    [InlineData("_audit.LogAsync(\"A\", \"E\", 1, $\"Moved user {await AuditNameLookup.PersonAsync(_db, id)} to company {await AuditNameLookup.DeskAsync(_db, c)}\");")]
    [InlineData("_audit.LogAsync(\"A\", \"E\", 1, $\"Valid user {valid}\");")]
    [InlineData("// _audit.LogAsync(\"A\", \"E\", 1, $\"user {userId}\");")]
    [InlineData("_audit.LogAsync(\"A\", \"E\", 1, \"Created by user ({x})\");")]
    public void TheScanner_AcceptsReferencesThatCarryAName(string source)
    {
        FindViolations(source, out _).Should().BeEmpty();
    }

    [Fact]
    public void TheScanner_ReadsPastNestedQuotesAndBracesInsideAnInterpolation()
    {
        const string source =
            "_audit.LogAsync(\"A\", \"E\", 1, $\"Set eligibility (gender={g?.ToString() ?? \"none\"}, officer={o}) for user {id}\");\n" +
            "var x = Foo(\"user {userId}\");";

        var violations = FindViolations(source, out var calls);

        calls.Should().Be(1);
        violations.Should().ContainSingle().Which.Text.Should().Contain("user {id}");
    }

    // ---- the application ------------------------------------------------------------------------------------------------

    [Fact]
    public void NoAuditCallInPagesServicesOrControllers_DescribesAPersonADeskOrAShiftByABareId()
    {
        var repo = CssTestHelpers.LocateRepoRoot();
        var violations = new List<string>();
        var calls = 0;

        foreach (var root in Roots)
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(repo, root), "*.cs", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(file) == "AuditLogService.cs")
                    continue;
                var source = File.ReadAllText(file, Encoding.UTF8);
                var found = FindViolations(source, out var n);
                foreach (var v in found)
                    violations.Add($"{Path.GetRelativePath(repo, file).Replace('\\', '/')}:{v.Line}  {v.Text}");
                calls += n;
            }
        }

        calls.Should().BeGreaterThan(150, "the scan must see the audit call sites, or a clean result means nothing");
        violations.Should().BeEmpty("an audit description names the people, desks and shifts it mentions: write them with AuditText / AuditNameLookup (\"name (id)\"). Found:\n{0}",
            string.Join("\n", violations));
    }
}
