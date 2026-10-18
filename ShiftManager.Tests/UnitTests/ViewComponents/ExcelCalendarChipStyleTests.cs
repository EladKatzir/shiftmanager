using FluentAssertions;
using ShiftManager.ViewComponents;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// P0-01 (DEF-E): a calendar chip's <c>Role</c> is a free-form string — a token (<c>chore</c>, <c>duty</c>, ...),
/// a strict <c>#RRGGBB</c> colour, or, before the fix, an on-duty note typed by a user. Only a strict
/// <c>#RRGGBB</c> may ever reach an inline <c>style=""</c> attribute; anything else must produce no declaration at all.
/// </summary>
public sealed class ExcelCalendarChipStyleTests
{
    // ---- SafeRoleColorStyle ------------------------------------------------------------------------------

    [Theory]
    [InlineData("#3b82f6", "--_role-color: #3b82f6")]
    [InlineData("#A1B2C3", "--_role-color: #A1B2C3")]
    [InlineData("#000000", "--_role-color: #000000")]
    [InlineData("  #ffcc00  ", "--_role-color: #ffcc00")]   // ColorUtilities trims; the declaration carries the trimmed value
    public void SafeRoleColorStyle_StrictHex_ReturnsTheDeclaration(string role, string expected)
    {
        ExcelCalendarChipStyle.SafeRoleColorStyle(role).Should().Be(expected);
    }

    [Theory]
    // Injection payloads: a note that smuggles extra declarations, closes the rule, calls url(), or breaks quoting.
    [InlineData("red; outline: 4px dashed #ff0000")]
    [InlineData("x; y")]
    [InlineData("}")]
    [InlineData("red}body{display:none")]
    [InlineData("url(https://example.invalid/x.png)")]
    [InlineData("expression(alert(1))")]
    [InlineData("\"quoted\"")]
    [InlineData("'quoted'")]
    [InlineData("#112233; outline: 4px dashed red")]       // a valid hex followed by a smuggled declaration
    [InlineData("#112233}")]
    [InlineData("#112233\" onmouseover=\"x")]
    [InlineData("#112233;")]
    [InlineData("הערה: מחליף את דני; חשוב")]               // Hebrew note
    // Not strict #RRGGBB.
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("#fff")]                                     // 3-digit shorthand is not accepted by the strict helper
    [InlineData("#12345g")]
    [InlineData("112233")]
    [InlineData("red")]
    [InlineData("rgb(1,2,3)")]
    [InlineData("var(--accent)")]
    // The token roles are not colours: they must yield no style (their CSS comes from attribute selectors).
    [InlineData("chore")]
    [InlineData("duty")]
    [InlineData("text-entry")]
    [InlineData("overview-note")]
    [InlineData("shift")]
    public void SafeRoleColorStyle_AnythingButStrictHex_ReturnsNull(string role)
    {
        ExcelCalendarChipStyle.SafeRoleColorStyle(role).Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void SafeRoleColorStyle_NullOrBlank_ReturnsNull(string? role)
    {
        ExcelCalendarChipStyle.SafeRoleColorStyle(role).Should().BeNull();
    }

    // ---- SafeRoleColorAttribute --------------------------------------------------------------------------
    // The chip's data-role-color attribute is what the CSS attribute selectors key on: the five token roles
    // select their own look, and any non-empty value selects the generic coloured start border (whose colour is
    // --_role-color). It may therefore carry a token or a strict hex colour, and nothing else.

    [Theory]
    [InlineData("chore")]
    [InlineData("duty")]
    [InlineData("text-entry")]
    [InlineData("overview-note")]
    [InlineData("shift")]
    public void SafeRoleColorAttribute_TokenRole_IsKept(string token)
    {
        ExcelCalendarChipStyle.SafeRoleColorAttribute(token).Should().Be(token);
    }

    [Theory]
    [InlineData("#3b82f6", "#3b82f6")]
    [InlineData("  #A1B2C3 ", "#A1B2C3")]
    public void SafeRoleColorAttribute_StrictHex_IsKept(string role, string expected)
    {
        ExcelCalendarChipStyle.SafeRoleColorAttribute(role).Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("red; outline: 4px dashed #ff0000")]
    [InlineData("x; y")]
    [InlineData("}")]
    [InlineData("url(https://example.invalid/x.png)")]
    [InlineData("\"quoted\"")]
    [InlineData("הערה: מחליף את דני")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("red")]
    [InlineData("Chore")]                                    // tokens are matched exactly (the CSS selectors are case-sensitive)
    public void SafeRoleColorAttribute_NotATokenAndNotStrictHex_IsEmpty(string? role)
    {
        ExcelCalendarChipStyle.SafeRoleColorAttribute(role).Should().BeEmpty();
    }
}
