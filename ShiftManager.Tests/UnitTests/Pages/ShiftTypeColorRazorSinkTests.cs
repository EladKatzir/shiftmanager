using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11 (A2, A.3.4): the five Month / Week / Day item sites (<c>Month.cshtml</c> twice, <c>Week.cshtml</c> twice, <c>Day.cshtml</c> once) are full pages, which the
/// <see cref="RazorPartialRenderer"/> cannot render, so this checks them by source, one case per site. The element that carries <c>@item.ColorClass</c> must also carry
/// <c>style="@itemTypeStyle"</c> (a null style renders no attribute, so an item of any other type keeps its markup), and <c>itemTypeStyle</c> is declared in the same loop
/// iteration, before the element, only through <c>StoredColorStyle.TypeStyle(item.TypeColor, item.TypeText)</c>, which reaches a declaration only for a strict
/// <c>#RRGGBB</c> pair (the <see cref="StoredColorRazorGuardTests"/> idiom: a stored colour is read only inside a <c>StoredColorStyle</c> call). Each case also fails when its
/// page gains an item element this test does not know, or when <c>itemTypeStyle</c> is assigned from anything else.
/// </summary>
public sealed class ShiftTypeColorRazorSinkTests
{
    private const string Build = "var itemTypeStyle = ShiftManager.ViewComponents.StoredColorStyle.TypeStyle(item.TypeColor, item.TypeText);";

    private static readonly Regex ItemElement = new(@"<div class=""(?:calendar-item|day-item) @item\.ColorClass[^>]*>", RegexOptions.Singleline);

    private static string Source(string page) => CssTestHelpers.ReadRepoFile("Pages", "Calendar", page).Replace("\r\n", "\n", StringComparison.Ordinal);

    [Theory]
    [InlineData("Month.cshtml", 0, 2)]
    [InlineData("Month.cshtml", 1, 2)]
    [InlineData("Week.cshtml", 0, 2)]
    [InlineData("Week.cshtml", 1, 2)]
    [InlineData("Day.cshtml", 0, 1)]
    public void TheItemElement_CarriesTheTypeStyle_BuiltOnlyThroughStoredColorStyle(string page, int site, int sitesOnThePage)
    {
        var source = Source(page);
        var matches = ItemElement.Matches(source);
        matches.Count.Should().Be(sitesOnThePage, "{0} has {1} item elements; a new one must be added to this test", page, sitesOnThePage);

        var element = matches[site];
        element.Value.Should().Contain("style=\"@itemTypeStyle\"", "the element that carries item.ColorClass also carries the type style");

        var before = source[..element.Index];
        var declaration = before.LastIndexOf(Build, StringComparison.Ordinal);
        declaration.Should().BeGreaterThan(-1, "itemTypeStyle is declared before the element, through StoredColorStyle.TypeStyle only");
        before[declaration..].Should().NotContain("foreach", "the declaration belongs to the element's own loop iteration");

        foreach (Match assignment in Regex.Matches(source, @"itemTypeStyle\s*=[^=]"))
        {
            var lineStart = source.LastIndexOf('\n', assignment.Index) + 1;
            source[lineStart..].Split('\n')[0].Trim().Should().Be(Build, "itemTypeStyle has exactly one source");
        }
    }
}
