using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// P0-01 (DEF-E), render level: <c>_CalendarRow.cshtml</c> must emit <c>--_role-color</c> only for a strict
/// <c>#RRGGBB</c> role, and <c>data-role-color</c> only for a token role or a strict <c>#RRGGBB</c> — whatever
/// string a chip's <c>Role</c> holds. Renders the real partial through the P0-10 <see cref="RazorPartialRenderer"/>.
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

    // Sad paths from the brief: ';', '}', 'url(', quotes, Hebrew.
    public static TheoryData<string> InjectionPayloads() => new()
    {
        "red; outline: 4px dashed " + Marker,
        "x; y " + Marker,
        "} body { display: none } " + Marker,
        "url(https://example.invalid/" + Marker + ".png)",
        "\"quoted\" 'single' " + Marker,
        "\" onmouseover=\"alert(1)\" " + Marker,
        "#112233; outline: 4px dashed " + Marker,        // valid hex followed by a smuggled declaration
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

    [Theory]
    [MemberData(nameof(InjectionPayloads))]
    public async Task ChipWithInjectionRole_RendersNoStyleDeclaration_AndNoRoleColorAttribute(string payload)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithOneChip(payload));

        var tag = ChipOpeningTag(html);
        tag.Should().NotContain("--_role-color");
        (StyleValue(tag) ?? string.Empty).Should().BeEmpty("a non-colour role must produce no inline declaration at all");
        tag.Should().Contain("data-role-color=\"\"", "only a token role or a strict #RRGGBB may be echoed into data-role-color");
        html.Should().NotContain(Marker, "no part of the role string may reach the markup");
        html.Should().NotContain("outline");
        html.Should().Contain("Dana Levi", "the chip itself still renders");
    }

    [Fact]
    public async Task ChipWithTheBriefsInjectionExample_RendersNoStyle()
    {
        // The exact BV-04 shape: an on-duty note "red; outline: 4px dashed …" rendered a dashed outline.
        var html = await _renderer.RenderAsync(CalendarRowPartial,
            RowWithOneChip("red; outline: 4px dashed #ff0000"));

        var tag = ChipOpeningTag(html);
        (StyleValue(tag) ?? string.Empty).Should().BeEmpty();
        html.Should().NotContain("outline");
        html.Should().NotContain("red;");
    }

    [Theory]
    [InlineData("#3b82f6")]
    [InlineData("#A1B2C3")]
    public async Task ChipWithValidHexRole_KeepsItsColour(string hex)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithOneChip(hex));

        var tag = ChipOpeningTag(html);
        StyleValue(tag).Should().Be($"--_role-color: {hex}");
        tag.Should().Contain($"data-role-color=\"{hex}\"",
            "the generic coloured start border keys on a non-empty data-role-color, so a hex chip keeps it");
    }

    [Theory]
    [InlineData("chore")]
    [InlineData("duty")]
    [InlineData("text-entry")]
    [InlineData("overview-note")]
    [InlineData("shift")]
    public async Task ChipWithTokenRole_KeepsItsCssSelectorHook_AndNoStyle(string token)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithOneChip(token, rowId: "user-7"));

        var tag = ChipOpeningTag(html);
        tag.Should().Contain($"data-role-color=\"{token}\"");
        tag.Should().NotContain("--_role-color");
        (StyleValue(tag) ?? string.Empty).Should().BeEmpty();
        if (token == "text-entry")
            tag.Should().Contain("data-entry-type=\"text\"");
        else
            tag.Should().Contain("data-entry-type=\"\"");
    }

    [Fact]
    public async Task ChipWithNullRole_RendersNeitherStyleNorRoleColor()
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithOneChip(null));

        var tag = ChipOpeningTag(html);
        tag.Should().Contain("data-role-color=\"\"");
        tag.Should().NotContain("--_role-color");
        (StyleValue(tag) ?? string.Empty).Should().BeEmpty();
    }
}
