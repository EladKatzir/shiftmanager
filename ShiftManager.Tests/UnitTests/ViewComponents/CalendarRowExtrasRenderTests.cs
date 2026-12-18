using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// What a By User row shows next to the name: the hometype as the sub-label under it (not a chip) and the qualification as a chip
/// beside it. The chip sits OUTSIDE the name span (four scripts read that span's text into dialog titles) and a row without a
/// qualification renders exactly the bytes it always did (pinned by <see cref="CalendarGridSwitchOffPinTests"/>).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarRowExtrasRenderTests
{
    private static readonly DateOnly Start = new(2099, 1, 3);
    private readonly RazorPartialRenderer _renderer;

    public CalendarRowExtrasRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static ExcelCalendarRowViewModel Vm(ExcelCalendarRow row) => new()
    {
        Row = row,
        Days = Enumerable.Range(0, 7).Select(i => Start.AddDays(i)).ToList(),
        Today = new DateOnly(2098, 1, 1),
        IsReadOnly = false,
        HasShiftCount = true,
        RowIndex = 2
    };

    private static ExcelCalendarRow UserRow(string? sub = null, QualificationChip? chip = null, string? company = null, string id = "user-21")
        => new() { Id = id, Label = "Bob", SubLabel = sub, Qualification = chip, CompanyName = company, ShiftCount = 3 };

    private Task<string> RenderAsync(ExcelCalendarRow row, CultureInfo? culture = null)
        => _renderer.RenderAsync(CalendarGridSwitchOffPinTests.RowView, Vm(row), culture);

    /// <summary>The markup of the name span, from its opening tag to the matching close (nested spans balanced).</summary>
    private static string NameSpan(string html)
    {
        var open = html.IndexOf("<span class=\"excel-calendar__row-label-name\">", StringComparison.Ordinal);
        open.Should().BeGreaterThanOrEqualTo(0, "the name span is always rendered");
        var depth = 0;
        foreach (Match m in Regex.Matches(html[open..], "<span\\b|</span>"))
        {
            depth += m.Value == "</span>" ? -1 : 1;
            if (depth == 0)
                return html.Substring(open, m.Index + m.Length);
        }
        throw new InvalidOperationException("name span never closes");
    }

    private static string Text(string html) => Regex.Replace(Regex.Replace(html, "<[^>]+>", " "), "\\s+", " ").Trim();

    // ------------------------------------------------------------ chip

    [Fact]
    public async Task Row_WithQualification_RendersChipOutsideTheNameSpan()
    {
        var html = await RenderAsync(UserRow(chip: new QualificationChip("Pilot", 0, "Pilot"), company: "Desk A"));

        html.Should().Contain("user-chip user-chip--qual");
        NameSpan(html).Should().NotContain("user-chip", "the chip must not leak into the name span the dialogs read");
        html.IndexOf("user-chip", StringComparison.Ordinal).Should().BeGreaterThan(html.IndexOf("company-badge", StringComparison.Ordinal),
            "the chip follows the whole name span, company badge included");
    }

    [Fact]
    public async Task Row_WithQualification_MarksTheLabelContentSoTheChipSitsBesideTheName()
    {
        var html = await RenderAsync(UserRow(chip: new QualificationChip("Pilot", 0, "Pilot")));

        html.Should().Contain("class=\"excel-calendar__row-label-content excel-calendar__row-label-content--chip\"");
    }

    [Fact]
    public async Task Row_WithSeveralQualifications_ShowsFirstPlusAndFullTitle()
    {
        var html = await RenderAsync(UserRow(chip: new QualificationChip("Pilot", 2, "Pilot, Medic, Driver")));

        Regex.IsMatch(html, "<span class=\"user-chip user-chip--qual\"[^>]*>\\s*Pilot\\+\\s*</span>").Should().BeTrue("first qualification plus '+'");
        html.Should().Contain("title=\"Pilot, Medic, Driver\"");
    }

    [Fact]
    public async Task Row_WithQualification_ChipKeepsItsOwnTextDirection()
    {
        // A Latin qualification in a Hebrew (RTL) row must be cut at its END by the ellipsis, not at its start: the chip's
        // direction follows its own text (dir="auto"), not the row's. Seen live: "...ertification Level Two" in a Hebrew row.
        var html = await RenderAsync(UserRow(chip: new QualificationChip("Advanced Cardiac Life Support Instructor", 1, "Advanced Cardiac Life Support Instructor, Second")));

        Regex.IsMatch(html, "<span class=\"user-chip user-chip--qual\" dir=\"auto\"[^>]*>").Should().BeTrue("the chip takes the direction of its own first strong character");
    }

    [Fact]
    public async Task Row_WithOneQualification_ShowsItWithoutAPlus()
    {
        var html = await RenderAsync(UserRow(chip: new QualificationChip("Pilot", 0, "Pilot")));

        Regex.IsMatch(html, "<span class=\"user-chip user-chip--qual\"[^>]*>\\s*Pilot\\s*</span>").Should().BeTrue();
        html.Should().NotContain("Pilot+");
    }

    [Fact]
    public async Task Row_WithoutQualification_RendersNoChipMarkup()
    {
        var html = await RenderAsync(UserRow(sub: "Night rotation"));

        html.Should().NotContain("user-chip").And.NotContain("row-label-content--chip");
    }

    [Fact]
    public async Task Chip_EncodesHostileText()
    {
        var html = await RenderAsync(UserRow(chip: new QualificationChip("<b>x</b>", 1, "<b>x</b>, <i>y</i>")));

        html.Should().NotContain("<b>x</b>").And.NotContain("<i>y</i>");
        html.Should().Contain("&lt;b&gt;x&lt;/b&gt;+");
    }

    [Fact]
    public async Task NameSpanText_IsUnchangedByTheChip()
    {
        var plain = await RenderAsync(UserRow(company: "Desk A"));
        var withChip = await RenderAsync(UserRow(chip: new QualificationChip("Pilot", 2, "Pilot, Medic, Driver"), company: "Desk A"));

        Text(NameSpan(withChip)).Should().Be(Text(NameSpan(plain)));
    }

    // ------------------------------------------------------------ hometype sub-label

    [Fact]
    public async Task UserRow_SubLabel_GetsTheHometypeModifierAndATitle()
    {
        var html = await RenderAsync(UserRow(sub: "Night rotation"));

        html.Should().Contain("class=\"excel-calendar__row-sublabel excel-calendar__row-sublabel--hometype\"");
        html.Should().Contain("title=\"Home rotation: Night rotation\"");
        html.Should().Contain(">Night rotation</span>");
    }

    [Fact]
    public async Task UserRow_SubLabel_TitleIsHebrewInAHebrewUi()
    {
        var html = System.Net.WebUtility.HtmlDecode(await RenderAsync(UserRow(sub: "סבב לילה"), new CultureInfo("he-IL")));

        html.Should().Contain("title=\"סבב בית: סבב לילה\"");
    }

    [Fact]
    public async Task ShiftRow_SubLabel_IsUnchanged()
    {
        var html = await RenderAsync(new ExcelCalendarRow { Id = "shift-100", Label = "Morning", SubLabel = "07:00-15:00" });

        html.Should().Contain("<span class=\"excel-calendar__row-sublabel\">07:00-15:00</span>");
        html.Should().NotContain("--hometype");
    }

    [Fact]
    public async Task UserRow_WithNoSubLabel_RendersNoSubLabelSpan()
    {
        var html = await RenderAsync(UserRow());

        html.Should().NotContain("row-sublabel");
    }
}
