using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-04 (sweep class: a toggle shown where nothing consumes it): the Shifts toolbar offers "Capacity mode" to every editor, but only
/// the By Shift cell builder reads <c>CapacityMode</c> (the counts sit on the shift cells); in By Person the toggle lights up and
/// nothing changes. It is drawn only where it acts.
///
/// The page cannot be rendered here without its layout, so the two halves are pinned separately: the model - CapacityMode changes no
/// cell in By Person - and the view - the condition that guards the toggle link in Shifts.cshtml.
/// </summary>
public sealed class CalendarToggleConsumptionTests : IDisposable
{
    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    /// <summary>The <c>@if (...)</c> condition directly above the Capacity-mode link of Shifts.cshtml (the nearest one before it).</summary>
    private static string CapacityToggleCondition()
    {
        var page = CssTestHelpers.ReadRepoFile("Pages", "Calendar", "Shifts.cshtml");
        var link = page.IndexOf("CapacityMode=@(!Model.CapacityMode)", StringComparison.Ordinal);
        link.Should().BeGreaterThan(0, "the toolbar has a link that flips CapacityMode");
        var ifAt = page.LastIndexOf("@if (", link, StringComparison.Ordinal);
        ifAt.Should().BeGreaterThan(0, "the link sits inside an @if");
        var match = Regex.Match(page[ifAt..link], @"@if \((?<cond>[^\r\n]*)\)\s*\r?\n");
        match.Success.Should().BeTrue("the @if condition is one line");
        return match.Groups["cond"].Value;
    }

    [Fact]
    public void CapacityToggle_NotRenderedInUserMode()
    {
        var condition = CapacityToggleCondition();

        Regex.IsMatch(condition, @"Model\.Mode\s*!=\s*""user""|Model\.Mode\s*==\s*""shift""").Should().BeTrue(
            "By Person never reads CapacityMode, so the toggle must not be drawn there; condition: " + condition);
    }

    [Fact]
    public void CapacityToggle_RenderedInShiftMode()
    {
        // The guard narrows the toggle to where it acts; it must not take it away from the editors of the By Shift view.
        var condition = CapacityToggleCondition();

        condition.Should().Contain("Model.CanEdit", "the toggle stays an editor's control");
        condition.Should().NotContain("Model.Mode == \"user\"", "By Shift is the view that consumes the toggle");
        condition.Should().NotContain("JustMine", "the toggle does not depend on the other filter");
    }

    [Fact]
    public async Task CapacityMode_InUserMode_ChangesNothingOnTheGrid()
    {
        // The root of the dead toggle, from the model's side: the by-person builder never reads CapacityMode.
        await _world.SeedPersonasAsync();
        using var page = new ShiftsPageKit(_world, W.PEmployee);

        async Task<List<int?>> CapacitiesAsync(bool capacityMode)
        {
            var model = page.Model(W.Molecule1, W.Alhut, mode: "user", capacityMode: capacityMode);
            (await model.OnGetAsync()).Should().BeOfType<PageResult>();
            page.Db.ChangeTracker.Clear();
            return model.CalendarData.Rows.SelectMany(r => r.Cells.Values).Select(c => c.Capacity).ToList();
        }

        var off = await CapacitiesAsync(false);
        var on = await CapacitiesAsync(true);

        on.Should().Equal(off, "By Person draws no capacity numbers whichever way the toggle is set");
        on.Should().OnlyContain(c => c == null);
    }

    [Fact]
    public async Task CapacityMode_InShiftMode_DrawsTheNumbers()
    {
        // ... and the view that does consume it still does: a cell with people on it carries its capacity.
        await _world.SeedPersonasAsync();
        using var page = new ShiftsPageKit(_world, W.PEmployee);

        var model = page.Model(W.Molecule1, W.Alhut, capacityMode: true);
        (await model.OnGetAsync()).Should().BeOfType<PageResult>();

        model.CalendarData.Rows.SelectMany(r => r.Cells.Values).Should().Contain(c => c.Capacity != null,
            "Bob is on AlhutMorning on day 1: By Shift counts people against the staffing need");
    }
}
