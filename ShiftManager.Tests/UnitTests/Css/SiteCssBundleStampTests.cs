using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// FX-FINAL (release drill QA-03b, DEP-1, severity 3): a returning browser kept the OLD <c>calendar.css</c> after a release.
///
/// Cause: the layout links <c>/css/site.css?v=&lt;hash of the FILE site.css&gt;</c> (<c>asp-append-version</c>, answered with a one-year
/// <c>immutable</c> cache header) and site.css only <c>@import</c>s the real stylesheets (tokens, components, navigation, calendar, ...).
/// The pipeline appends a fresh <c>?v=</c> to every import, but only inside the SERVED text of site.css. When a release changes
/// calendar.css and leaves site.css untouched, the <c>?v=</c> of site.css is the same on both builds, the browser never asks for it
/// again, and so it never learns of the new import URL: it keeps the old calendar.css (QA-03b: browser hash 7d07be7a, server 287abe6a).
///
/// Fix: site.css carries one stamp comment, <c>/* css-bundle: &lt;12 hex&gt; ... */</c>, the hash of the files it imports. A comment is
/// stripped from the served text (the served site.css is byte-identical in length and content), but it changes the FILE, so the
/// <c>?v=</c> of site.css changes with every change of an imported stylesheet. This test makes that deterministic instead of a thing to
/// remember: change any imported stylesheet and the stamp is wrong until it is updated (the failure message prints the new value).
///
/// The hash covers each imported file as UTF-8 text with the line ends normalised (CRLF = LF, no BOM), in import order, with the file
/// name, so it is the same on every machine and checkout. A new <c>@import</c> is covered automatically (the list is read from site.css).
/// <c>calendar-annotations.css</c> and the other stylesheets the layout links directly are not imported and carry their own <c>?v=</c>.
/// </summary>
public class SiteCssBundleStampTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex ImportRegex = new(@"@import\s+url\('(?<file>[A-Za-z0-9._-]+\.css)'\)\s*;", RegexOptions.Compiled);
    private static readonly Regex StampRegex = new(@"/\* css-bundle: (?<hash>[0-9a-f]{12}) ", RegexOptions.Compiled);

    private static string CssPath(string file) => Path.Combine(CssTestHelpers.LocateRepoRoot(), "wwwroot", "css", file);

    private static string SiteCss => File.ReadAllText(CssPath("site.css"), Encoding.UTF8);

    private static List<string> Imports() => ImportRegex.Matches(CommentRegex.Replace(SiteCss, "")).Select(m => m.Groups["file"].Value).ToList();

    private static string Normalised(string file) =>
        File.ReadAllText(CssPath(file), Encoding.UTF8).TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string ExpectedStamp()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Imports())
        {
            hash.AppendData(Encoding.UTF8.GetBytes(file + "\n"));
            hash.AppendData(Encoding.UTF8.GetBytes(Normalised(file)));
            hash.AppendData(Encoding.UTF8.GetBytes("\n"));
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()[..12];
    }

    [Fact]
    public void SiteCss_ImportsAreAllInTheSimpleFormTheStampCovers()
    {
        var stripped = CommentRegex.Replace(SiteCss, "");

        Imports().Should().NotBeEmpty();
        Regex.Matches(stripped, "@import", RegexOptions.None, TimeSpan.FromSeconds(5)).Count.Should().Be(Imports().Count,
            "every @import of site.css must be written as @import url('file.css'); so the stamp covers it");
        Imports().Should().OnlyHaveUniqueItems();
        Imports().Should().Contain("calendar.css");
    }

    [Fact]
    public void SiteCss_CarriesOneStampComment_ThatIsTheHashOfTheImportedFiles()
    {
        var stamps = StampRegex.Matches(SiteCss);

        stamps.Should().HaveCount(1, "site.css must carry exactly one '/* css-bundle: <12 hex> ... */' comment (DEP-1)");
        stamps[0].Groups["hash"].Value.Should().Be(ExpectedStamp(),
            $"an imported stylesheet changed: set the stamp in wwwroot/css/site.css to 'css-bundle: {ExpectedStamp()}'. The stamp changes the file site.css, and with it " +
            "the ?v= of /css/site.css (immutable for a year), so a returning browser fetches site.css again and with it the new imports");
    }

    [Fact]
    public void TheStamp_IsAComment_SoTheServedStylesheetDoesNotChange()
    {
        var stamp = StampRegex.Match(SiteCss);

        stamp.Success.Should().BeTrue();
        var open = SiteCss.LastIndexOf("/*", stamp.Index + 2, StringComparison.Ordinal);
        var close = SiteCss.IndexOf("*/", stamp.Index, StringComparison.Ordinal);
        open.Should().Be(stamp.Index);
        close.Should().BeGreaterThan(stamp.Index, "the stamp is a closed comment: the minifier drops it and the served text is unchanged");
        SiteCss[stamp.Index..close].Should().NotContain("@import", "the stamp comment must not contain an import");
    }
}
