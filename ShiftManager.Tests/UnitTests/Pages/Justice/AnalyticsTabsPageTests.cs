using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin;
using ShiftManager.Pages.Shared.Justice;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B5, plan 10 sections 5.1 / 6.2 / 7.7: the rewritten <see cref="AnalyticsModel"/>: what it binds, what it resolves (defaults, job type,
/// area, Chores path, comparison, access sets) and what it hands to the service. The model runs over the recording fake service (or the real one
/// where noted) on a real SQLite world, with a mocked <c>IGrantService</c> and <c>Mock.Of&lt;IStringLocalizer&gt;()</c>: the success path never
/// dereferences the localizer. Today is Wednesday 2026-12-16 (the world's clock), so the default period is December 2026.
/// <code>
/// Area 1: molecules 1 "Mol1", 2 "Mol2", 4 "Tech4" (Tech); Area 2: molecule 3 "Mol3".   Desks: 10 S, 20 L, 98 test, 99 HQ (mol 1), 50 (mol 2), 70 (mol 3).
/// Job types 1 Alhut, 2 Lead, 7 Seven (area 1).   The viewer (7) sits on desk 10 (molecule 1) with job type 2.
/// </code>
/// </summary>
public sealed class AnalyticsTabsPageTests : IDisposable
{
    private const int Viewer = AnalyticsPageKit.ViewerId;
    private static readonly int[] AllDesks = [10, 20, 50, 70, 98, 99];
    private static readonly int[] Ids10To50 = [10, 20, 50];
    private static readonly int[] Ids10And20 = [10, 20];
    private static readonly int[] Ids1And2 = [1, 2];
    private static readonly int[] Ids1 = [1];
    private static readonly int[] Ids3 = [3];

    private readonly AnalyticsPageKit _kit = new();

    public AnalyticsTabsPageTests()
    {
        var w = _kit.World;
        w.Hierarchy(1, name: "Mol1");
        w.Hierarchy(2, name: "Mol2");
        w.Hierarchy(4, MoleculeType.Tech, "Tech4");
        w.Seed.Areas.Add(new Area { Id = 2, ProjectId = 0, Name = "Area2", DisplayName = "Area2" });
        w.Seed.Molecules.Add(new Molecule { Id = 3, AreaId = 2, Name = "Mol3", DisplayName = "Mol3", Type = MoleculeType.Workforce });
        w.Save();
        w.JobType(1, "Alhut", 0); w.JobType(2, "Lead", 1); w.JobType(7, "Seven", 2);
        w.Desk(10, "S"); w.Desk(20, "L"); w.Desk(50, "M2 desk", 2); w.Desk(70, "Desk3", 3);
        w.Desk(98, "Test", slug: "test-company-empty"); w.Desk(99, "HQ", hq: true);
        w.User(Viewer, 10, "Viewer", jobTypeId: 2);
        _kit.JobTypeOptions = [new FairnessOption(1, "Alhut"), new FairnessOption(2, "Lead"), new FairnessOption(7, "Seven")];
    }

    public void Dispose() => _kit.Dispose();

    private async Task<FairnessQuery> QueryOfAsync(string query, bool fragment = false)
    {
        _kit.Calls.Clear();
        var model = _kit.FakeModel(query);
        var result = fragment ? await model.OnGetFragmentAsync(CancellationToken.None) : await model.OnGetAsync(CancellationToken.None);
        result.Should().NotBeOfType<ForbidResult>(query);
        return _kit.Calls.Single().Query;
    }

    private async Task<FairnessAccess> AccessOfAsync(string query)
    {
        await QueryOfAsync(query);
        return _kit.Calls.Single().Access;
    }

    // ---- read gates ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task EachTabsReadGate_Refuses_ANoScopeOutsideTheViewersReach()
    {
        _kit.Allow([1, 2, 4], AllDesks);

        foreach (var query in new[] { "tab=shifts&mol=3", "tab=chores&area=2", "tab=oncall&area=2", "tab=chores&area=99" })
        {
            (await _kit.FakeModel(query).OnGetAsync(CancellationToken.None)).Should().BeOfType<ForbidResult>(query);
        }
        _kit.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task EffectivePeriod_IsSetBeforeAnyScopeCheck_SoAForbiddenRequestStillReportsIt()
    {
        _kit.Allow([1], AllDesks);
        var model = _kit.FakeModel("tab=shifts&mol=3&from=2026-12-02&to=2026-12-05");

        (await model.OnGetAsync(CancellationToken.None)).Should().BeOfType<ForbidResult>();

        model.EffectivePeriodStart.Should().Be(new DateOnly(2026, 12, 2));
        model.EffectivePeriodEnd.Should().Be(new DateOnly(2026, 12, 5));
    }

    // ---- Shifts --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Shifts_WithNoQuery_OpensOnTheViewersHomeMolecule_WhenTheyMayReadIt()
    {
        _kit.Allow([1, 2, 4], AllDesks);

        var query = await QueryOfAsync("");

        query.Tab.Should().Be(FairnessTab.Shifts);
        query.MoleculeId.Should().Be(1, "the viewer's desk 10 is in molecule 1");
    }

    [Fact]
    public async Task Shifts_WithNoQuery_OpensOnTheFirstOption_WhenTheHomeMoleculeIsNotReadable()
    {
        _kit.Allow([2, 4], AllDesks);

        (await QueryOfAsync("")).MoleculeId.Should().Be(2, "the options are sorted by label: Mol2, Tech4");
    }

    [Fact]
    public async Task Shifts_AMoleculeFromTheRequestedArea_WinsOverTheHomeMolecule_WhenNoMoleculeIsGiven()
    {
        _kit.Allow([1, 3], AllDesks, [1, 2]);

        (await QueryOfAsync("tab=shifts&area=2")).MoleculeId.Should().Be(3, "a tab switch from Chores carries the area, and the first readable molecule of it is taken");
        (await QueryOfAsync("tab=shifts&fmol=3&host=chores")).MoleculeId.Should().Be(3, "the drawer's host molecule, when it passes the gate, is the next choice");
        (await QueryOfAsync("tab=shifts&fmol=2&host=chores")).MoleculeId.Should().Be(1, "an fmol the viewer may not read is ignored");
    }

    [Fact]
    public async Task Shifts_DesksMode_DrillableDesks_AreTheGrantedDesksOfTheMoleculeOnly()
    {
        _kit.Allow([1], AllDesks);

        var access = await AccessOfAsync("tab=shifts&mol=1&rows=desks");

        access.DrillableCompanyIds.Should().BeEquivalentTo(Ids10And20, "granted desks minus another molecule's desk, the HQ desk and the seeded test desk");
        access.DrillableMoleculeIds.Should().BeEquivalentTo(Ids1);
        access.AllPeopleVisible.Should().BeFalse();
    }

    [Fact]
    public async Task Shifts_ADeskDrill_FiltersPeopleToThatDesk_AndRowsDesksIsDroppedWithIt()
    {
        _kit.Allow([1], AllDesks);

        var people = await QueryOfAsync("tab=shifts&mol=1&rows=people&desk=10");
        var both = await QueryOfAsync("tab=shifts&mol=1&rows=desks&desk=10");

        people.DeskId.Should().Be(10);
        people.Rows.Should().Be(FairnessRowsMode.People);
        both.Rows.Should().Be(FairnessRowsMode.People, "a desk filter is a People-mode view");
        both.DeskId.Should().Be(10);
    }

    [Fact]
    public async Task Shifts_JobTypeResolution_RequestedThenViewersThenFirst_AndNullOnTech()
    {
        _kit.Allow([1, 4], AllDesks);

        (await QueryOfAsync("tab=shifts&mol=1&jt=7")).JobTypeId.Should().Be(7, "an offered job type is kept");
        (await QueryOfAsync("tab=shifts&mol=1&jt=99")).JobTypeId.Should().Be(2, "an unoffered one falls back to the viewer's own");
        (await QueryOfAsync("tab=shifts&mol=1")).JobTypeId.Should().Be(2);
        (await QueryOfAsync("tab=shifts&mol=4&jt=1")).JobTypeId.Should().BeNull("the Tech molecule has no job type");

        var viewer = _kit.Db.Users.IgnoreQueryFilters().Single(u => u.Id == Viewer);
        viewer.JobTypeId = null;
        _kit.Db.SaveChanges();
        (await QueryOfAsync("tab=shifts&mol=1")).JobTypeId.Should().Be(1, "no usable job type of the viewer: the first one the molecule offers (SortOrder, Name)");
    }

    [Fact]
    public async Task Shifts_QueryCarriesTheMoleculesArea_AndTheViewersJobType()
    {
        _kit.Allow([1], AllDesks);

        var query = await QueryOfAsync("tab=shifts&mol=1");

        query.AreaId.Should().Be(1);
        query.ViewerJobTypeId.Should().Be(2);
        query.PreferredMoleculeId.Should().BeNull("fmol only matters on Chores");
    }

    // ---- period, compare, tokens -----------------------------------------------------------------------------------------

    [Fact]
    public async Task NoPeriod_IsTheWholeCurrentMonth_AndACustomRangeIsCappedAt92Days()
    {
        _kit.Allow([1], AllDesks);

        var month = await QueryOfAsync("tab=shifts&mol=1");
        var capped = await QueryOfAsync("tab=shifts&mol=1&from=2026-01-01&to=2026-12-31");

        month.Period.Should().Be(new FairnessPeriod(FairnessPeriodKind.Month, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), false));
        capped.Period.Kind.Should().Be(FairnessPeriodKind.Custom);
        capped.Period.To.Should().Be(new DateOnly(2026, 4, 2));
        capped.Period.WasCapped.Should().BeTrue();
    }

    [Fact]
    public async Task Basis_BindsBothCasings_AndAnythingElseIsBySize()
    {
        _kit.Allow([1], AllDesks);

        foreach (var (value, expected) in new[]
        {
            ("BySize", FairnessBasis.BySize), ("EqualShare", FairnessBasis.EqualShare), ("bysize", FairnessBasis.BySize),
            ("equalshare", FairnessBasis.EqualShare), ("7", FairnessBasis.BySize), ("x", FairnessBasis.BySize),
        })
        {
            (await QueryOfAsync($"tab=shifts&mol=1&basis={value}")).Basis.Should().Be(expected, value);
        }
    }

    [Fact]
    public async Task Compare_Tokens_ResolveTheirRanges_AndAnExplicitEmptyCmpMeansNone()
    {
        _kit.Allow([1], AllDesks);
        const string dates = "&cmpFrom=2026-01-01&cmpTo=2026-01-31";

        var previous = (await QueryOfAsync("tab=shifts&mol=1&cmp=prev")).Compare!;
        var month = (await QueryOfAsync("tab=shifts&mol=1&cmp=month")).Compare!;
        var custom = (await QueryOfAsync("tab=shifts&mol=1&cmp=custom&cmpFrom=2026-11-05&cmpTo=2026-11-10")).Compare!;
        var customNoDates = (await QueryOfAsync("tab=shifts&mol=1&cmp=custom")).Compare;
        var emptyWithDates = (await QueryOfAsync("tab=shifts&mol=1&cmp=" + dates)).Compare;
        var prevWithDates = (await QueryOfAsync("tab=shifts&mol=1&cmp=prev" + dates)).Compare!;

        (previous.Kind, previous.From, previous.To).Should().Be((FairnessCompareKind.Previous, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)));
        (month.Kind, month.From).Should().Be((FairnessCompareKind.MonthEarlier, new DateOnly(2026, 11, 1)));
        (custom.Kind, custom.From, custom.To).Should().Be((FairnessCompareKind.Custom, new DateOnly(2026, 11, 5), new DateOnly(2026, 11, 10)));
        customNoDates.Should().BeNull("a custom comparison needs both dates");
        emptyWithDates.Should().BeNull("an explicit empty cmp= is no comparison even when the dates are present");
        prevWithDates.Kind.Should().Be(FairnessCompareKind.Previous);
        prevWithDates.From.Should().Be(new DateOnly(2026, 11, 1), "cmp=prev ignores the dates");
    }

    [Fact]
    public async Task OldLinks_FromAndTo_CmpFromAndCmpTo_AreHonoured_AndTheRetiredParametersIgnored()
    {
        _kit.Allow([1], AllDesks);

        var range = await QueryOfAsync("mol=1&from=2026-12-03&to=2026-12-09");
        var compare = await QueryOfAsync("mol=1&cmpFrom=2026-11-01&cmpTo=2026-11-07");
        var retired = await QueryOfAsync("mol=1&scope=Area&scopeId=1&level=MoleculesInArea&workType=Chore&excludeExempt=false&shiftCategoryId=3&choreCategoryId=4");
        var bare = await QueryOfAsync("mol=1");

        (range.Period.Kind, range.Period.From, range.Period.To).Should().Be((FairnessPeriodKind.Custom, new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 9)));
        compare.Compare.Should().NotBeNull();
        (compare.Compare!.Kind, compare.Compare.From, compare.Compare.To).Should().Be((FairnessCompareKind.Custom, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 7)));
        retired.Should().Be(bare, "scope / level / workType and the filters of the old page are not bound any more");
    }

    // ---- Chores ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Chores_AnFmolWithoutAnArea_DerivesTheArea_AndIsThePreferredStartMolecule()
    {
        _kit.Allow([1, 2], AllDesks);

        var query = await QueryOfAsync("handler=Fragment&host=chores&tab=chores&fmol=2", fragment: true);

        query.AreaId.Should().Be(1, "the area of the host molecule, read after fmol passed the gate");
        query.PreferredMoleculeId.Should().Be(2);
        query.Chores.Should().BeNull();
    }

    [Fact]
    public async Task Chores_ThePathBinds_CjtZeroIsAValue_AndANegativeCjtIsAbsent()
    {
        _kit.Allow([1], AllDesks);

        var path = (await QueryOfAsync("tab=chores&area=1&cjt=0&cmol=1&cdesk=10")).Chores;
        var negative = (await QueryOfAsync("tab=chores&area=1&cjt=-5")).Chores;
        var emptyPath = (await QueryOfAsync("tab=chores&area=1")).Chores;

        path.Should().Be(new ChoresPath(0, 1, 10), "cjt=0 is No job type, not 'no cjt'");
        negative.Should().BeNull("a negative job type id is treated as absent");
        emptyPath.Should().BeNull();
    }

    [Fact]
    public async Task Chores_Access_IsTheGrantedMoleculesAndDesksOfTheViewedAreaOnly()
    {
        _kit.Allow([1, 3], AllDesks, [1, 2]);

        var access = await AccessOfAsync("tab=chores&area=1");

        access.DrillableMoleculeIds.Should().BeEquivalentTo(Ids1, "molecule 3 belongs to another area");
        access.DrillableCompanyIds.Should().BeEquivalentTo(Ids10To50, "the granted desks of the area's molecules, minus the HQ and the seeded test desk");
        access.AllPeopleVisible.Should().BeFalse();
    }

    [Fact]
    public async Task Chores_ThePreferredStartMolecule_IsSentOnlyWhenTheRequestHasNoPath_AndOnlyWhenDrillable()
    {
        _kit.Allow([1, 3], AllDesks, [1, 2]);

        (await QueryOfAsync("tab=chores&area=1&fmol=1")).PreferredMoleculeId.Should().Be(1);
        (await QueryOfAsync("tab=chores&area=1&fmol=1&cjt=1&cmol=1")).PreferredMoleculeId.Should().BeNull("a request that names its path is not a start state");
        (await QueryOfAsync("tab=chores&area=1&fmol=3")).PreferredMoleculeId.Should().BeNull("readable but in another area: not drillable here");
    }

    // ---- On-call -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OnCall_AllPeopleVisible_FollowsTheOnCallCalendarsAreas_AndTheDrillableMoleculesAreTheGrantedOnesOfTheArea()
    {
        _kit.Allow([1, 3], AllDesks, [1, 2]);

        var home = await AccessOfAsync("tab=oncall&area=1");
        home.AllPeopleVisible.Should().BeTrue("the On-call calendar shows the viewer their home area (molecule 1, area 1)");
        home.DrillableMoleculeIds.Should().BeEquivalentTo(Ids1);
        home.DrillableCompanyIds.Should().BeEmpty();

        _kit.Calls.Clear();
        var other = await AccessOfAsync("tab=oncall&area=2");
        other.AllPeopleVisible.Should().BeFalse("area 2 is neither the home area nor granted to the On-call calendar");
        other.DrillableMoleculeIds.Should().BeEquivalentTo(Ids3);

        _kit.Calls.Clear();
        _kit.Grants.Setup(g => g.HasGrantAsync(Viewer, "ViewAllAreas")).ReturnsAsync(true);
        (await AccessOfAsync("tab=oncall&area=2")).AllPeopleVisible.Should().BeTrue("a ViewAllAreas holder sees every area on the On-call calendar");
    }

    // ---- the fragment and its focus list ----------------------------------------------------------------------------------

    /// <summary>
    /// Review round 1 (M4): when the service throws, the fragment used to answer 200 with an empty view, so the drawer drew an empty table and never
    /// reached its <c>[data-justice-error]</c> state (which only a non-2xx answer triggers). The full page keeps its inline error.
    /// </summary>
    [Fact]
    public async Task Fragment_WhenTheViewCannotBeBuilt_AnswersAServerError_AndThePageKeepsItsInlineError()
    {
        _kit.Allow([1], AllDesks);
        _kit.Fake.Setup(s => s.GetFairnessViewAsync(It.IsAny<FairnessQuery>(), It.IsAny<FairnessAccess>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the builder broke"));

        var fragment = await _kit.FakeModel("handler=Fragment&host=shifts&tab=shifts&mol=1").OnGetFragmentAsync(CancellationToken.None);
        fragment.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().BeGreaterThanOrEqualTo(500);

        var page = _kit.FakeModel("tab=shifts&mol=1");
        (await page.OnGetAsync(CancellationToken.None)).Should().BeOfType<PageResult>();
        page.Error.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Fragment_ReturnsTheSharedPartialForTheDrawer()
    {
        _kit.Allow([1], AllDesks);
        var model = _kit.FakeModel("handler=Fragment&host=shifts&tab=shifts&mol=1");

        var result = await model.OnGetFragmentAsync(CancellationToken.None);

        var partial = result.Should().BeOfType<PartialViewResult>().Subject;
        partial.ViewName.Should().Be("/Pages/Shared/Justice/_JusticeTabs.cshtml");
        var vm = partial.ViewData.Model.Should().BeOfType<JusticeTabsViewModel>().Subject;
        vm.ForDrawer.Should().BeTrue();
        vm.HostKind.Should().Be("shifts");
        vm.Urls.ForDrawer.Should().BeTrue();
        vm.MoleculeOptions.Should().BeEmpty("the drawer has no scope pickers");
    }

    [Fact]
    public async Task Fragment_ChoresDrawer_KeepsFmolInEveryLinkAndForm_EvenAfterTheRequestNamesItsPath()
    {
        // found by the real-browser check: the Custom period link carries cjt / cmol, and the answer to it (and so its Apply form) lost fmol, so the
        // chore focus list of the drawer vanished after the first period change
        _kit.Allow([1, 2], AllDesks);

        var result = await _kit.FakeModel("handler=Fragment&host=chores&tab=chores&area=1&fmol=2&cjt=1&cmol=2&period=custom&from=2026-12-01&to=2026-12-07")
            .OnGetFragmentAsync(CancellationToken.None);

        var vm = result.Should().BeOfType<PartialViewResult>().Subject.ViewData.Model.Should().BeOfType<JusticeTabsViewModel>().Subject;
        vm.Urls.FormFields().Should().Contain(new KeyValuePair<string, string>("fmol", "2"), "the period form is submitted by the drawer script");
        vm.Urls.Period(FairnessPeriodKind.Week).Should().Contain("fmol=2");
        _kit.FocusCalls.Single().HostMolecule.Should().Be(2);
    }

    [Fact]
    public async Task Focus_OnTheHostsOwnTab_UsesTheHostMolecule_AndNeverOnAnotherTab()
    {
        _kit.Allow([1, 2], AllDesks);

        await _kit.FakeModel("handler=Fragment&host=shifts&tab=shifts&mol=1").OnGetFragmentAsync(CancellationToken.None);
        _kit.FocusCalls.Single().HostMolecule.Should().Be(1, "Shifts: the calendar's own molecule");

        _kit.FocusCalls.Clear();
        await _kit.FakeModel("handler=Fragment&host=chores&tab=chores&area=1&fmol=2").OnGetFragmentAsync(CancellationToken.None);
        _kit.FocusCalls.Single().HostMolecule.Should().Be(2, "Chores: fmol, drillable in the area");

        _kit.FocusCalls.Clear();
        await _kit.FakeModel("handler=Fragment&host=onduty&tab=oncall&area=1&fmol=2").OnGetFragmentAsync(CancellationToken.None);
        _kit.FocusCalls.Single().HostMolecule.Should().Be(2, "host=onduty is the On-call tab");

        _kit.FocusCalls.Clear();
        await _kit.FakeModel("handler=Fragment&host=onduty&tab=shifts&mol=1&fmol=2").OnGetFragmentAsync(CancellationToken.None);
        await _kit.FakeModel("handler=Fragment&host=shifts&tab=chores&area=1&fmol=1").OnGetFragmentAsync(CancellationToken.None);
        _kit.FocusCalls.Should().BeEmpty("the list is the host tab's only");
    }

    [Fact]
    public async Task Focus_OnCall_AnFmolOfAnotherArea_ListsNothing_AndSaysTheListIsForTheOwnAreaOnly()
    {
        _kit.Allow([1, 3], AllDesks, [1, 2]);
        var model = _kit.FakeModel("handler=Fragment&host=onduty&tab=oncall&area=1&fmol=3");

        await model.OnGetFragmentAsync(CancellationToken.None);

        _kit.FocusCalls.Should().BeEmpty();
        model.Tabs.Focus.Should().BeEmpty();
        model.Tabs.FocusOwnAreaOnly.Should().BeTrue();
    }

    /// <summary>
    /// Review round 1 (I2), plan 4.8: "when the host molecule is null or its area differs from the viewed area, the on-call list is empty and the partial
    /// shows Justice_Panel_FocusOwnArea". Without a readable <c>fmol</c> the drawer used to render "every on-call day is covered" instead.
    /// </summary>
    [Theory]
    [InlineData("handler=Fragment&host=onduty&tab=oncall&area=1", "no fmol at all")]
    [InlineData("handler=Fragment&host=onduty&tab=oncall&area=1&fmol=9", "an fmol the viewer may not read")]
    public async Task Focus_OnCall_WithoutAReadableHostMolecule_SaysTheListIsForTheOwnAreaOnly_NotThatEveryDayIsCovered(string query, string why)
    {
        _kit.Allow([1, 3], AllDesks, [1, 2]);
        var model = _kit.FakeModel(query);

        await model.OnGetFragmentAsync(CancellationToken.None);

        _kit.FocusCalls.Should().BeEmpty(why);
        model.Tabs.Focus.Should().BeEmpty(why);
        model.Tabs.FocusOwnAreaOnly.Should().BeTrue(why);
    }

    [Fact]
    public async Task Focus_Chores_AnFmolOutsideTheViewedArea_IsNotUsed()
    {
        _kit.Allow([1, 3], AllDesks, [1, 2]);

        await _kit.FakeModel("handler=Fragment&host=chores&tab=chores&area=1&fmol=3").OnGetFragmentAsync(CancellationToken.None);

        _kit.FocusCalls.Should().BeEmpty("molecule 3 is readable but belongs to another area");
    }

    [Fact]
    public async Task TheFullPage_HasNoFocusListAndNoHost_EvenWithTheDrawersParameters()
    {
        _kit.Allow([1], AllDesks);
        var model = _kit.FakeModel("host=shifts&tab=shifts&mol=1&fmol=1");

        (await model.OnGetAsync(CancellationToken.None)).Should().BeOfType<PageResult>();

        model.Tabs.ForDrawer.Should().BeFalse();
        model.Tabs.HostKind.Should().BeNull();
        model.Tabs.Focus.Should().BeEmpty();
        _kit.FocusCalls.Should().BeEmpty();
        model.Tabs.MoleculeOptions.Should().Contain(o => o.Id == 1 && o.Selected);
    }

    [Fact]
    public async Task ScopePickers_MarkTheSelectedMoleculeAndArea()
    {
        _kit.Allow([1, 3], AllDesks, [1, 2]);
        var shifts = _kit.FakeModel("tab=shifts&mol=3");
        var chores = _kit.FakeModel("tab=chores&area=2");

        await shifts.OnGetAsync(CancellationToken.None);
        await chores.OnGetAsync(CancellationToken.None);

        shifts.Tabs.MoleculeOptions.Where(o => o.Selected).Select(o => o.Id).Should().Equal(3);
        chores.Tabs.AreaOptions.Where(o => o.Selected).Select(o => o.Id).Should().Equal(2);
        chores.Tabs.AreaOptions.Select(o => o.Id).Should().BeEquivalentTo(Ids1And2);
    }

    // ---- empty states and the localizer ------------------------------------------------------------------------------------

    [Fact]
    public async Task NoAccessibleMolecule_AndNoQuery_IsAnEmptyPage_NotAForbid_OnEveryTab()
    {
        _kit.AllowNothing();

        foreach (var tab in new[] { "shifts", "chores", "oncall" })
        {
            var model = _kit.FakeModel($"tab={tab}");

            var result = await model.OnGetAsync(CancellationToken.None);

            result.Should().BeOfType<PageResult>(tab);
            model.Tabs.NoScope.Should().BeTrue(tab);
        }
        _kit.Calls.Should().BeEmpty("there is nothing to build");
    }

    [Fact]
    public async Task TheSuccessPath_RunsWithAMockedLocalizer_AndRaisesNoError()
    {
        _kit.Allow([1], AllDesks);
        var model = _kit.RealModel("tab=shifts&mol=1");

        var result = await model.OnGetAsync(CancellationToken.None);

        result.Should().BeOfType<PageResult>();
        model.Error.Should().BeNull();
        model.Tabs.View.Tables.Should().ContainSingle();
        (await _kit.RealModel("handler=Fragment&host=shifts&tab=shifts&mol=1").OnGetFragmentAsync(CancellationToken.None)).Should().BeOfType<PartialViewResult>();
    }
}
