using FluentAssertions;
using ShiftManager.Models;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Models;

/// <summary>PT-12a: the label a molecule / area / job type shows is DisplayName when it is not blank, else Name, never null.</summary>
public class OrgNamesTests
{
    [Theory]
    [InlineData("Oren", "אורן", "אורן")]
    [InlineData("Oren", "", "Oren")]
    [InlineData("Oren", "   ", "Oren")]
    [InlineData("Oren", null, "Oren")]
    [InlineData(null, "אורן", "אורן")]
    [InlineData(null, null, "")]
    [InlineData("", "", "")]
    public void Display_PrefersANonBlankDisplayName_ElseTheName_ElseEmpty(string? name, string? displayName, string expected)
        => OrgNames.Display(name, displayName).Should().Be(expected);

    /// <summary>
    /// Fix round 1 (M-5): a desk's label is the culture-aware resolver's answer, but a blank one (a DisplayName of "" is not null, so the
    /// resolver answers "") falls back to the desk's own Name.
    /// </summary>
    [Theory]
    [InlineData("he-IL", "Camps", "Camps desk", "מחנות", "מחנות")]
    [InlineData("he-IL", "Camps", "Camps desk", "", "Camps desk")]
    [InlineData("en-US", "Camps", "Camps desk", "מחנות", "Camps desk")]
    [InlineData("en-US", "Camps", "", "מחנות", "Camps")]
    [InlineData("en-US", "Camps", "   ", null, "Camps")]
    [InlineData("he-IL", "Camps", "", null, "Camps")]
    [InlineData("en-US", "Camps", null, null, "Camps")]
    [InlineData("en-US", null, "", null, "")]
    public void Desk_FollowsTheResolver_ButNeverAnEmptyLabelWhenTheNameExists(string culture, string? name, string? displayName, string? nameHe, string expected)
    {
        using var _ = new ShiftManager.Helpers.CultureScope(culture);

        OrgNames.Desk(name, displayName, nameHe).Should().Be(expected);
    }
}
