using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-01b regression fence over the Razor source. A stored color (a <c>Color</c> / <c>RowColor</c> / <c>TabColor</c> / <c>ColorHex</c> / <c>TypeColor</c> / <c>TypeFill</c> / <c>TypeText</c>
/// member) may reach an inline <c>style</c>, a CSS custom-property declaration or a <c>data-color</c> attribute (which
/// the quick-entry script copies into <c>style.cssText</c>) only through the strict <c>#RRGGBB</c> sanitizer:
/// <c>ColorUtilities.SanitizeHexColor</c> or <c>StoredColorStyle</c> (which uses it). Razor HTML-encodes the value, so it
/// cannot break out of the attribute, but it can still inject further CSS declarations (<c>red; outline: ...</c>).
///
/// <para><b>What the scan checks.</b> The render tests cover each sink that can be rendered
/// (<c>CalendarRowColorRenderTests</c>, <c>StoredColorSinkRenderTests</c>, <c>ColorSwatchRenderTests</c>); this scan covers
/// the rest and fails for a sink added later without the sanitizer. For every Razor file under <c>Pages</c> and
/// <c>Views</c> it looks at (1) every HTML start tag, joined across physical lines (a wrapped attribute is one element),
/// and (2) every remaining physical line outside a start tag (Razor code that builds a style string). A piece of text is a
/// CSS context when it contains <c>style=</c>, <c>data-color=</c> or a <c>--custom-property:</c> declaration. In a CSS
/// context, every read of a color member (<c>x.Color</c>, <c>x?.Color</c>, <c>x!.Color</c>, <c>items[0].Color</c>,
/// <c>GetX().Color</c>) must sit INSIDE the argument list of a <c>SanitizeHexColor(</c> or <c>StoredColorStyle.X(</c> call.
/// A sanitized read next to a raw one, or a sanitizer that does not wrap the read, is therefore flagged. Razor comments
/// are ignored.</para>
///
/// <para><b>What it does NOT check (known limits; do not read more into a green run).</b></para>
/// <list type="bullet">
/// <item>A color copied to a local first (<c>var c = x.Color;</c> then <c>style="...@c"</c>): the read is not in a CSS
/// context and the local carries no marker, so a scan cannot tell it from a harmless one without data-flow analysis. Such
/// a sink is not detected. (The sanitized form, <c>var c = SanitizeHexColor(x.Color);</c>, is fine and is the idiom to
/// use.)</item>
/// <item>A color under another name (<c>ThemeColor</c>, <c>Hex</c>, <c>Fill</c>), one returned by a method, one passed as
/// a partial's model (the partial's <c>@Model</c> is not a <c>.Color</c> read: <c>_ColorSwatch</c> is covered by its own
/// render test), and anything outside <c>.cshtml</c> (JavaScript, C# that builds a style string, resx).</item>
/// <item>Text OUTSIDE start tags (Razor code that builds a style string) is checked per PHYSICAL line, so a C# statement
/// wrapped between the CSS marker and the read (<c>string.Format("--row-color: {0}",</c> on one line and
/// <c>row.Color)</c> on the next) is not flagged. Inside a start tag the whole element is one piece and wrapping is
/// handled.</item>
/// <item>The start-tag reader is a small lexer for Razor attributes (quotes, <c>@( ... )</c>, C# string literals). An
/// unusual construct (a <c>'"'</c> character literal, a raw-string attribute) can mislead it.</item>
/// </list>
///
/// <para><b>Self-test.</b> <see cref="Offenders"/> is the matching function; <c>Guard_Flags</c> / <c>Guard_DoesNotFlag</c>
/// feed it hand-written snippets: every bypass found in the phase A review must be flagged and every sanitized idiom in the
/// commit must pass.</para>
///
/// <para><b>Allowlist</b> (one entry; add one only with a reason and a covering test): <c>dayNote.TabColor</c> in
/// <c>ExcelCalendarTable/Default.cshtml</c>. <c>CalendarDayNoteService.SafeTabColor</c> returns only a strict #RRGGBB
/// (P0-01), so every <c>DayNoteView.TabColor</c> is safe by construction (<c>CalendarDayNoteServiceTests</c>).</para>
/// </summary>
public sealed class StoredColorRazorGuardTests
{
    /// <summary>A CSS context: an inline style, a data-color attribute, or a custom-property declaration being built.</summary>
    private static readonly Regex CssContext = new(@"\bstyle\s*=|\bdata-color\s*=|--[a-z][a-z-]*\s*:", RegexOptions.IgnoreCase);

    /// <summary>A read of a stored-color member: <c>x.Color</c>, <c>x?.Color</c>, <c>x!.Color</c>, <c>a[0].Color</c>, <c>F().Color</c>. Plan 11 widened the
    /// member list with the colour members of the coloured shift types (<c>ColorHex</c>, <c>TypeColor</c>, <c>TypeFill</c>, <c>TypeText</c>): they carry a stored colour too.</summary>
    private static readonly Regex ColorRead =
        new(@"(?:(?<recv>\w+)|[\)\]])[?!]*\.(?<member>Color|RowColor|TabColor|ColorHex|TypeColor|TypeFill|TypeText)\b");

    /// <summary>The opening of a sanitizer call; its argument list is what counts as "sanitized".</summary>
    private static readonly Regex SanitizerCall =
        new(@"\bSanitizeHexColor\s*\(|\bStoredColorStyle\s*\.\s*\w+\s*\(");

    private static readonly Regex RazorComment = new(@"@\*.*?\*@", RegexOptions.Singleline);

    /// <summary>File suffix (forward slashes), receiver and member that are sanitized at the source, see the class comment.</summary>
    private static readonly (string FileSuffix, string Receiver, string Member)[] SanitizedAtTheSource =
    {
        ("ExcelCalendarTable/Default.cshtml", "dayNote", "TabColor"),
    };

    // ---- the matching function ------------------------------------------------------------------------------

    /// <summary>The offending places of one Razor file's text, each as <c>path:line: text</c> (empty when the file is clean).</summary>
    internal static List<string> Offenders(string source, string path)
    {
        var file = path.Replace('\\', '/');
        var normalized = source.Replace("\r\n", "\n");
        var text = BlankOut(normalized, RazorComment.Matches(normalized).Select(m => (m.Index, m.Index + m.Length)));
        var tags = FindStartTags(text);
        var offenders = new List<string>();

        foreach (var (start, end) in tags)
            Check(text, start, end, file, offenders);

        var outside = BlankOut(text, tags);
        var lineStart = 0;
        foreach (var line in outside.Split('\n'))
        {
            Check(outside, lineStart, lineStart + line.Length, file, offenders);
            lineStart += line.Length + 1;
        }

        return offenders;
    }

    private static void Check(string buffer, int start, int end, string file, List<string> offenders)
    {
        var piece = buffer.Substring(start, end - start);
        if (!CssContext.IsMatch(piece)) return;

        var sanitized = SanitizerCall.Matches(piece)
            .Select(m => (From: m.Index + m.Length, To: ClosingParen(piece, m.Index + m.Length - 1)))
            .ToList();

        foreach (Match read in ColorRead.Matches(piece))
        {
            if (sanitized.Any(s => read.Index >= s.From && read.Index < s.To)) continue;
            var receiver = read.Groups["recv"].Value;
            var member = read.Groups["member"].Value;
            if (SanitizedAtTheSource.Any(e => file.EndsWith(e.FileSuffix, StringComparison.Ordinal)
                                              && e.Receiver == receiver && e.Member == member))
                continue;

            var line = buffer.Take(start + read.Index).Count(c => c == '\n') + 1;
            var shown = Regex.Replace(piece, @"\s+", " ").Trim();
            offenders.Add($"{file}:{line}: {(shown.Length > 170 ? shown[..170] + "..." : shown)}");
            return; // one entry per element / line is enough
        }
    }

    /// <summary>Index of the <c>)</c> that closes the <c>(</c> at <paramref name="open"/>, skipping C# string literals; the end when unbalanced.</summary>
    private static int ClosingParen(string s, int open)
    {
        var depth = 0;
        for (var i = open; i < s.Length; i++)
        {
            switch (s[i])
            {
                case '"': i = SkipString(s, i); break;
                case '(': depth++; break;
                case ')':
                    depth--;
                    if (depth == 0) return i;
                    break;
            }
        }
        return s.Length;
    }

    /// <summary>Index of the closing quote of the C# string literal that opens at <paramref name="open"/>.</summary>
    private static int SkipString(string s, int open)
    {
        for (var i = open + 1; i < s.Length; i++)
        {
            if (s[i] == '\\') i++;
            else if (s[i] == '"') return i;
        }
        return s.Length - 1;
    }

    /// <summary>Every HTML start tag (<c>&lt;name ... &gt;</c>), across physical lines, as [start, end).</summary>
    private static List<(int Start, int End)> FindStartTags(string t)
    {
        var tags = new List<(int, int)>();
        for (var i = 0; i < t.Length; i++)
        {
            if (t[i] != '<' || i + 1 >= t.Length || !char.IsLetter(t[i + 1])) continue;
            var end = TagEnd(t, i);
            if (end < 0) continue;
            tags.Add((i, end));
            i = end - 1;
        }
        return tags;
    }

    /// <summary>
    /// The index after the <c>&gt;</c> that ends the start tag opening at <paramref name="start"/>, or -1 when it is not a
    /// start tag. A <c>&gt;</c> inside an attribute value or inside a Razor <c>@( ... )</c> expression does not end it.
    /// </summary>
    private static int TagEnd(string t, int start)
    {
        var depth = 0;
        var quote = '\0';
        for (var j = start + 1; j < t.Length; j++)
        {
            var c = t[j];
            if (depth > 0)
            {
                if (c == '"') j = SkipString(t, j);
                else if (c == '(') depth++;
                else if (c == ')') depth--;
                continue;
            }
            if (c == '@' && j + 1 < t.Length && t[j + 1] == '(') { depth = 1; j++; continue; }
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c == '"' || c == '\'') { quote = c; continue; }
            if (c == '>') return j + 1;
            if (c == '<') return -1; // another tag opens first: this '<' was not a start tag
        }
        return -1;
    }

    /// <summary>The text with each range replaced by spaces (newlines kept, so offsets and line numbers stay valid).</summary>
    private static string BlankOut(string text, IEnumerable<(int Start, int End)> ranges)
    {
        var sb = new StringBuilder(text);
        foreach (var (start, end) in ranges)
            for (var i = start; i < end; i++)
                if (sb[i] != '\n') sb[i] = ' ';
        return sb.ToString();
    }

    // ---- the real source ------------------------------------------------------------------------------------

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
    public void NoRazorFileReadsAStoredColorIntoACssContext_WithoutTheSanitizer()
    {
        var root = CssTestHelpers.LocateRepoRoot();
        var files = RazorFiles().ToList();
        files.Should().NotBeEmpty("the scan must have something to scan");

        var offenders = files
            .SelectMany(file => Offenders(File.ReadAllText(file), Path.GetRelativePath(root, file)))
            .ToList();

        offenders.Should().BeEmpty(
            "a stored color may reach style / data-color / a custom property only through ColorUtilities.SanitizeHexColor "
            + "or StoredColorStyle (see the class comment for what this scan cannot see); these places read one without it:\n"
            + string.Join("\n", offenders));
    }

    // ---- self-test: the matching function, fed hand-written snippets ----------------------------------------

    private const string SamplePath = "Pages/Test/Sample.cshtml";
    private const string DefaultViewPath = "Pages/Shared/Components/ExcelCalendarTable/Default.cshtml";

    /// <summary>Unsanitized reads the guard must flag, including every bypass found in the phase A review.</summary>
    public static TheoryData<string, string> MustFlag() => new()
    {
        { "plain one-line read", "<span style=\"background: @x.Color\"></span>" },
        { "null-conditional read ?.", "<span style=\"background: @(x?.Color)\"></span>" },
        { "null-forgiving read !.", "<span style=\"background: @(x!.Color)\"></span>" },
        { "RowColor member", "<span style=\"--row-color: @row.RowColor\"></span>" },
        { "indexer receiver", "<span style=\"background: @items[0].Color\"></span>" },
        { "method-call receiver", "<span style=\"background: @GetX().Color\"></span>" },
        { "style value wrapped onto the next line", "<span class=\"dot\" style=\"width: 12px;\n      background: @x.Color\"></span>" },
        { "style attribute and read on different lines", "<span class=\"dot\"\n      style=\"\n      background: @x.Color\"></span>" },
        { "data-color wrapped onto the next line", "<option value=\"1\"\n        data-color=\"\n        @dt.Color\">x</option>" },
        { "sanitized read plus a second raw read in one attribute", "<span style=\"@(ShiftManager.Services.ColorUtilities.SanitizeHexColor(x.Color) ?? x.Color)\"></span>" },
        { "sanitized read in another attribute of the element", "<option data-icon=\"@(ShiftManager.Services.ColorUtilities.SanitizeHexColor(a.Color))\" data-color=\"@dt.Color\">x</option>" },
        { "sanitizer call that does not wrap the read", "<span style=\"@(StoredColorStyle.Declaration(\"color\", \"#fff\")) @x.Color\"></span>" },
        { "greater-than inside the expression", "<span style=\"@(a > b ? x.Color : null)\"></span>" },
        { "custom-property string in code", "@{\n    var style = $\"--row-color: {row.Color}\";\n}" },
        { "TabColor outside the allowlisted file", "<span style=\"@(dayNote.TabColor != null ? \"background:\" + dayNote.TabColor : null)\"></span>" },
        { "TypeColor member (a coloured shift type, plan 11)", "<span style=\"background: @item.TypeColor\"></span>" },
        { "ColorHex member in data-color (plan 11)", "<button data-color=\"@Model.ColorHex\">x</button>" },
    };

    /// <summary>Every correctly sanitized idiom used in the commit, plus contexts that are not CSS.</summary>
    public static TheoryData<string, string> MustNotFlag() => new()
    {
        { "helper result, no read", "<span class=\"color-swatch\" style=\"@(swatchStyle == null ? null : swatchStyle + \";\")\"></span>" },
        { "StoredColorStyle.Declaration", "<span style=\"@(ShiftManager.ViewComponents.StoredColorStyle.Declaration(\"background-color\", dt.Color))\"></span>" },
        { "SanitizeHexColor with a fallback (data-color)", "<option value=\"@ct.Id\" data-color=\"@(ShiftManager.Services.ColorUtilities.SanitizeHexColor(ct.Color) ?? \"#6B7280\")\">x</option>" },
        { "SanitizeHexColor without a fallback (data-color)", "<option data-icon=\"@dt.Icon\" data-color=\"@(ShiftManager.Services.ColorUtilities.SanitizeHexColor(dt.Color))\">x</option>" },
        { "SanitizeHexColor with a fallback (style)", "<span class=\"cal-toolbar__legend-color\" style=\"background-color: @(ShiftManager.Services.ColorUtilities.SanitizeHexColor(Model.Color) ?? \"#6B7280\")\"></span>" },
        { "wrapped start tag, sanitized", "<span class=\"cat-color-dot\" aria-hidden=\"true\"\n      style=\"display:inline-block; width:12px; background:@(ShiftManager.Services.ColorUtilities.SanitizeHexColor(Model.Color) ?? \"#888\");\"></span>" },
        { "group color custom property", "<td colspan=\"@totalColCount\" style=\"@(ShiftManager.ViewComponents.StoredColorStyle.Declaration(\"--group-color\", group.Color) ?? \"\")\">" },
        { "row color in code", "@{\n    var style = ShiftManager.ViewComponents.StoredColorStyle.Declaration(\"--row-color\", row.Color) ?? \"\";\n}" },
        { "pattern variable from the sanitizer", "@if (ShiftManager.Services.ColorUtilities.SanitizeHexColor(c.Color) is { } categoryDotColor)\n{\n    <span class=\"color-dot\" style=\"background-color: @categoryDotColor;\"></span>\n}" },
        { "multi-line button with a sanitized data-color", "<button type=\"button\" class=\"btn btn-ghost\"\n        data-id=\"@jt.Id\"\n        data-color=\"@(ShiftManager.Services.ColorUtilities.SanitizeHexColor(jt.Color) ?? \"\")\"\n        data-sort-order=\"@jt.SortOrder\"\n        onclick=\"openEditModal(this)\">x</button>" },
        { "color input value (not a CSS context)", "<input class=\"form-input\" type=\"color\" name=\"EditColor\" value=\"@(ct.Color ?? \"#3b82f6\")\" />" },
        { "hex text in a code element (not a CSS context)", "<code>@dt.Color</code>" },
        { "Razor comment", "@* style=\"@x.Color\" is only mentioned here *@" },
        { "StoredColorStyle.Declaration of a TypeFill (plan 11)", "<span style=\"@(ShiftManager.ViewComponents.StoredColorStyle.Declaration(\"--type-fill\", x.TypeFill))\"></span>" },
        { "SanitizeHexColor of a TypeText (plan 11)", "<span style=\"color: @(ShiftManager.Services.ColorUtilities.SanitizeHexColor(x.TypeText) ?? \"#000000\")\"></span>" },
    };

    [Theory]
    [MemberData(nameof(MustFlag))]
    public void Guard_Flags(string name, string source)
        => Offenders(source, SamplePath).Should().NotBeEmpty($"the guard must flag: {name}");

    [Theory]
    [MemberData(nameof(MustNotFlag))]
    public void Guard_DoesNotFlag(string name, string source)
        => Offenders(source, SamplePath).Should().BeEmpty($"the guard must accept: {name}");

    [Fact]
    public void Guard_AllowsTheDayNoteTabColor_OnlyInTheCalendarTableView()
    {
        const string element = "<span class=\"excel-calendar__day-note-tab-dot\"\n      style=\"@(dayNote.TabColor != null ? \"background:\" + dayNote.TabColor : null)\"></span>";

        Offenders(element, DefaultViewPath).Should().BeEmpty("CalendarDayNoteService.SafeTabColor sanitizes DayNoteView.TabColor");
        Offenders(element, DefaultViewPath.Replace('/', '\\')).Should().BeEmpty("a Windows-style relative path matches too");
        Offenders(element, SamplePath).Should().NotBeEmpty("the exception is for that one file");
        Offenders("<span style=\"@(other.TabColor)\"></span>", DefaultViewPath).Should().NotBeEmpty("the exception is for that one member");
    }

    [Fact]
    public void Guard_ReportsTheLineOfTheRead()
    {
        var offenders = Offenders("<div>\n<span class=\"a\"\n   style=\"x: @y.Color\"></span>\n</div>", SamplePath);

        offenders.Should().ContainSingle().Which.Should().StartWith($"{SamplePath}:3:");
    }
}
