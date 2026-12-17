using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Source scans of <c>Pages/Admin/Users.cshtml</c> for the on-call pool column (plan 5.5, 6.4): the header and the cell sit right after
/// "Participates in chores", the dialog offers one tick box per known duty type with the officer-only ones marked, the script reports
/// errors in the shared FeedbackModal, and the expander row spans exactly as many columns as the header has cells (15).
/// </summary>
public sealed class UsersOnCallPoolMarkupTests
{
    private static readonly string Page = CssTestHelpers.ReadRepoFile("Pages", "Admin", "Users.cshtml");

    [Fact]
    public void TheColumn_HasAHeaderAndACellWithTheEditButton_RightAfterParticipatesInChores()
    {
        var doesChoresHeader = Page.IndexOf("<th>@Localizer[\"Users_DoesChores\"]</th>", StringComparison.Ordinal);
        var poolHeader = Page.IndexOf("<th>@Localizer[\"Users_OnCallPool\"]</th>", StringComparison.Ordinal);
        var roleHeader = Page.IndexOf("<th>@Localizer[\"Role\"]</th>", StringComparison.Ordinal);
        doesChoresHeader.Should().BeGreaterThan(0);
        poolHeader.Should().BeGreaterThan(doesChoresHeader, "the new header follows the chores header");
        poolHeader.Should().BeLessThan(roleHeader, "and precedes the role header");

        var cell = Regex.Match(Page, "<td class=\"oncall-pool-cell\".*?</td>", RegexOptions.Singleline);
        cell.Success.Should().BeTrue("a cell per user row");
        cell.Value.Should().Contain("js-edit-oncall-pool")
            .And.Contain("data-user-id=\"@u.Id\"")
            .And.Contain("data-user-name=\"@u.DisplayName\"")
            .And.Contain("data-selected=")
            .And.Contain("data-officer=\"@(u.IsOfficer ? \"1\" : \"0\")\"")
            .And.Contain("Users_OnCallPool_None", "a person in no pool reads 'none'");
        Page.IndexOf("<td class=\"oncall-pool-cell\"", StringComparison.Ordinal)
            .Should().BeGreaterThan(Page.IndexOf("<td class=\"does-chores-cell\"", StringComparison.Ordinal));
    }

    [Fact]
    public void TheDialog_OffersATickBoxPerKnownType_MarksTheOfficerOnlyOnes_AndTheScriptReportsErrorsInTheFeedbackModal()
    {
        var dialog = Regex.Match(Page, "<dialog id=\"onCallPoolDialog\".*?</dialog>", RegexOptions.Singleline);
        dialog.Success.Should().BeTrue();
        dialog.Value.Should().Contain("Model.KnownDutyTypes", "one tick box per known duty type")
            .And.Contain("type=\"checkbox\"")
            .And.Contain("data-officer-only")
            .And.Contain("Users_OnCallPool_OfficerOnly", "the officer-only types say so in words")
            .And.Contain("Users_OnCallPool_Hint")
            .And.Contain("Users_OnCallPool_Title");

        Page.Should().Contain("?handler=UserOnCallPool");
        Page.Should().Contain("JSON.stringify({ userId:", "the request is the JSON body of the handler");
        var script = Page[Page.IndexOf("js-edit-oncall-pool')", StringComparison.Ordinal)..];
        script.Should().Contain("window.FeedbackModal.show('error'", "a failure is shown in the shared modal, never in a native alert");
        script.Should().Contain("Toast", "success is a toast");
        script.Should().NotContain("alert(");
        script.Should().Contain("dataset.officer", "the officer flag decides which officer-only boxes are disabled");
    }

    /// <summary>Final fix wave (M4): every row's Edit button says WHOSE pool it opens (a screen reader reads a column of identical "Edit" buttons otherwise).</summary>
    [Fact]
    public void TheEditButtonOfARow_IsNamedAfterThePerson()
    {
        var button = Regex.Match(Page, "<button[^>]*js-edit-oncall-pool[^>]*>", RegexOptions.Singleline);

        button.Success.Should().BeTrue();
        button.Value.Should().Contain("aria-label=\"@Localizer[\"Users_OnCallPool_EditFor\", u.DisplayName]\"");
    }

    /// <summary>
    /// Final fix wave (M4): the pool dialog is a native &lt;dialog&gt; opened with showModal(), which lives in the browser's top layer ABOVE every z-index. A failed
    /// save showed its FeedbackModal (a div at z-index 1052) UNDER the open dialog: the error was invisible and the Save button looked stuck. The dialog is closed
    /// first, in the failed-answer branch and in the network-error branch.
    /// </summary>
    [Fact]
    public void AFailedSave_ClosesTheNativeDialog_BeforeTheErrorModalIsShown()
    {
        var script = Page[Page.IndexOf("js-edit-oncall-pool')", StringComparison.Ordinal)..];
        var shows = Regex.Matches(script, "window\\.FeedbackModal\\.show\\('error'");

        shows.Count.Should().Be(2, "the failed answer and the network error");
        foreach (Match show in shows)
        {
            var before = script.Substring(Math.Max(0, show.Index - 40), Math.Min(40, show.Index));
            before.Should().Contain("dlg.close();", "the dialog goes first, or the error modal opens under it");
        }
    }

    /// <summary>
    /// Final fix wave (M4): a person's name goes into a sentence through <c>String.replace</c>; a string replacement reads <c>$&amp;</c>, <c>$'</c> and <c>$1</c> as
    /// patterns, so a name that contains one would be mangled. A function replacer returns the name as it is.
    /// </summary>
    [Fact]
    public void TheNameIsPutIntoTheSentences_WithAFunctionReplacer_NeverAsAReplacementString()
    {
        var script = Page[Page.IndexOf("js-edit-oncall-pool')", StringComparison.Ordinal)..];

        script.Should().NotContain("titleFormat.replace('{0}', btn.dataset.userName", "the title");
        script.Should().NotContain("savedFormat.replace('{0}', userName)", "the saved toast");
        Regex.Matches(script, "(?:titleFormat|savedFormat)\\.replace\\('\\{0\\}', function \\(\\) \\{ return ").Count.Should().Be(2);
    }

    [Fact]
    public void TheNumberOfHeaderCells_EqualsTheExpanderRowColSpan_Fifteen()
    {
        var head = Regex.Match(Page, "<thead>(?:(?!</thead>).)*Users_DoesChores(?:(?!</thead>).)*</thead>", RegexOptions.Singleline);
        head.Success.Should().BeTrue("the users table header");
        var headerCells = Regex.Matches(head.Value, "<th[\\s>]").Count;
        var colSpan = int.Parse(Regex.Match(Page, "var colSpan = (\\d+);").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

        headerCells.Should().Be(15);
        colSpan.Should().Be(headerCells, "the membership expander must span the whole row");
    }
}
