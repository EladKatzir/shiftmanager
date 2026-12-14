using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// FX-4 (open-items C32, owner-approved 2026-12-14, including the edit of the protected calendar.css): on Shifts "By Person" a
/// chip whose assignment has a long note showed NO shift name when the annotation switch was OFF.
///
/// Cause (always on, switch-independent markup): <c>.excel-calendar__assignment-name { flex: 1 }</c> is <c>1 1 0%</c> (the name only
/// gets what is left over) and <c>.excel-calendar__assignment-note { display: block; max-width: 100% }</c> has the default
/// <c>0 1 auto</c>: a note wider than the chip takes the whole row and the name is left with 0 px. EVT-02-FX fixed it for the
/// switch ON only (calendar-annotations.css, scoped under <c>[data-annotations-enabled]</c>, because calendar.css was protected).
/// FX-4 puts the same rule into calendar.css, for every chip, so the name is visible with the switch OFF (and after a rollback).
///
/// What these tests pin (CSS text, no browser; the flex-algorithm model and the browser E2E of EVT-02-FX already prove the
/// declared numbers, and the values here are the same numbers):
/// <list type="bullet">
/// <item>the base rules exist in calendar.css, unscoped (they apply with the switch off), for the row chip that is neither the
/// commitment nor the HOME chip: the name starts from a soft 3ch floor, the note is capped at half the chip and shrinks first;</item>
/// <item>they declare EXACTLY the properties and values of the switch-on layer, so the switch-on cascade result cannot change
/// (the switch-on rules out-rank them by specificity, and they would win with the same values anyway);</item>
/// <item>they out-rank calendar.css's own 0,1,0 rules by specificity (not by !important), and stay below the switch-on layer.</item>
/// </list>
/// </summary>
public class CalendarChipNameSwitchOffRuleTests
{
    private const string RowChip = ".excel-calendar__assignment:not(.chip-commitment):not(.chip-home)";
    private const string BaseName = RowChip + " .excel-calendar__assignment-name";
    private const string BaseNote = RowChip + " .excel-calendar__assignment-note";

    private const string Grid = ".excel-calendar[data-annotations-enabled]";
    private const string OnName = Grid + " " + BaseName;
    private const string OnNote = Grid + " " + BaseNote;

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Strip(string file) => CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", file), "");

    private static string CalendarCss => Strip("calendar.css");

    private static string AnnotationsCss => Strip("calendar-annotations.css");

