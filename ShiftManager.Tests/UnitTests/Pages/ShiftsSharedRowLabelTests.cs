using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.ViewComponents;
using ShiftManager.ViewComponents;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// SH-01 (PDR-10, 05 §2.1): a shift row that ALSO renders on another Shifts calendar — a shift type without a job type on
/// a job-typed calendar (Alhut and Text both draw it), or an area-wide type (every molecule of the area draws it) — keeps
/// separate annotations per calendar and per tab. The page marks those rows (<see cref="ExcelCalendarRow.SharedAcrossCalendars"/>),
/// the grid writes the mark on the row only inside the annotation surface (<c>data-annot-shared</c>), and the Free Text
/// editor then names the level as "this calendar" / "this tab" (the Node tests cover the editor's label).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ShiftsSharedRowLabelTests : IDisposable
{
    private readonly RazorPartialRenderer _renderer;
    private readonly W _world = W.Create();

    public ShiftsSharedRowLabelTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public void Dispose() => _world.Dispose();

    public static TheoryData<int, int?, int?, int[]> SharedRows => new()
    {
        // a job-typed calendar: the rows without a job type (shared with the molecule's other job-type calendars) and the
        // area-wide rows (shared with the area's other molecules); never the calendar's own job-type rows, HOME_PM / OFFLINE included
        { W.Molecule1, W.Alhut, null, new[] { W.SharedTactical, W.HomeShared, W.AreaAlhut, W.AreaShared } },
        { W.Molecule1, W.Alhut, W.TabGeo, new[] { W.SharedTactical, W.HomeShared, W.AreaShared } },
        { W.Molecule1, W.Text, null, new[] { W.SharedTactical, W.HomeShared, W.AreaShared } },
        // a Tech calendar is the molecule's only Shifts calendar: its own rows have no job type and are NOT shared; the area row is
        { W.Molecule6Tech, null, null, new[] { W.AreaShared } },
        { W.Molecule6Tech, null, W.TabTech, Array.Empty<int>() },
        { W.Molecule2, W.Alhut, null, new[] { W.AreaAlhut, W.AreaShared } },
    };

    [Theory]
    [MemberData(nameof(SharedRows))]
    public async Task ThePage_MarksExactlyTheRowsAnotherCalendarAlsoDraws(int moleculeId, int? jobTypeId, int? tab, int[] expected)
    {
        using var page = new ShiftsPageKit(_world, W.Owner);
        var model = page.Model(moleculeId, jobTypeId, tab);
        model.StartDate = W.D;
        model.EndDate = W.D.AddDays(6);

        await model.BuildShiftBasedCalendarAsync(moleculeId, jobTypeId);

        model.CalendarData.Rows.Should().NotBeEmpty();
        model.CalendarData.Rows.Where(r => r.SharedAcrossCalendars)
            .Select(r => int.Parse(r.Id.AsSpan("shift-".Length), NumberStyles.None, CultureInfo.InvariantCulture))
            .Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task ByPersonRows_AreNeverMarked()
    {
        using var page = new ShiftsPageKit(_world, W.Owner);
        var model = page.Model(W.Molecule1, W.Alhut, null, mode: "user");
        model.StartDate = W.D;
        model.EndDate = W.D.AddDays(6);

        await model.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);

        model.CalendarData.Rows.Should().NotBeEmpty().And.OnlyContain(r => !r.SharedAcrossCalendars);
    }

    // ---- the markup --------------------------------------------------------------------------------------------------------

    private static AnnotationConfig Enabled() => new() { ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = true };

    private static CalendarAnnotationGrid Annotations() => new(
        new Dictionary<(AnnotationAnchorKind, DateOnly, int), CellAnnotationView>(),
        new Dictionary<string, AnnotationRowAnchor>
        {
            ["shift-100"] = new(AnnotationAnchorKind.ShiftSlot, 100, true),
            ["user-21"] = new(AnnotationAnchorKind.PersonDay, 21, false)
        },
        headerWritable: true);

    private static ExcelCalendarTableViewModel Grid(AnnotationConfig? config, CalendarAnnotationGrid? annotations, bool markShared)
    {
        var model = CalendarGridSwitchOffPinTests.Grid("shifts");
        model.AnnotationConfig = config;
        model.Annotations = annotations;
        if (markShared)
            model.Rows.Single(r => r.Id == "shift-100").SharedAcrossCalendars = true;
        return model;
    }

    private static string RowTag(string html, string rowId) =>
        Regex.Match(html, "<tr data-row-id=\"" + Regex.Escape(rowId) + "\"[^>]*>").Value;

    [Fact]
    public async Task ASharedRow_CarriesTheMark_AfterItsAnchorAttributes_AndOnlyThatRow()
    {
        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, Grid(Enabled(), Annotations(), markShared: true));

        RowTag(html, "shift-100").Should().EndWith(" data-anchor-kind=\"slot\" data-anchor-target=\"100\" data-anchor-writable=\"true\" data-annot-shared>");
        Regex.Matches(html, "data-annot-shared").Count.Should().Be(1);
        RowTag(html, "user-21").Should().NotContain("data-annot-shared");
    }

    [Fact]
    public async Task ARowThatIsNotShared_RendersExactlyAsBefore()
    {
        var plain = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, Grid(Enabled(), Annotations(), markShared: false));
        var marked = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, Grid(Enabled(), Annotations(), markShared: true));

        plain.Should().NotContain("data-annot-shared");
        marked.Replace(" data-annot-shared", "").Should().Be(plain, "the mark is the only difference");
    }

    [Fact]
    public async Task WithTheSwitchOff_AMarkedRowChangesNotOneByte()
    {
        var noConfig = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, Grid(null, Annotations(), markShared: true));
        var disabled = Enabled();
        disabled.Enabled = false;
        var off = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, Grid(disabled, Annotations(), markShared: true));

        CalendarGridSwitchOffPinTests.AssertPinned(noConfig, CalendarGridSwitchOffPinTests.PinGridShifts);
        CalendarGridSwitchOffPinTests.AssertPinned(off, CalendarGridSwitchOffPinTests.PinGridShifts);
    }

    // ---- the strings -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("FreeText_Level_SharedCalendar", false)]
    [InlineData("FreeText_Level_SharedTab", true)]
    public void TheEditorsLabels_ExistInBothLanguages_AndReachTheBrowser(string key, bool hasPlaceholder)
    {
        var root = RepoRoot();
        foreach (var file in new[] { "SharedResources.resx", "SharedResources.he-IL.resx" })
        {
            var resx = File.ReadAllText(Path.Combine(root, "Resources", file));
            var match = Regex.Match(resx, "<data name=\"" + key + "\" xml:space=\"preserve\">\\s*<value>([^<]+)</value>");
            match.Success.Should().BeTrue("{0} must hold {1}", file, key);
            Regex.Matches(resx, "<data name=\"" + key + "\"").Count.Should().Be(1);
            match.Groups[1].Value.Contains("{0}", StringComparison.Ordinal).Should().Be(hasPlaceholder);
        }
        File.ReadAllText(Path.Combine(root, "Pages", "Shared", "_LocalizationScript.cshtml"))
            .Should().Contain("\"" + key + "\": @Html.Raw(System.Text.Json.JsonSerializer.Serialize(Localizer[\"" + key + "\"].Value)),");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShiftManager.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
