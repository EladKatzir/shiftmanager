using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-02-FX F6. A second click on the control that opened the expand popover closes it. The behaviour is covered by the Node
/// test <c>tests/js/annotation-expand-toggle.test.js</c> (the real module in a fake DOM); these source guards keep the cause out of
/// the code for a run that has no Node: the capture-phase "outside press" handler must not count the opener as outside,
/// otherwise its mousedown closes the popover and the click that follows opens it again.
/// </summary>
public class ExpandPopoverToggleGuardTests
{
    private static string Js => Regex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-annotation-expand.js"), @"/\*.*?\*/|//[^\r\n]*", "", RegexOptions.Singleline);

    [Fact]
    public void TheOutsidePressHandler_AsksTheSharedHelper_AndTheHelperExcludesTheOpener()
    {
        var js = Js;

        var handler = Regex.Match(js, @"function onOutsidePointer\(\s*event\s*\)\s*\{(?<body>.*?)\n    \}", RegexOptions.Singleline);
        handler.Success.Should().BeTrue("a named onOutsidePointer(event) handler");
        handler.Groups["body"].Value.Should().Contain("isOutsidePress(popover, openerEl, event.target)").And.Contain("close()");

        var helper = Regex.Match(js, @"function isOutsidePress\(\s*pop\s*,\s*opener\s*,\s*target\s*\)\s*\{(?<body>.*?)\n    \}", RegexOptions.Singleline);
        helper.Success.Should().BeTrue("a named, exported isOutsidePress(pop, opener, target)");
        helper.Groups["body"].Value.Should().Contain("opener.contains(target)", "the opener's own press is the toggle, not an outside press");
        helper.Groups["body"].Value.Should().Contain("pop.contains(target)");
    }

    [Fact]
    public void TheToggleBranchOfOpen_StillExists_AndTheOutsideListenersAreUnchanged()
    {
        var js = Js;

        js.Should().Contain("if (popover && openerEl === trigger) { close(); return; }");
        js.Should().Contain("document.addEventListener('mousedown', onOutsidePointer, true)");
        js.Should().Contain("document.addEventListener('touchstart', onOutsidePointer, true)");
        js.Should().Contain("module.exports = { isOutsidePress: isOutsidePress }", "the helper is handed to Node's test runner, as calendar-assignment-details.js does");
    }
}
