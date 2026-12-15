using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// PT-32 follow-up, F-B: the corner cell of the grid ("People ▾" / "Shifts ▾") has a pointer cursor and a ▾ caret on every calendar
/// (calendar.css: <c>.excel-calendar__corner[data-mode] { cursor: pointer }</c> and the caret in the Default.cshtml markup), although Overview
/// and Team have no filter dialog to open. calendar-lazy-rows.js marks the corner of a page without a filter <c>data-filter-none="1"</c>
/// (tests/js/corner-no-filter-affordance.test.js); the rule that turns the mark into the plain look lives in site.css, because
/// calendar.css and components.css may not be edited here. It has to out-rank calendar.css's (0,2,0): a class, two attributes (0,3,0).
///
/// CSS text pinned here (no browser); the computed cursor and the hidden caret are the Phase B plan of the report.
/// </summary>
public class CornerNoFilterAffordanceCssTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Strip(string css) => CommentRegex.Replace(css, "");

    private static string SiteCss => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "site.css"));

    private static string CalendarCss => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar.css"));

    private static string Normalise(string selector) => Regex.Replace(selector.Trim(), @"\s+", " ");

    private static List<string> BodiesOf(string css, string selector)
    {
        var found = new List<string>();
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            if (m.Groups["sel"].Value.Split(',').Select(Normalise).Contains(selector))
                found.Add(m.Groups["body"].Value);
        }
        return found;
    }

    private static string? Declaration(string body, string property)
    {
        var m = Regex.Match(body, @"(?<![\w-])" + Regex.Escape(property) + @"\s*:\s*(?<v>[^;]+);");
        return m.Success ? Regex.Replace(m.Groups["v"].Value.Trim(), @"\s+", " ") : null;
    }

    [Fact]
    public void SiteCss_ACornerMarkedNoFilter_HasThePlainCursor()
    {
        var bodies = BodiesOf(SiteCss, ".excel-calendar__corner[data-mode][data-filter-none]");

        bodies.Should().NotBeEmpty("site.css must say what a corner without a filter looks like");
        Declaration(bodies[^1], "cursor").Should().Be("default", "the pointer is calendar.css's rule for a corner that opens the filter");
    }

    [Fact]
    public void SiteCss_ACornerMarkedNoFilter_HidesTheCaret()
    {
        var bodies = BodiesOf(SiteCss, ".excel-calendar__corner[data-filter-none] .excel-calendar__mode-chevron");

        bodies.Should().NotBeEmpty("the ▾ promises a dropdown: it is not drawn where there is none");
        Declaration(bodies[^1], "display").Should().Be("none");
    }

    /// <summary>Classes + attributes + pseudo-classes of a selector: the (0,x,0) part of its specificity (there is no id and no type here).</summary>
    private static int ClassLevel(string selector) =>
        Regex.Matches(selector, @"\[[^\]]*\]").Count + Regex.Matches(Regex.Replace(selector, @"\[[^\]]*\]", ""), @"\.[\w-]+").Count;

    [Fact]
    public void TheNoFilterCursorRule_OutranksCalendarCss_WhateverTheFileOrder()
    {
        const string calendarSelector = ".excel-calendar__corner[data-mode]";
        BodiesOf(CalendarCss, calendarSelector).Should().NotBeEmpty("the rule it has to beat is still there");
        Declaration(BodiesOf(CalendarCss, calendarSelector)[0], "cursor").Should().Be("pointer");

        var siteSelectors = Regex.Matches(SiteCss, @"(?<sel>[^{};,]*\[data-filter-none\][^{};,]*?)\s*[,{]")
            .Select(m => Normalise(m.Groups["sel"].Value)).Where(s => !s.Contains("mode-chevron")).ToList();
        siteSelectors.Should().NotBeEmpty();
        siteSelectors.Should().OnlyContain(s => ClassLevel(s) > ClassLevel(calendarSelector),
            "more classes/attributes than calendar.css's (0,2,0) rule, so the plain cursor wins whatever the order of the files");
    }

    [Fact]
    public void TheCornerMarkup_IsNotChangedByThisFix_TheCaretIsStillInTheServerMarkup()
    {
        // The fix is client-side (calendar-lazy-rows.js + site.css): Default.cshtml still writes the caret on every grid, so every
        // switch-off byte pin of the grid is what it was.
        var grid = CssTestHelpers.ReadRepoFile("Pages", "Shared", "Components", "ExcelCalendarTable", "Default.cshtml");
        grid.Should().Contain("<span class=\"excel-calendar__mode-chevron\">▾</span>");
        grid.Should().NotContain("data-filter-none");
    }
}
