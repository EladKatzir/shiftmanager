using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-37 fix round (M-2): the legacy Table page's inline save script threw away the body of a refused request, so a user who lost
/// the edit right saw only "Failed to update shift metadata" instead of the server's reason (the job-type text of the 403). A source
/// pin of the script's shape (the script is inline in the view, so no Node test reaches it); the behaviour itself is on the Phase B plan.
/// </summary>
public sealed class TableShiftMetadataScriptTests
{
    private static string SaveScript()
    {
        var text = File.ReadAllText(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages", "Calendar", "Table.cshtml"));
        var start = text.IndexOf("async function saveShiftMetadata(", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the save script is on the page");
        var end = text.IndexOf("// Add Shift Row Modal Functions", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);
        return text[start..end];
    }

    [Fact]
    public void TheSaveScript_ReadsTheResponseBodyBeforeItTreatsANonOkStatusAsAFailure()
    {
        var script = SaveScript();

        var read = script.IndexOf("response.json()", StringComparison.Ordinal);
        var check = script.IndexOf("!response.ok", StringComparison.Ordinal);
        read.Should().BeGreaterThan(0);
        check.Should().BeGreaterThan(0);
        read.Should().BeLessThan(check, "the body of a 403 carries the reason and must be read first");
    }

    [Fact]
    public void TheSaveScript_ThrowsTheGenericFailureOnlyWhenTheServerGaveNoReason_AndShowsTheReasonOtherwise()
    {
        var script = SaveScript();

        script.Should().MatchRegex(@"!response\.ok\s*&&\s*!\(\s*result\s*&&\s*result\.error\s*\)",
            "a non-OK answer with an error text is shown, not replaced by the generic text");
        script.Should().Contain("result.error", "the reason reaches the feedback dialog");
    }
}
