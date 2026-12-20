using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Data.SeedData;
using ShiftManager.Services;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// <see cref="GrantUsage.NotChecked"/> is what the Owner pages print next to a grant ("nothing in the app checks this"). It must
/// never be a guess: this test scans the source for every seeded grant key and compares. A grant counts as CHECKED when its key appears
/// as a quoted string in code (<c>HasGrantAsync(..., "Key")</c>, <c>Policy = "Grant:Key"</c>, a nav entry, <c>&lt;require-grant key="Key"&gt;</c>),
/// but not in a comment, a localization lookup, the seed, the tests, or the two catalogue files that merely LIST keys.
/// </summary>
public class GrantUsageRegistryTests
{
    private static readonly string[] SkippedDirectories =
        { "bin", "obj", "Migrations", "Backups", "FinalProductPublish", "node_modules", "packages", "publish", "ShiftManager.Tests", "lib" };

    // Files that list grant keys without checking them: the Owner Hub catalogue of "which grants exist", the localization table, and the registry itself.
    private static readonly string[] CatalogueFiles = { "Pages/Owner/Hub/Grants.cshtml.cs", "Pages/Shared/_LocalizationScript.cshtml", "Services/GrantUsage.cs" };

    private static readonly Regex LocalizationLookup =
        new(@"(Localizer\[|\bloc key=|\bL\(|\bt\(|Localizer\.GetString\()\s*$|<loc\s+key\s*=\s*$", RegexOptions.Compiled);

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));

    private static IEnumerable<string> SourceFiles(string root)
    {
        foreach (var path in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            var parts = rel.Split('/');
            if (parts.Take(parts.Length - 1).Any(p => SkippedDirectories.Contains(p) || p.StartsWith('.') || p.StartsWith("ProjectPublish")))
                continue;
            if (rel.StartsWith("Data/SeedData/") || rel.StartsWith("wwwroot/lib") || CatalogueFiles.Contains(rel)) continue;
            if (path.EndsWith(".min.js") || path.Contains("Designer")) continue;
            if (path.EndsWith(".cs") || path.EndsWith(".cshtml") || path.EndsWith(".js")) yield return path;
        }
    }

    private static Dictionary<string, string> CheckedKeys(IEnumerable<string> keys)
    {
        var root = RepoRoot();
        var patterns = keys.ToDictionary(k => k, k => new Regex("\"(?:Grant:)?" + Regex.Escape(k) + "\"", RegexOptions.Compiled));
        var found = new Dictionary<string, string>();
        foreach (var file in SourceFiles(root))
        {
            var isCs = file.EndsWith(".cs");
            foreach (var raw in File.ReadLines(file))
            {
                var trimmed = raw.TrimStart();
                if (trimmed.StartsWith("//") || trimmed.StartsWith("*") || trimmed.StartsWith("@*") || trimmed.StartsWith("<!--")) continue;
                var code = isCs ? Regex.Replace(raw, "//.*$", "") : raw;
                if (!code.Contains('"')) continue;
                foreach (var (key, pattern) in patterns)
                {
                    if (found.ContainsKey(key)) continue;
                    foreach (Match m in pattern.Matches(code))
                    {
                        if (LocalizationLookup.IsMatch(code[..m.Index])) continue;
                        found[key] = Path.GetRelativePath(root, file).Replace('\\', '/') + ": " + raw.Trim();
                        break;
                    }
                }
            }
        }
        return found;
    }

    [Fact]
    public void TheRegistry_MatchesWhatTheCodeActuallyChecks_InBothDirections()
    {
        var keys = GrantTypeSeed.GetGrantTypes().Select(g => g.Key).ToList();
        var checkedInCode = CheckedKeys(keys);

        var listedButChecked = GrantUsage.NotChecked.Where(checkedInCode.ContainsKey).OrderBy(k => k).Select(k => k + " <- " + checkedInCode[k]).ToList();
        var checkedMissingFromList = keys.Where(k => !checkedInCode.ContainsKey(k) && !GrantUsage.NotChecked.Contains(k)).OrderBy(k => k).ToList();

        listedButChecked.Should().BeEmpty("these are checked by the app now: remove them from GrantUsage.NotChecked");
        checkedMissingFromList.Should().BeEmpty("nothing checks these: add them to GrantUsage.NotChecked so the Owner is told");
    }

    [Fact]
    public void EveryListedKey_IsARealGrantType()
    {
        var keys = GrantTypeSeed.GetGrantTypes().Select(g => g.Key).ToHashSet();
        GrantUsage.NotChecked.Where(k => !keys.Contains(k)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("ManageJoinRequests")]   // decides the Users list
    [InlineData("EditCompanyUsers")]     // every user write
    [InlineData("AssignRoles")]
    [InlineData("AdminAccess")]
    public void TheGrantsThatMatterMost_AreNeverReportedAsUnused(string key) => GrantUsage.IsChecked(key).Should().BeTrue();

    [Theory]
    [InlineData("CreateUsers")]          // the grant the earlier manual attempt edited
    [InlineData("ViewAllUsers")]
    public void TheGrantsThatLookLikeTheUserGates_ButAreNot_AreReported(string key) => GrantUsage.IsChecked(key).Should().BeFalse();
}
