using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// LEG-04 fix round 1 (M-4): the "Notify relevant people" confirmation lists one person per line. The shared feedback
/// dialog prints its message as one paragraph (components.css is not this task's to change), so the list's line breaks
/// are kept by a rule of calendar-annotations.css that applies only while this dialog is open: the script puts a class
/// on the body before it opens the dialog and takes it off when the dialog is answered.
/// </summary>
public class AnnotationNotifyDialogStylesTests
{
    private const string OpenClass = "cal-notify-dialog-open";

    private static string Css => Regex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css"),
        @"/\*.*?\*/", "", RegexOptions.Singleline);

    private static string Js => CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-annotation-notify.js");

    [Fact]
    public void TheListKeepsItsLineBreaks_OnlyWhileTheNotifyDialogIsOpen()
    {
        var rule = Regex.Match(Css, @"body\." + OpenClass + @"\s+\.feedback-message\s*\{(?<body>[^{}]*)\}");

        rule.Success.Should().BeTrue("calendar-annotations.css scopes the rule to the body class of this dialog");
        rule.Groups["body"].Value.Should().MatchRegex(@"white-space\s*:\s*pre-line\s*;");
        Regex.Matches(Css, @"\.feedback-message").Should().HaveCount(1, "no unscoped rule for the shared dialog");
    }

    [Fact]
    public void TheScript_SetsTheClassForTheDialog_AndAlwaysTakesItOffAgain()
    {
        Js.Should().Contain("classList.add('" + OpenClass + "')");
        Js.Should().Contain("classList.remove('" + OpenClass + "')");
        Regex.IsMatch(Js, @"finally\s*\(\s*function\s*\(\)\s*\{[^}]*classList\.remove\('" + OpenClass + @"'\)")
            .Should().BeTrue("the class is removed whether the dialog is confirmed, cancelled or fails");
    }

    [Fact]
    public void CssBraces_AreBalanced()
    {
        Css.Count(c => c == '{').Should().Be(Css.Count(c => c == '}'));
    }
}
