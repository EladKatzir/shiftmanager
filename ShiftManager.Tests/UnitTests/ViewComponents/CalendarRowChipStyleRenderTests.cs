using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// P0-01 (DEF-E), render level: <c>_CalendarRow.cshtml</c> must emit <c>--_role-color</c> only for a strict
/// <c>#RRGGBB</c> role or one of the five CSS role tokens, and <c>data-role-color</c> only for a token role or a
/// strict <c>#RRGGBB</c> — whatever string a chip's <c>Role</c> holds. Renders the real partial through the P0-10
/// <see cref="RazorPartialRenderer"/>.
///
/// For legitimate roles (tokens, hex, null) the chip's opening tag is pinned to the exact markup the partial produced
/// before P0-01, so the DOM — and with it every computed style, including the start border that the generic
/// <c>[data-role-color]</c> rule draws from <c>--_role-color</c> — cannot drift. The expected string was captured by
/// rendering the pre-change partial (<c>0dc67b8</c>) next to the current one and comparing the whole markup.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarRowChipStyleRenderTests
{
    private const string CalendarRowPartial = "~/Pages/Shared/Components/ExcelCalendarTable/_CalendarRow.cshtml";
    private static readonly DateOnly Today = new(2026, 10, 14);

    /// <summary>Marker inside every injection payload: it must appear nowhere in the rendered markup.</summary>
    private const string Marker = "zz-injected-zz";

    private readonly RazorPartialRenderer _renderer;

    public CalendarRowChipStyleRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    // Sad paths from the brief: ';', '}', 'url(', quotes, Hebrew; plus the exact BV-04 note shape.
    public static TheoryData<string> InjectionPayloads() => new()
    {
        "red; outline: 4px dashed #ff0000",                // BV-04, verbatim
        "red; outline: 4px dashed " + Marker,
        "x; y " + Marker,
        "} body { display: none } " + Marker,
        "url(https://example.invalid/" + Marker + ".png)",
        "\"quoted\" 'single' " + Marker,
        "\" onmouseover=\"alert(1)\" " + Marker,
        "#112233; outline: 4px dashed " + Marker,        // valid hex followed by a smuggled declaration
        "chore; outline: 4px dashed " + Marker,            // a token followed by a smuggled declaration
        "הערה: מחליף את דני; חשוב " + Marker,
        "#12345" + Marker,
    };

    private static ExcelCalendarRowViewModel RowWithOneChip(string? role, string rowId = "dutytype-3") => new()
    {
        Row = new ExcelCalendarRow
        {
            Id = rowId,
            Label = "Hakam",
            Cells =
            {
                [Today] = new ExcelCalendarCell
                {
                    Assignments =
                    {
                        new ExcelCalendarAssignment { Id = 41, Name = "Dana Levi", UserId = 7, Role = role },
                    },
                },
            },
        },
        Days = new List<DateOnly> { Today },
        Today = Today,
    };

    /// <summary>The opening <c>&lt;div&gt;</c> tag of the (single) chip in the rendered markup.</summary>
    private static string ChipOpeningTag(string html)
    {
        var m = Regex.Match(html, "<div class=\"excel-calendar__assignment[ \"][^>]*>");
        m.Success.Should().BeTrue("the row has one chip, so exactly one chip opening tag is rendered");
        return m.Value;
    }

    /// <summary>The value of the tag's <c>style</c> attribute, or null when the attribute is absent.</summary>
    private static string? StyleValue(string tag)
    {
        var m = Regex.Match(tag, "\\sstyle=\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>The tag with every whitespace run collapsed to one space, so a pin does not depend on the .cshtml's indentation or line endings.</summary>
    private static string Normalized(string tag) => Regex.Replace(tag, "\\s+", " ");

    /// <summary>
    /// The chip opening tag exactly as the partial rendered it before P0-01, for a chip with Id 41, UserId 7, no
    /// shift type / trainee / home / draft state. Only the three role-dependent attributes vary.
    /// </summary>
    private static string PreChangeOpeningTag(string dataRoleColor, string dataEntryType, string style) =>
        "<div class=\"excel-calendar__assignment\""
        + " data-assignment-id=\"41\" data-user-id=\"7\" data-shift-type-id=\"\" data-draft-chore-key=\"\""
        + " data-trainee-id=\"\" data-trainee-name=\"\""
        + $" data-role-color=\"{dataRoleColor}\" data-entry-type=\"{dataEntryType}\""
        + " data-removable=\"\" data-is-home=\"0\" data-source-request-id=\"\" data-source-request-type=\"\""
        + $" style=\"{style}\">";

    [Theory]
    [MemberData(nameof(InjectionPayloads))]
    public async Task ChipWithInjectionRole_RendersNoStyleDeclaration_AndNoRoleColorAttribute(string payload)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithOneChip(payload));

        var tag = ChipOpeningTag(html);
        tag.Should().NotContain("--_role-color");
        tag.Should().NotContain("outline", "no declaration of the payload may reach the chip");
        (StyleValue(tag) ?? string.Empty).Should().BeEmpty("a non-colour, non-token role must produce no inline declaration at all");
        tag.Should().Contain("data-role-color=\"\"", "only a token role or a strict #RRGGBB may be echoed into data-role-color");
        html.Should().NotContain(Marker, "no part of the role string may reach the markup");
        html.Should().Contain("Dana Levi", "the chip itself still renders");
    }

    [Theory]
    [InlineData("#3b82f6")]
    [InlineData("#A1B2C3")]
    public async Task ChipWithValidHexRole_KeepsItsColour_AndItsPreChangeOpeningTag(string hex)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithOneChip(hex));

        var tag = ChipOpeningTag(html);
        StyleValue(tag).Should().Be($"--_role-color: {hex}");
        tag.Should().Contain($"data-role-color=\"{hex}\"",
            "the generic coloured start border keys on a non-empty data-role-color, so a hex chip keeps it");
        Normalized(tag).Should().Be(PreChangeOpeningTag(hex, "", $"--_role-color: {hex}"));
    }

    // Tokens keep `--_role-color: <token>` on purpose (see ExcelCalendarChipStyle.SafeRoleColorStyle): the generic
    // [data-role-color] rule outranks the token rules, and only an invalid-at-computed-value-time variable keeps its
    // start border at none. The pinned tag is byte-for-byte what the partial rendered before P0-01.
    [Theory]
    [InlineData("chore", "")]
    [InlineData("duty", "")]
    [InlineData("text-entry", "text")]
    [InlineData("overview-note", "")]
    [InlineData("shift", "")]
    public async Task ChipWithTokenRole_RendersTheExactPreChangeOpeningTag(string token, string expectedEntryType)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithOneChip(token, rowId: "user-7"));

        var tag = ChipOpeningTag(html);
        StyleValue(tag).Should().Be($"--_role-color: {token}");
        Normalized(tag).Should().Be(PreChangeOpeningTag(token, expectedEntryType, $"--_role-color: {token}"));
    }

    [Fact]
    public async Task ChipWithNullRole_RendersTheExactPreChangeOpeningTag_WithAnEmptyStyle()
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithOneChip(null));

        var tag = ChipOpeningTag(html);
        tag.Should().NotContain("--_role-color");
        // Unchanged from before P0-01: a colourless chip renders style="" (not an absent attribute).
        Normalized(tag).Should().Be(PreChangeOpeningTag("", "", ""));
    }
}
