using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Final fix wave (client review of the whole branch), I3 and M1. A FeedbackModal (the override-warning confirm of "Make it real", the "shift full"
/// confirm, every API error dialog) opened UNDER the Justice drawer: the drawer is z-index 1100, the dialog 1052 (its backdrop 1051). At 640 px and below
/// the drawer is full width, so the dialog was fully hidden and the action looked stuck. The least invasive fix keeps every other layer where it is:
/// while a FeedbackModal locks the page, the shared component marks the root (<c>feedback-modal-open</c>) and the drawer steps below the dialog's backdrop.
/// The toast layer (1080) stays above the dialogs, which is why the dialogs were not simply raised above the drawer.
/// </summary>
public class JusticeDrawerStackingTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex CalcRegex = new(@"calc\(\s*var\(--z-modal,\s*(?<base>\d+)\)\s*(?<op>[+-])\s*(?<n>\d+)\s*\)");

    private static int Eval(string calc)
    {
        var m = CalcRegex.Match(calc);
        m.Success.Should().BeTrue($"'{calc}' is calc(var(--z-modal, N) +/- k)");
        var value = int.Parse(m.Groups["base"].Value, System.Globalization.CultureInfo.InvariantCulture) + (m.Groups["op"].Value == "+" ? 1 : -1) * int.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture);
        return value;
    }

    private static string FeedbackModalJs() => CssTestHelpers.ReadRepoFile("wwwroot", "js", "feedback-modal.js");

    [Fact]
    public void TheDrawer_StepsBelowTheFeedbackModalsBackdrop_WhileOneIsOpen()
    {
        var css = CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "justice-panel.css"), "");
        var rule = Regex.Match(css, @"html\.feedback-modal-open\s+\.justice-drawer\s*\{(?<body>[^{}]*)\}");
        rule.Success.Should().BeTrue("the drawer needs a rule for the time a feedback dialog is open");
        var z = Regex.Match(rule.Groups["body"].Value, @"z-index\s*:\s*(?<v>[^;]+)");
        z.Success.Should().BeTrue();

        var backdrop = Regex.Match(FeedbackModalJs(), @"Z_BACKDROP\s*=\s*'(?<v>[^']+)'");
        backdrop.Success.Should().BeTrue("feedback-modal.js states its backdrop layer");

        Eval(z.Groups["v"].Value.Trim()).Should().BeLessThan(Eval(backdrop.Groups["v"].Value), "the backdrop must dim the drawer and catch its clicks");
    }

    [Fact]
    public void TheFeedbackModal_MarksTheRoot_ForExactlyAsLongAsItLocksThePageScroll()
    {
        var js = FeedbackModalJs();
        var lockFn = Regex.Match(js, @"function lockPageScroll\(owner\)\s*\{(?<body>.*?)\n  \}", RegexOptions.Singleline);
        var unlockFn = Regex.Match(js, @"function unlockPageScroll\(owner\)\s*\{(?<body>.*?)\n  \}", RegexOptions.Singleline);
        lockFn.Success.Should().BeTrue();
        unlockFn.Success.Should().BeTrue();

        lockFn.Groups["body"].Value.Should().Contain("classList.add('feedback-modal-open')", "the first dialog to open marks the root");
        unlockFn.Groups["body"].Value.Should().Contain("classList.remove('feedback-modal-open')", "the last dialog to close clears it");
        Regex.Match(unlockFn.Groups["body"].Value, @"scrollLockOwners\.length === 0[^;]*;?[^}]*feedback-modal-open", RegexOptions.Singleline).Success
            .Should().BeTrue("the mark is cleared only when no owner is left (a dialog opened over a dialog keeps it)");
    }

    [Fact]
    public void TheToastLayer_StaysAboveEveryFeedbackDialog_SoToastsAreStillSeen()
    {
        var tokens = CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");
        var toast = int.Parse(Regex.Match(tokens, @"--z-toast:\s*(\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var dialog = Eval(Regex.Match(FeedbackModalJs(), @"Z_DIALOG\s*=\s*'(?<v>[^']+)'").Groups["v"].Value);

        toast.Should().BeGreaterThan(dialog);
    }

    [Fact]
    public void TheDeadSelectorsOfTheJusticeStylesheets_AreGone_AndTheEmptyStateCheckHasItsSuccessColour()
    {
        var tabs = CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "justice-tabs.css"), "");
        var panel = CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "justice-panel.css"), "");

        tabs.Should().NotContain(".fair-crow__name", "no element carries that class");
        tabs.Should().NotContain(".fair-expand:hover .fair-name__text", "the name text is never inside the expand button");
        panel.Should().NotContain(".justice-focus-list__empty .icon", "the empty state's check mark is a plain div, not an .icon");

        var rule = Regex.Match(panel, @"\.justice-focus-list__empty\s*>\s*\[aria-hidden=""true""\]\s*\{(?<body>[^{}]*)\}");
        rule.Success.Should().BeTrue("the success colour goes to the element that is really there (the aria-hidden check mark)");
        rule.Groups["body"].Value.Should().Contain("color: var(--success)");
    }
}
