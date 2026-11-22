using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-01b regression fence over the Razor source. A stored color (a <c>Color</c> / <c>RowColor</c> / <c>TabColor</c>
/// member) may reach an inline <c>style</c>, a CSS custom-property declaration or a <c>data-color</c> attribute (which
/// the quick-entry script copies into <c>style.cssText</c>) only through the strict <c>#RRGGBB</c> sanitizer:
/// <c>ColorUtilities.SanitizeHexColor</c> or <c>StoredColorStyle</c> (which uses it). Razor HTML-encodes the value, so
/// it cannot break out of the attribute, but it can still inject further CSS declarations (<c>red; outline: ...</c>).
///
/// The render tests cover each sink that can be rendered (<c>CalendarRowColorRenderTests</c>,
/// <c>StoredColorSinkRenderTests</c>); this test covers the rest, and fails for any sink added later without the
/// sanitizer. It is a line scan, deliberately simple: a line that is a CSS context (<c>style=</c>, <c>data-color=</c> or a
/// <c>--custom-property:</c> declaration) and reads a color member must also name the sanitizer.
///
/// The one exception is listed below with its reason; an exception is added only with a reason and a covering test.
/// </summary>
public sealed class StoredColorRazorGuardTests
{
    /// <summary>A CSS context: an inline style, a data-color attribute, or a custom-property declaration being built.</summary>
    private static readonly Regex CssContext = new("style=|data-color=|--[a-z][a-z-]*:", RegexOptions.IgnoreCase);

    /// <summary>A read of a stored-color member: <c>x.Color</c>, <c>x.RowColor</c>, <c>x.TabColor</c>.</summary>
    private static readonly Regex ColorRead = new(@"\b\w+\.(?:Color|RowColor|TabColor)\b");

    /// <summary>
    /// File (suffix) and member that are sanitized somewhere else, with the test that covers it.
    /// <c>dayNote.TabColor</c>: <c>CalendarDayNoteService.SafeTabColor</c> returns only a strict #RRGGBB (P0-01), so
    /// every <c>DayNoteView.TabColor</c> is safe by construction (<c>CalendarDayNoteServiceTests</c>).
    /// </summary>
    private static readonly (string FileSuffix, string Member)[] SanitizedAtTheSource =
    {
        (Path.Combine("ExcelCalendarTable", "Default.cshtml"), "dayNote.TabColor"),
    };

    private static IEnumerable<string> RazorFiles()
    {
        var root = CssTestHelpers.LocateRepoRoot();
        foreach (var dir in new[] { "Pages", "Views" })
        {
            var path = Path.Combine(root, dir);
            if (!Directory.Exists(path)) continue;
            foreach (var file in Directory.EnumerateFiles(path, "*.cshtml", SearchOption.AllDirectories))
                yield return file;
        }
    }

    [Fact]
    public void NoRazorLineReadsAStoredColorIntoACssContext_WithoutTheSanitizer()
    {
        var root = CssTestHelpers.LocateRepoRoot();
        var offenders = new List<string>();

        foreach (var file in RazorFiles())
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (!CssContext.IsMatch(line)) continue;
                var read = ColorRead.Match(line);
                if (!read.Success) continue;
                if (line.Contains("SanitizeHexColor(", StringComparison.Ordinal)
                    || line.Contains("StoredColorStyle.", StringComparison.Ordinal))
                    continue;
                if (SanitizedAtTheSource.Any(e => file.EndsWith(e.FileSuffix, StringComparison.Ordinal)
                                                  && line.Contains(e.Member, StringComparison.Ordinal)))
                    continue;

                offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {line.Trim()}");
            }
        }

        offenders.Should().BeEmpty(
            "a stored color may reach style / data-color / a custom property only through ColorUtilities.SanitizeHexColor "
            + "or StoredColorStyle; these lines read one without it:\n" + string.Join("\n", offenders));
    }
}
