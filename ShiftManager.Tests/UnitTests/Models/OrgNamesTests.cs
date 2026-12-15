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
}