    private static IEnumerable<(string Selector, string Body)> Rules(string css)
    {
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            foreach (var selector in m.Groups["sel"].Value.Split(','))
                yield return (Regex.Replace(selector.Trim(), @"\s+", " "), m.Groups["body"].Value);
        }
    }

    private static string Body(string css, string selector)
    {
        var bodies = Rules(css).Where(r => r.Selector == selector).Select(r => r.Body).ToList();
        bodies.Should().NotBeEmpty($"a rule for '{selector}' must exist");
        return string.Join("\n", bodies);
    }

    private static Dictionary<string, string> Declarations(string body) =>
        Regex.Matches(body, @"(?<p>[\w-]+)\s*:\s*(?<v>[^;]+);")
            .ToDictionary(m => m.Groups["p"].Value, m => m.Groups["v"].Value.Trim());

    private static double Number(string? value, string unit)
    {
        value.Should().NotBeNull("the declaration must exist");
        var m = Regex.Match(value!, @"^(?<n>\d+(?:\.\d+)?)" + Regex.Escape(unit) + "$");
        m.Success.Should().BeTrue($"'{value}' must be a plain number of '{unit}'");
        return double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
    }

    // ---- the rules, in calendar.css, with the switch off ----------------------------------------------------------------------

    [Fact]
    public void TheShiftName_OfARowChip_StartsFromASoftFloor_InCalendarCss()
    {
        var name = Declarations(Body(CalendarCss, BaseName));

        Number(name.GetValueOrDefault("flex-basis"), "ch").Should().BeInRange(3, 6,
            "about 20 px: one letter and the ellipsis is the least that identifies a shift, and a larger start would not fit a narrow chip");
        name.Keys.Should().BeEquivalentTo(new[] { "flex-basis" },
            "only the basis is overridden: the name keeps its flex 1 (grow 1, shrink 1), and there is no HARD floor that would push the chip's own controls out");
    }

    [Fact]
    public void TheAssignmentNote_OfARowChip_IsCappedAtHalfTheChip_AndGivesWayFirst_InCalendarCss()
    {
        var note = Declarations(Body(CalendarCss, BaseNote));

        Number(note.GetValueOrDefault("max-inline-size"), "%").Should().BeInRange(1, 50, "a long note can take at most half of the chip: the name keeps the rest");
        Number(note.GetValueOrDefault("flex-shrink"), "").Should().BeGreaterThanOrEqualTo(100,
            "the note absorbs a squeeze before the name loses anything (the shrink is weighted by the base sizes, so it has to dwarf the name's)");
        note.Keys.Should().BeEquivalentTo(new[] { "flex-shrink", "max-inline-size" });
    }

    [Fact]
    public void TheBaseRules_ApplyWithTheSwitchOff_NoSwitchScope_NoImportant_LogicalPropertiesOnly()
    {
        var calendar = CalendarCss;
        var rules = Rules(calendar).Where(r => r.Selector is BaseName or BaseNote).ToList();

        rules.Should().HaveCount(2);
        rules.Should().OnlyContain(r => !r.Selector.Contains("data-annotations-enabled", StringComparison.Ordinal),
            "the whole point is that the rules apply with the switch off");
        rules.Should().OnlyContain(r => !r.Body.Contains("!important", StringComparison.Ordinal), "the rules out-rank calendar.css's own by specificity");
        rules.Should().OnlyContain(r => !Regex.IsMatch(r.Body, @"(?<![\w-])(min|max)-width\s*:|(?<![\w-])(margin|padding)-(left|right)"), "RTL-first: logical properties only");
    }

    [Fact]
    public void TheCommitmentChip_AndTheHomeChip_AreNotCoveredByTheBaseRules()
    {
        // the commitment chip is a column with its own name/note rules, the HOME chip is icons + time range (its own composition)
        BaseName.Should().Contain(":not(.chip-commitment)").And.Contain(":not(.chip-home)");
        BaseNote.Should().Contain(":not(.chip-commitment)").And.Contain(":not(.chip-home)");
    }

    // ---- the switch-on rendering stays exactly as it is -------------------------------------------------------------------------

    [Fact]
    public void TheBaseRules_DeclareExactlyWhatTheSwitchOnLayerDeclares_SoTheSwitchOnResultCannotChange()
    {
        var annotations = AnnotationsCss;

        var baseName = Declarations(Body(CalendarCss, BaseName));
        var baseNote = Declarations(Body(CalendarCss, BaseNote));
        var onName = Declarations(Body(annotations, OnName));
        var onNote = Declarations(Body(annotations, OnNote));

        // every property the base rules set is set to the same value by the (higher-specificity) switch-on rules, and the base rules
        // set nothing else: with the switch on, the cascade result for these elements is identical to the one before FX-4
        foreach (var (property, value) in baseName)
            onName.Should().Contain(new KeyValuePair<string, string>(property, value), $"name: '{property}' must equal the switch-on layer's value");
        foreach (var (property, value) in baseNote)
            onNote.Should().Contain(new KeyValuePair<string, string>(property, value), $"note: '{property}' must equal the switch-on layer's value");
    }

    [Fact]
    public void TheBaseRules_OutRankCalendarCssOwnRules_AndStayBelowTheSwitchOnLayer()
    {
        static int Specificity(string selector) =>
            Regex.Matches(selector, @"\.[\w-]+|\[[^\]]+\]|:not\(|:[a-z-]+").Count(m => m.Value != ":not(");

        Specificity(BaseName).Should().Be(4);
        Specificity(BaseNote).Should().Be(4);
        Specificity(".excel-calendar__assignment-name").Should().Be(1, "calendar.css: flex: 1");
        Specificity(".excel-calendar__assignment-note").Should().Be(1, "calendar.css: max-width: 100%");
        Specificity(OnName).Should().BeGreaterThan(Specificity(BaseName), "the switch-on layer keeps the last word");
        Specificity(OnNote).Should().BeGreaterThan(Specificity(BaseNote));
    }

    [Fact]
    public void TheSwitchOnLayer_IsStillInPlace_InCalendarAnnotationsCss()
    {
        // FX-4 must not remove or weaken the EVT-02-FX layer: it is the rollback-safe copy of the rule
        Declarations(Body(AnnotationsCss, OnName)).Should().ContainKey("flex-basis");
        var note = Declarations(Body(AnnotationsCss, OnNote));
        note.Should().ContainKey("flex-shrink");
        note.Should().ContainKey("max-inline-size");
    }
}
