using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using Pins = ShiftManager.Tests.UnitTests.ViewComponents.CalendarGridSwitchOffPinTests;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// EVT-02-FX, render level. NAME-COLLAPSED is a fact of the chip's name and note spans plus calendar.css's flex rules, so it is
/// present with the annotation switch OFF as well: the real <c>_CalendarRow.cshtml</c> writes the same
/// <c>name</c> + <c>note</c> pair with the switch off and on (the note comes from <c>ShiftAssignment.Note</c> through
/// <c>SubLabel</c> unconditionally). This pins that fact, and that the CSS-only fix added no attribute (a <c>dir</c>, for
/// instance) to the user-text spans: the switch-off bytes and the switch-on markup budget are untouched by it.
/// The pin fixture's By Shift row carries a chip with a note (<c>Eve</c>, <c>note &lt;b&gt;x&lt;/b&gt;</c>) and a chip with a
/// shadowing trainee (<c>Bob</c> / <c>Alice</c>).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ChipNameNoteMarkupSwitchIndependenceTests
{
    private readonly RazorPartialRenderer _renderer;

    public ChipNameNoteMarkupSwitchIndependenceTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private async Task<string> RenderRow(bool annotationsEnabled)
    {
        var model = Pins.RowOf(0);
        model.AnnotationsEnabled = annotationsEnabled;
        return Regex.Replace(await _renderer.RenderAsync(Pins.RowView, model), "\\s+", " ");
    }

    private const string NameAndNote =
        "<span class=\"excel-calendar__assignment-name\">Eve</span> <span class=\"excel-calendar__assignment-note\">note &lt;b&gt;x&lt;/b&gt;</span>";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheChipWithANote_WritesTheSameNameAndNotePair_WithTheSwitchOffAndOn(bool annotationsEnabled)
    {
        var html = await RenderRow(annotationsEnabled);

        html.Should().Contain(NameAndNote,
            "the name sits directly before the note in the chip's row flex box with the switch off too, so the starvation is not switch-on behaviour");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheUserTextSpans_CarryNoDirAttribute_SoTheFixAddsNoMarkup(bool annotationsEnabled)
    {
        var html = await RenderRow(annotationsEnabled);

        Regex.Matches(html, "<span[^>]*excel-calendar__(?:assignment-name|assignment-note|trainee-name)[^>]*>")
            .Select(m => m.Value).Should().NotBeEmpty()
            .And.OnlyContain(tag => !tag.Contains("dir=", StringComparison.Ordinal) && !tag.Contains("style=", StringComparison.Ordinal),
                "the fix is CSS only (unicode-bidi: plaintext in calendar-annotations.css): no dir and no inline style on the user-text spans");
    }
}
