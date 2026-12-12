using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-02 fix round 1, review I-5. The expand popover is closed by a scroll of the page or the grid — but it also scrolls
/// itself (<c>max-block-size</c> + <c>overflow-y: auto</c>: a 1000-character text plus notes overflows 480 px). A capture
/// listener on <c>window</c> receives the <c>scroll</c> event of the popover's OWN scroller, so the first wheel or touch
/// scroll inside it closed it and long text could not be read. The handler must ignore a scroll whose target is inside the
/// popover.
/// <para>There is no JS test runner in the repository (and no download is allowed): these are source guards, the script is
/// checked for syntax with <c>node --check</c>, and the behaviour is a phase-B browser check (a popover with a 2000-character
/// note scrolls to its end and stays open).</para>
/// </summary>
public class ExpandPopoverScrollGuardTests
{
    private static string Js => CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-annotation-expand.js");

    private static string StripComments(string js) => Regex.Replace(js, @"/\*.*?\*/|//[^\r\n]*", "", RegexOptions.Singleline);

    [Fact]
    public void TheScrollListener_IsADedicatedHandler_NotTheBareClose()
    {
        var js = StripComments(Js);

        js.Should().NotContain("addEventListener('scroll', close", "close() would also fire for the popover's own scroller");
        js.Should().NotContain("removeEventListener('scroll', close");
        js.Should().Contain("window.addEventListener('scroll', onScroll, true)");
        js.Should().Contain("window.removeEventListener('scroll', onScroll, true)", "the same function reference is removed on close");
    }

    [Fact]
    public void TheScrollHandler_IgnoresAScrollInsideThePopover_AndClosesOnAnyOther()
    {
        var js = StripComments(Js);

        var handler = Regex.Match(js, @"function onScroll\(\s*event\s*\)\s*\{(?<body>.*?)\n    \}", RegexOptions.Singleline);
        handler.Success.Should().BeTrue("a named onScroll(event) handler");
        var body = handler.Groups["body"].Value;
        body.Should().Contain("popover.contains(event.target)", "a scroll whose target is inside the popover must not close it");
        body.Should().Contain("return");
        body.Should().Contain("close()", "any other scroll still closes the popover");
        body.IndexOf("popover.contains", StringComparison.Ordinal).Should().BeLessThan(body.IndexOf("close()", StringComparison.Ordinal),
            "the containment test comes first");
    }

    [Fact]
    public void TheOtherCloseTriggers_AreUnchanged()
    {
        var js = StripComments(Js);

        js.Should().Contain("window.addEventListener('resize', close)");
        js.Should().Contain("document.addEventListener('calendar:grid-refreshed', close)");
        js.Should().Contain("document.addEventListener('mousedown', onOutsidePointer, true)");
        js.Should().Contain("document.addEventListener('keydown', onKeyDown, true)");
    }
}
