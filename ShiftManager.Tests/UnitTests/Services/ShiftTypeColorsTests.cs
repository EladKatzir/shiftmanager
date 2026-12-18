using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// Plan 11, batch A1 (A.3.1): <see cref="ShiftTypeColors"/>, the one place that says which shift types may carry a colour and what it is.
/// Only a CUSTOM shift type (key <c>CUSTOM_...</c>, any case) is ever painted: HOME, OFFLINE, the built-in keys and the Tech types render
/// exactly as before whatever <c>RowColor</c> they carry (the seed writes one for HOME and Tech). The colour is the strict #RRGGBB,
/// upper-cased, or null.
/// </summary>
public sealed class ShiftTypeColorsTests
{
    [Theory]
    [InlineData("CUSTOM_X", true)]
    [InlineData("custom_x", true)]
    [InlineData("CUSTOMX", false)]
    [InlineData("MORNING", false)]
    [InlineData("HOME", false)]
    [InlineData("OFFLINE", false)]
    [InlineData(ShiftType.TECH_HANAVA, false)]
    [InlineData("", false)]
    public void IsCustom_IsTheCustomKeyPrefix_AnyCase(string key, bool expected)
        => ShiftTypeColors.IsCustom(new ShiftType { Key = key }).Should().Be(expected);

    [Theory]
    [InlineData("CUSTOM_X", "#3b82f6", "#3B82F6")]                      // custom + valid: upper-cased
    [InlineData("CUSTOM_X", null, null)]                                // custom + nothing stored
    [InlineData("CUSTOM_X", "red; outline: 4px dashed #ff0000", null)]  // custom + invalid: never a colour
    [InlineData("MORNING", "#112233", null)]                            // built-in with a RowColor: not painted
    [InlineData("HOME", "#F8E7B1", null)]                               // HOME's seeded yellow stays out of it
    [InlineData("OFFLINE", "#112233", null)]
    [InlineData(ShiftType.TECH_HANAVA, "#4A90D9", null)]                // a Tech seed row carries a RowColor too
    public void CustomColor_IsTheSanitisedUpperCaseColour_OfACustomTypeOnly(string key, string? rowColor, string? expected)
        => ShiftTypeColors.CustomColor(new ShiftType { Key = key, RowColor = rowColor }).Should().Be(expected);

    [Fact]
    public void TextOn_DelegatesToTheReadableTextRule()
    {
        ShiftTypeColors.TextOn("#FFFF00").Should().Be(ColorUtilities.ReadableTextOn("#FFFF00")).And.Be("#000000");
        ShiftTypeColors.TextOn("#3D5A80").Should().Be(ColorUtilities.ReadableTextOn("#3D5A80")).And.Be("#FFFFFF");
        ShiftTypeColors.TextOn(null).Should().BeNull();
        ShiftTypeColors.TextOn("red").Should().BeNull();
    }
}
