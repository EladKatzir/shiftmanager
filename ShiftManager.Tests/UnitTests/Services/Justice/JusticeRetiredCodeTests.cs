using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// Plan 10, B6 (4.10): the code the redesign replaced is gone, not just unused. A source scan of <c>Services/</c>, <c>Pages/</c>,
/// <c>Models/</c> and <c>wwwroot/js/</c> finds none of the retired names. The names are the members of the old
/// <c>IJusticeService</c> that <c>GetFairnessViewAsync</c> / <c>GetWhereToFocusAsync</c> replaced, the private helpers that only
/// served them, the old view-model records, and the old stylesheet.
/// </summary>
public sealed class JusticeRetiredCodeTests
{
    /// <summary>The retired names (plan 4.10 and 5.1 "Deleted (B6)"). Matched as whole words; the stylesheet name as a literal.</summary>
    private static readonly string[] RetiredNames =
    {
        "GetJusticeViewAsync", "GetComparisonViewAsync", "GetSparklineSeriesAsync", "GetTargetsAsync", "GetInContextViewAsync",
        "ComputeSharesAndBothBases", "SumShiftCapacityPerCompanyAsync", "ResolveExpectedForCompanyOrMolecule",
        "JusticeQuery", "JusticeRow", "InContextJusticeViewModel", "justice.css",
    };

    private static readonly string[] ScannedRoots = { "Services", "Pages", "Models", Path.Combine("wwwroot", "js") };

    private static readonly string[] ScannedExtensions = { ".cs", ".cshtml", ".js" };

    [Fact]
    public void TheRetiredJusticeCode_IsGone_FromServicesPagesModelsAndTheScripts()
    {
        var root = CssTestHelpers.LocateRepoRoot();
        var patterns = RetiredNames.ToDictionary(
            n => n,
            n => new Regex(n.Contains('.') ? Regex.Escape(n) : @"\b" + n + @"\b", RegexOptions.CultureInvariant));

        var findings = new List<string>();
        foreach (var scanned in ScannedRoots)
        {
            var folder = Path.Combine(root, scanned);
            Directory.Exists(folder).Should().BeTrue("the scanned folder " + scanned + " must exist");

            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                if (!ScannedExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) continue;
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/obj/") || relative.Contains("/bin/")) continue;

                var text = File.ReadAllText(file);
                foreach (var (name, pattern) in patterns)
                    if (pattern.IsMatch(text))
                        findings.Add(relative + ": " + name);
            }
        }

        // The old stylesheet is a file, not a name in a source file: it must be gone from disk too (nothing links it any more).
        if (File.Exists(Path.Combine(root, "wwwroot", "css", "justice.css")))
            findings.Add("wwwroot/css/justice.css: the file still exists");

        // One string, so a failure lists every file and name at once (a collection assertion prints only the first item).
        string.Join("; ", findings).Should().BeEmpty("the retired Justice members, helpers, records and stylesheet are deleted (plan 10, 4.10)");
    }
}
