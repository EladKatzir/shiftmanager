using FluentAssertions;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.TabsEditorKit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// Plan 11, C1 gap 2: the "shift types in no tab" warning no longer lists the rows that are on EVERY tab anyway. The rule lives in
/// one place, <see cref="ShiftCalendarQueries.IsOnEveryTab"/> (HOME / HOME_AM / HOME_PM, OFFLINE and, on a job-typed calendar, every
/// row of no job type); the tab map of <c>GetShiftTypeTabMapAsync</c> uses it too.
/// </summary>
public sealed class ShiftTabCoverageTests : IAsyncLifetime
{
    private K _kit = null!;

    public async Task InitializeAsync() => _kit = await K.CreateAsync();

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    // ---- the rule: IsOnEveryTab(calendarJobTypeId, typeJobTypeId, key) ----

    [Theory]
    [InlineData(10, null, "SHARED", true)]     // a shared row (no job type) on a job-typed calendar
    [InlineData(10, 10, "MORNING", false)]      // an ordinary row of the calendar's job type
    [InlineData(10, 10, "HOME", true)]          // HOME is on every tab
    [InlineData(10, 10, "HOME_PM", true)]       // ...and so are HOME_AM / HOME_PM
    [InlineData(10, 10, "OFFLINE", true)]       // OFFLINE is on every tab
    [InlineData(null, null, "TECH_A", false)]   // a Tech calendar: a row of no job type is NOT always-on (every Tech row has none)
    public void IsOnEveryTab_TruthTable(int? calendarJobTypeId, int? typeJobTypeId, string key, bool expected)
    {
        ShiftCalendarQueries.IsOnEveryTab(calendarJobTypeId, typeJobTypeId, key).Should().Be(expected);
    }

    [Theory]
    [InlineData(10, null, "SHARED", false)]     // a shared row on a job-typed calendar shows on every tab but pulls nobody onto one
    [InlineData(10, 10, "MORNING", true)]       // an ordinary row of the calendar's job type is the tab's to choose: it pulls
    [InlineData(10, 10, "HOME", false)]
    [InlineData(10, 10, "HOME_AM", false)]
    [InlineData(10, 10, "OFFLINE", false)]
    [InlineData(null, null, "TECH_A", true)]    // a Tech calendar: every row has no job type, and a ticked one pulls
    [InlineData(null, null, "HOME", false)]
    public void PullsOntoTab_IsTheOppositeOfIsOnEveryTab_L31(int? calendarJobTypeId, int? typeJobTypeId, string key, bool expected)
    {
        ShiftCalendarQueries.PullsOntoTab(calendarJobTypeId, typeJobTypeId, key).Should().Be(expected);
        ShiftCalendarQueries.PullsOntoTab(calendarJobTypeId, typeJobTypeId, key)
            .Should().Be(!ShiftCalendarQueries.IsOnEveryTab(calendarJobTypeId, typeJobTypeId, key));
    }

    // ---- the page: what the warning lists ----

    /// <summary>A tab that ticks only Morning; every other row of M1's calendar is then "in no tab" unless it is always-on.</summary>
    private async Task<List<string>> UncoveredAsync()
    {
        using var _ = UiCulture.Set("en-US");
        var tab = await _kit.Service().CreateAsync(K.M1, K.J10, "Alpha", "אלפא");
        (await _kit.Service().SetShiftTypesForTabAsync(tab!.Id, new[] { K.Morning })).Should().BeTrue();
        _kit.Db.ChangeTracker.Clear();
        var page = _kit.Page(new[] { K.M1 }, localizer: new ResxStringLocalizer());
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;
        await page.OnGetAsync();
        return page.UncoveredShiftTypeNames;
    }

    [Theory]
    [InlineData("Home")]
    [InlineData("Offline")]
    [InlineData("Shared")]
    public async Task AnAlwaysOnRow_IsNeverListedAsUncovered(string name)
    {
        (await UncoveredAsync()).Should().NotContain(name, "it shows on every tab whatever the tab ticks");
    }

    private static readonly string[] UncoveredTypes = { "Evening", "Area T1 \u2014 Area" };

    [Fact]
    public async Task ARealUncoveredType_IsStillListed_AndOnlyThatOne()
    {
        (await UncoveredAsync()).Should().BeEquivalentTo(UncoveredTypes,
            "Evening (job type 10) and the sibling area type are in no tab; Home, Offline and Shared are on every tab");
    }

    [Fact]
    public async Task AHiddenTab_NoLongerCoversItsTypes()
    {
        var service = _kit.Service();
        var visible = await service.CreateAsync(K.M1, K.J10, "Alpha", "אלפא");
        var hidden = await service.CreateAsync(K.M1, K.J10, "Beta", "בטא");
        await service.SetShiftTypesForTabAsync(visible!.Id, new[] { K.Morning });
        await service.SetShiftTypesForTabAsync(hidden!.Id, new[] { K.Evening });
        (await service.SetActiveAsync(hidden.Id, false)).Should().BeTrue();
        _kit.Db.ChangeTracker.Clear();
        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;

        await page.OnGetAsync();

        page.UncoveredShiftTypeNames.Should().Contain("Evening", "a hidden tab is not on the strip, so its types show only on All");
    }

    // The warning says "in no tab, so it shows only on All". With no VISIBLE tab the Shifts page draws no strip at all (Shifts.cshtml shows the strip
    // only when a tab is active), so there is no "All" to be the only place and the warning would be noise.

    [Fact]
    public async Task WithNoTabAtAll_TheWarningIsEmpty()
    {
        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;

        await page.OnGetAsync();

        page.Tabs.Should().BeEmpty("the calendar has no tab");
        page.UncoveredShiftTypeNames.Should().BeEmpty("with no strip there is nothing to be left out of");
    }

    [Fact]
    public async Task WhenTheOnlyTabIsHidden_TheWarningIsEmpty()
    {
        var service = _kit.Service();
        var only = await service.CreateAsync(K.M1, K.J10, "Alpha", "אלפא");
        await service.SetShiftTypesForTabAsync(only!.Id, new[] { K.Morning });
        (await service.SetActiveAsync(only.Id, false)).Should().BeTrue();
        _kit.Db.ChangeTracker.Clear();
        var page = _kit.Page(new[] { K.M1 });
        page.MoleculeId = K.M1;
        page.JobTypeId = K.J10;

        await page.OnGetAsync();

        page.Tabs.Should().ContainSingle("the hidden tab is still listed for the admin");
        page.UncoveredShiftTypeNames.Should().BeEmpty("a hidden tab leaves no strip, so every type shows on the only view there is");
    }
}
