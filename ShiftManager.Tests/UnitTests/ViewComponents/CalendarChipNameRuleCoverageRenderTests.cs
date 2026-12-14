using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using Pins = ShiftManager.Tests.UnitTests.ViewComponents.CalendarGridSwitchOffPinTests;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// FX-4 fix round 1 (review FX-B 4.1), render level: the name/note rules of calendar.css (and the switch-on layer in
/// calendar-annotations.css) must really REACH the chips of the real <c>_CalendarRow.cshtml</c> that C32 names. The row is
/// rendered for real, with a HOME assignment that carries a long note, a commitment chip and a plain shift chip, and each
/// chip's name and note span is matched against the selectors that are in the stylesheets (a small matcher for the one shape
/// they have: <c>.chip-class:not(.excluded) .span-class</c>). Result: the HOME chip's name and note are covered, the shift
/// chip's too, and the commitment chip's are not (it is a column that keeps its own layout).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarChipNameRuleCoverageRenderTests
{
    private static readonly string[] AllChipKinds = { "shift", "home", "commitment" };
    private static readonly DateOnly Day = new(2099, 1, 3);
    private const string LongNote = "an assignment note that is far longer than the chip it sits in, in any column width";

    private readonly RazorPartialRenderer _renderer;

    public CalendarChipNameRuleCoverageRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private sealed record Chip(string Kind, HashSet<string> Classes, List<HashSet<string>> Spans);

    private async Task<List<Chip>> RenderChipsAsync(bool annotationsEnabled)
    {
        var row = new ExcelCalendarRow
        {
            Id = "user-21", Label = "Bob",
            Cells =
            {
                [Day] = new ExcelCalendarCell
                {
                    Assignments =
                    {
                        new ExcelCalendarAssignment { Id = 11, Name = "Morning", UserId = 21, ShiftTypeId = 100, SubLabel = LongNote },
                        new ExcelCalendarAssignment { Id = 14, Name = "Home", UserId = 21, ShiftTypeId = 104, IsHome = true,
                            ShiftStart = "00:00", ShiftEnd = "23:59", SubLabel = LongNote },
                        new ExcelCalendarAssignment { Id = 0, Name = "Evening", SubLabel = "15:00-23:00", UserId = 21, IsCommitment = true },
                    }
                }
            }
        };
        var html = await _renderer.RenderAsync(Pins.RowView, new ExcelCalendarRowViewModel
        {
            Row = row,
            Days = new List<DateOnly> { Day },
            Today = new DateOnly(2098, 1, 1),
            AnnotationsEnabled = annotationsEnabled,
            RowIndex = 2
        });

        var chips = new List<Chip>();
        foreach (Match m in Regex.Matches(html, "<div class=\"(?<cls>[^\"]*\\bexcel-calendar__assignment\\b[^\"]*)\"[^>]*>(?<body>.*?)</div>", RegexOptions.Singleline))
        {
            var classes = m.Groups["cls"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            var spans = Regex.Matches(m.Groups["body"].Value, "<span class=\"(?<c>[^\"]*)\"")
                .Select(s => s.Groups["c"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet()).ToList();
            var kind = classes.Contains("chip-home") ? "home" : classes.Contains("chip-commitment") ? "commitment" : "shift";
            chips.Add(new Chip(kind, classes, spans));
        }
        return chips;
    }

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>The selectors of the stylesheets' rules that declare <paramref name="property"/> (comments stripped).</summary>
    private static List<string> SelectorsDeclaring(string file, string property)
    {
        var css = CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", file), "");
        var found = new List<string>();
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            if (!Regex.IsMatch(m.Groups["body"].Value, @"(?<![\w-])" + Regex.Escape(property) + @"\s*:"))
                continue;
            found.AddRange(m.Groups["sel"].Value.Split(',').Select(s => Regex.Replace(s.Trim(), @"\s+", " ")));
        }
        return found;
    }

    /// <summary>Matches ".a:not(.b) .c" (the grid root attribute part, if any, is taken as present): chip classes then target classes.</summary>
    private static bool Matches(string selector, Chip chip, HashSet<string> target)
    {
        var parts = selector.Split(' ');
        if (parts.Length < 2)
            return false;
        var chipPart = parts[^2];
        var targetPart = parts[^1];
        foreach (Match required in Regex.Matches(Regex.Replace(chipPart, @":not\([^)]*\)", ""), @"\.([\w-]+)"))
            if (!chip.Classes.Contains(required.Groups[1].Value))
                return false;
        foreach (Match excluded in Regex.Matches(chipPart, @":not\(\.([\w-]+)\)"))
            if (chip.Classes.Contains(excluded.Groups[1].Value))
                return false;
        return Regex.Matches(targetPart, @"\.([\w-]+)").All(t => target.Contains(t.Groups[1].Value));
    }

    private static bool Covered(IEnumerable<string> selectors, Chip chip, HashSet<string> span) =>
        selectors.Any(s => Matches(s, chip, span));

    private static HashSet<string> SpanOf(Chip chip, string cssClass) =>
        chip.Spans.Should().ContainSingle(s => s.Contains(cssClass), $"a {chip.Kind} chip writes one {cssClass}").Subject;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheHomeChip_AndTheShiftChip_NameAndNote_AreReachedByTheBaseRules_TheCommitmentChipIsNot(bool annotationsEnabled)
    {
        var chips = await RenderChipsAsync(annotationsEnabled);
        chips.Select(c => c.Kind).Should().BeEquivalentTo(AllChipKinds);
        var nameRules = SelectorsDeclaring("calendar.css", "flex-basis");
        var noteRules = SelectorsDeclaring("calendar.css", "max-inline-size");

        foreach (var chip in chips)
        {
            var name = SpanOf(chip, "excel-calendar__assignment-name");
            var note = SpanOf(chip, "excel-calendar__assignment-note");
            var expected = chip.Kind != "commitment";

            Covered(nameRules, chip, name).Should().Be(expected, $"{chip.Kind} chip: the name floor (flex-basis 3ch) must reach it: {expected}");
            Covered(noteRules, chip, note).Should().Be(expected, $"{chip.Kind} chip: the note cap (max-inline-size 50%, shrinks first) must reach it: {expected}");
        }
    }

    [Fact]
    public async Task TheSwitchOnLayer_ReachesTheSameChips_AsTheBaseRules()
    {
        var chips = await RenderChipsAsync(annotationsEnabled: true);
        var onName = SelectorsDeclaring("calendar-annotations.css", "flex-basis")
            .Where(s => s.StartsWith(".excel-calendar[data-annotations-enabled] ", StringComparison.Ordinal)).ToList();
        var onNote = SelectorsDeclaring("calendar-annotations.css", "max-inline-size")
            .Where(s => s.StartsWith(".excel-calendar[data-annotations-enabled] ", StringComparison.Ordinal)
                && s.EndsWith("excel-calendar__assignment-note", StringComparison.Ordinal)).ToList();

        foreach (var chip in chips)
        {
            var expected = chip.Kind != "commitment";
            Covered(onName, chip, SpanOf(chip, "excel-calendar__assignment-name")).Should().Be(expected, $"switch on, {chip.Kind} chip: name");
            Covered(onNote, chip, SpanOf(chip, "excel-calendar__assignment-note")).Should().Be(expected, $"switch on, {chip.Kind} chip: note");
        }
    }
}
