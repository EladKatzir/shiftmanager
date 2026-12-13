using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-04 fix round 1: numbers that live in two languages must be ONE number. The Cell Notes script cannot import a C# constant or a
/// CSS media query, so each copy is pinned to its source here - when one moves, the test names the other.
/// <list type="bullet">
/// <item><c>NOTE_MAX_LENGTH</c> (script) = <see cref="AnnotationTextNormalizer.CellNoteMaxLength"/> (server): the editor's counter and
/// its local "too long" refusal must stop exactly where the server does, or a note the panel allows is a 400 and a note it refuses is
/// one the server would take.</item>
/// <item><c>NARROW_MAX</c> (script: "the grid is in its compact layout up to and including this width, so a cell opens the full-screen
/// page") = the one <c>@media (max-width: Npx)</c> breakpoint of <c>calendar-annotations.css</c> (UI-02's compact layout). The script
/// once said 767 and the stylesheet 768: at exactly 768 px the grid was compact and the cell opened a docked panel on it.</item>
/// </list>
/// </summary>
public sealed class CellNotesSharedConstantsTests
{
    private static string Script => CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-cell-notes.js");

    private static int ScriptConstant(string name)
    {
        var m = Regex.Match(Script, @"var " + Regex.Escape(name) + @"\s*=\s*(\d+)\s*;");
        m.Success.Should().BeTrue($"{name} is declared once, as a plain number, at the top of the script");
        Regex.Matches(Script, @"var " + Regex.Escape(name) + @"\s*=").Should().HaveCount(1);
        return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    [Fact]
    public void TheScriptsNoteLimit_IsTheServersNoteLimit()
    {
        ScriptConstant("NOTE_MAX_LENGTH").Should().Be(AnnotationTextNormalizer.CellNoteMaxLength);
    }

    [Fact]
    public void TheScriptsNarrowBreakpoint_IsTheStylesheetsCompactBreakpoint_ToThePixel()
    {
        var css = Regex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css"), @"/\*.*?\*/", "", RegexOptions.Singleline);
        var widths = Regex.Matches(css, @"@media\s*\(max-width:\s*(\d+)px\)").Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().ToList();

        widths.Should().ContainSingle("calendar-annotations.css has ONE max-width breakpoint: the grid's compact layout");
        ScriptConstant("NARROW_MAX").Should().Be(widths[0], "the script switches to the full-screen page at the width where the grid turns compact");
    }
}
