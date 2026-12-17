using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ShiftManager.Models;
using ShiftManager.Pages.Admin;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.Services.Justice;
using K = ShiftManager.Tests.Helpers.JusticeRenderKit;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B5, plan 10 sections 6.2 / 7.7 (L6, written FIRST): what the Justice page must refuse and what it must not show. A 403 case asserts the
/// <see cref="ForbidResult"/> AND that the service never built a view (an empty 403 body proves nothing); a 200 case that hides something asserts on
/// the RENDERED HTML and the CSV text. One resolver serves the page, the fragment and the CSV, so the same request is run through all three.
///
/// World: molecule 1 (desks S 10, L 20, Z 30, HQ 99, seeded test desk 98 with the G3 shifts of December 2026) and molecule 2 (desk 50), one area.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class AnalyticsAuthorizationNegativeTests : IDisposable
{
    private const int Molecule = 1;
    private const int OtherMolecule = 2;
    private const int OtherDesk = 50;

    private static readonly int[] AllDesks = [10, 20, 30, 50, 98, 99];

    private readonly RazorPartialRenderer _renderer;
    private readonly AnalyticsPageKit _kit = new();

    public AnalyticsAuthorizationNegativeTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public void Dispose() => _kit.Dispose();

    private void Golden()
    {
        _kit.World.Golden3();
        _kit.World.Hierarchy(OtherMolecule, name: "Other M");
        _kit.World.Desk(OtherDesk, "Other desk", OtherMolecule);
        _kit.World.User(5001, OtherDesk, "Other person");
        _kit.World.Save();
    }

    private static void ForbiddenAndNothingBuilt(IActionResult result, AnalyticsPageKit kit)
    {
        result.Should().BeOfType<ForbidResult>();
        kit.Calls.Should().BeEmpty("a refused request must not read a single figure");
        kit.Fake.Verify(s => s.GetFairnessViewAsync(It.IsAny<FairnessQuery>(), It.IsAny<FairnessAccess>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- grant and molecule ---------------------------------------------------------------------------------------------

    [Fact]
    public void ThePage_CarriesTheViewJusticeTablePolicy_ThatTheFragmentAndTheCsvShare()
    {
        var policy = typeof(AnalyticsModel).GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>().Single();
        policy.Policy.Should().Be("Grant:ViewJusticeTable");
        typeof(AnalyticsModel).GetMethod("OnGetFragmentAsync").Should().NotBeNull("the drawer fragment sits on the same page model, so the same policy");
        typeof(AnalyticsModel).GetMethod("OnGetExportCsvAsync").Should().NotBeNull();
    }

    [Theory]
    [InlineData("page")]
    [InlineData("fragment")]
    [InlineData("csv")]
    public async Task AViewerWithNoJusticeScope_IsForbidden_WhenTheRequestNamesAMolecule(string handler)
    {
        Golden();
        _kit.AllowNothing();

        var result = await AnalyticsPageKit.RunAsync(_kit.FakeModel($"tab=shifts&mol={Molecule}"), handler);

        ForbiddenAndNothingBuilt(result, _kit);
    }

    [Theory]
    [InlineData("page")]
    [InlineData("fragment")]
    [InlineData("csv")]
    public async Task ShiftsMolecule_OutsideTheViewersMolecules_IsForbidden(string handler)
    {
        Golden();
        _kit.Allow([Molecule], AllDesks);

        var result = await AnalyticsPageKit.RunAsync(_kit.FakeModel($"tab=shifts&mol={OtherMolecule}"), handler);

        ForbiddenAndNothingBuilt(result, _kit);
    }

    [Fact]
    public async Task AForbiddenMolecule_IsForbidden_WhateverTheCompareDates()
    {
        Golden();
        _kit.Allow([Molecule], AllDesks);

        foreach (var handler in AnalyticsPageKit.Handlers)
        {
            var custom = await AnalyticsPageKit.RunAsync(_kit.FakeModel($"tab=shifts&mol={OtherMolecule}&cmp=custom&cmpFrom=2026-11-01&cmpTo=2026-11-30"), handler);
            var previous = await AnalyticsPageKit.RunAsync(_kit.FakeModel($"tab=shifts&mol={OtherMolecule}&cmp=prev"), handler);
            var oldLink = await AnalyticsPageKit.RunAsync(_kit.FakeModel($"mol={OtherMolecule}&cmpFrom=2026-11-01&cmpTo=2026-11-30"), handler);

            custom.Should().BeOfType<ForbidResult>(handler);
            previous.Should().BeOfType<ForbidResult>(handler);
            oldLink.Should().BeOfType<ForbidResult>(handler);
        }
        _kit.Calls.Should().BeEmpty();
    }

    // ---- Shifts, Desks mode ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(OtherDesk, "a desk of another molecule")]
    [InlineData(99, "the headquarters desk")]
    [InlineData(98, "a seeded test desk")]
    public async Task ADeskThatIsNotACountedDeskOfTheMolecule_IsForbidden_EvenWithEveryDeskGranted(int desk, string why)
    {
        Golden();
        _kit.Allow([Molecule], AllDesks);

        var result = await _kit.FakeModel($"tab=shifts&mol={Molecule}&rows=people&desk={desk}").OnGetAsync(CancellationToken.None);

        ForbiddenAndNothingBuilt(result, _kit);
        why.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("page")]
    [InlineData("fragment")]
    [InlineData("csv")]
    public async Task ADeskOutsideDrillableCompanyIds_IsForbidden_OnThePageTheFragmentAndTheCsv(string handler)
    {
        Golden();
        _kit.Allow([Molecule], [10]);       // a hand-made grant on desk S only

        var result = await AnalyticsPageKit.RunAsync(_kit.FakeModel($"tab=shifts&mol={Molecule}&rows=people&desk=20"), handler);

        ForbiddenAndNothingBuilt(result, _kit);
    }

    [Fact]
    public async Task ADeskDrill_IsForbidden_WithAndWithoutCompare_ForTheDeskScopedViewer()
    {
        Golden();
        _kit.Allow([Molecule], [10]);

        foreach (var handler in AnalyticsPageKit.Handlers)
        {
            foreach (var compare in new[] { "", "&cmp=prev", "&cmp=custom&cmpFrom=2026-11-01&cmpTo=2026-11-30" })
            {
                var result = await AnalyticsPageKit.RunAsync(_kit.FakeModel($"tab=shifts&mol={Molecule}&rows=people&desk=20{compare}"), handler);
                result.Should().BeOfType<ForbidResult>($"{handler} {compare}");
            }
        }
        _kit.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task CompareCannotWiden_TheRowSetIsTheSame_AndTheLockedDeskStaysLocked()
    {
        Golden();
        _kit.World.GoldenThen();
        _kit.Allow([Molecule], [10]);

        var plain = _kit.RealModel($"tab=shifts&mol={Molecule}&rows=desks");
        var previous = _kit.RealModel($"tab=shifts&mol={Molecule}&rows=desks&cmp=prev");
        var custom = _kit.RealModel($"tab=shifts&mol={Molecule}&rows=desks&cmp=custom&cmpFrom=2026-11-01&cmpTo=2026-11-30");
        foreach (var model in new[] { plain, previous, custom }) (await model.OnGetAsync(CancellationToken.None)).Should().BeOfType<Microsoft.AspNetCore.Mvc.RazorPages.PageResult>();

        string[] DomIds(AnalyticsModel m) => m.Tabs.View.Tables[0].Rows.Select(r => r.DomId).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        DomIds(previous).Should().Equal(DomIds(plain));
        DomIds(custom).Should().Equal(DomIds(plain));
        foreach (var model in new[] { plain, previous, custom })
        {
            var locked = model.Tabs.View.Tables[0].Rows.Single(r => r.DomId == "d20");
            locked.IsLocked.Should().BeTrue("desk L is outside DrillableCompanyIds in every variant");
            locked.IsDrillable.Should().BeFalse();
            model.Tabs.View.Tables[0].Rows.Single(r => r.DomId == "d10").IsDrillable.Should().BeTrue();
        }
        previous.Tabs.View.Tables[0].Rows.Single(r => r.DomId == "d20").Then.Should().NotBeNull("compare shows its numbers; it never changes who is locked");
    }

    // ---- the desk-scoped viewer (a hand-made grant on desk S) -----------------------------------------------------------------

    [Fact]
    public async Task DeskScopedViewer_DesksMode_ShowsLWithItsNumbersLockedAndNamesNoLPerson_InHtmlAndCsv()
    {
        Golden();
        _kit.Allow([Molecule], [10]);
        var page = _kit.RealModel($"tab=shifts&mol={Molecule}&rows=desks");
        (await page.OnGetAsync(CancellationToken.None)).Should().BeOfType<Microsoft.AspNetCore.Mvc.RazorPages.PageResult>();
        var html = await K.RenderTabsAsync(_renderer, page.Tabs);

        var row = html.Row("d20");
        row.Exists("a[href]").Should().BeFalse("a locked desk is not a link");
        row.Has("tabindex").Should().BeFalse();
        Rendered.Cell(row, "total").Should().Contain("73");
        html.Html.Should().NotContain("L1<").And.NotContain("L20<").And.NotContain(">L7<", "no person of the locked desk is named in Desks mode");

        var csv = AnalyticsPageKit.CsvOf(await _kit.RealModel($"tab=shifts&mol={Molecule}&rows=desks").OnGetExportCsvAsync(CancellationToken.None));
        var lines = csv.Split(AnalyticsPageKit.LineBreaks, StringSplitOptions.None);
        var header = lines.Single(l => l.StartsWith("Desk,Eligible,", StringComparison.Ordinal));
        header.Should().EndWith(",Locked,Key");
        var locked = lines.Single(l => l.StartsWith("\"L\",", StringComparison.Ordinal));
        locked.Split(',')[^2].Should().Be("Yes", "the L row is exported as its aggregate with Locked = Yes");
        lines.Single(l => l.StartsWith("\"S\",", StringComparison.Ordinal)).Split(',')[^2].Should().Be("No");
        csv.Should().NotContain("\"L1\"").And.NotContain("\"L12\"", "no name of an L person anywhere in the export");
    }

    [Fact]
    public async Task DeskScopedViewer_PeopleMode_StillListsLsPeople_InHtmlAndCsv_TodaysExposureKeptOnPurpose()
    {
        Golden();
        _kit.Allow([Molecule], [10]);
        var page = _kit.RealModel($"tab=shifts&mol={Molecule}&rows=people");
        (await page.OnGetAsync(CancellationToken.None)).Should().BeOfType<Microsoft.AspNetCore.Mvc.RazorPages.PageResult>();
        var html = await K.RenderTabsAsync(_renderer, page.Tabs);

        html.Html.Should().Contain("L1<").And.Contain("L20<", "People mode lists every pool member of the molecule (plan 6.2, section 1 non-goals); a change here must be deliberate");
        var csv = AnalyticsPageKit.CsvOf(await _kit.RealModel($"tab=shifts&mol={Molecule}&rows=people").OnGetExportCsvAsync(CancellationToken.None));
        csv.Should().Contain("\"L1\",").And.Contain("\"L20\",");
    }

    [Fact]
    public async Task BasisCannotWiden_EqualShareChangesNoRowSet()
    {
        Golden();
        _kit.Allow([Molecule], [10]);
        var bySize = _kit.RealModel($"tab=shifts&mol={Molecule}&rows=desks&basis=bysize");
        var equal = _kit.RealModel($"tab=shifts&mol={Molecule}&rows=desks&basis=equalshare");
        await bySize.OnGetAsync(CancellationToken.None);
        await equal.OnGetAsync(CancellationToken.None);

        equal.Tabs.View.Tables[0].Rows.Select(r => r.DomId).Should().Equal(bySize.Tabs.View.Tables[0].Rows.Select(r => r.DomId));
        equal.Tabs.View.Tables[0].Rows.Where(r => r.IsLocked).Select(r => r.DomId).Should().Equal(bySize.Tabs.View.Tables[0].Rows.Where(r => r.IsLocked).Select(r => r.DomId));
    }

    // ---- Chores ---------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("cmol=2", "a sibling molecule")]
    [InlineData("cjt=1&cmol=2", "a sibling molecule below a job type")]
    [InlineData("cjt=1&cmol=1&cdesk=50", "a desk of another molecule")]
    [InlineData("cjt=1&cmol=2&cdesk=50", "a sibling's desk")]
    public async Task Chores_ASiblingMoleculeOrADeskOfAnotherMolecule_IsForbidden_OnEveryHandler(string path, string why)
    {
        Golden();
        _kit.Allow([Molecule], [10, 20, 30]);

        foreach (var handler in AnalyticsPageKit.Handlers)
        {
            var result = await AnalyticsPageKit.RunAsync(_kit.FakeModel($"tab=chores&area=1&{path}"), handler);
            result.Should().BeOfType<ForbidResult>($"{why} ({handler})");
        }
        _kit.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Chores_ADeskTheViewerMayNotDrill_IsForbidden_AndAnOwnOneIsNot()
    {
        Golden();
        _kit.Allow([Molecule], [10]);

        (await _kit.FakeModel("tab=chores&area=1&cjt=1&cmol=1&cdesk=20").OnGetAsync(CancellationToken.None)).Should().BeOfType<ForbidResult>();
        (await _kit.FakeModel("tab=chores&area=1&cjt=1&cmol=1&cdesk=10").OnGetAsync(CancellationToken.None)).Should().BeOfType<Microsoft.AspNetCore.Mvc.RazorPages.PageResult>();
    }

    // ---- On-call --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OnCall_WithoutAllPeopleVisible_NoPoolMemberOfANonDrillableMoleculeIsNamed_InHtmlOrCsv()
    {
        using var world = new OnCallPoolTestWorld();
        var anna = world.User("Anna Visible");                            // desk A1, molecule A
        var ben = world.User("Ben Hidden", OnCallPoolTestWorld.DeskB1);   // molecule B
        var cara = world.User("Cara Hidden", OnCallPoolTestWorld.DeskB1);
        foreach (var person in new[] { anna, ben, cara }) world.Duty(person, new DateOnly(2026, 12, 2), OnCallPoolTestWorld.Utc(2026, 11, 20));
        // the viewer is a real user whose home desk is in ANOTHER area (the On-call calendar offers a user their home area and their granted areas only)
        world.Db.Users.Add(new AppUser { Id = AnalyticsPageKit.ViewerId, CompanyId = OnCallPoolTestWorld.DeskC1, Email = "viewer@test.local", DisplayName = "Viewer", IsActive = true });
        world.Db.SaveChanges();
        _kit.Allow([OnCallPoolTestWorld.MoleculeA], [OnCallPoolTestWorld.DeskA1, OnCallPoolTestWorld.DeskA2]);

        var hidden = _kit.RealModelOn(world.Db, $"tab=oncall&area={OnCallPoolTestWorld.AreaId}");
        (await hidden.OnGetAsync(CancellationToken.None)).Should().BeOfType<Microsoft.AspNetCore.Mvc.RazorPages.PageResult>();
        var html = (await K.RenderTabsAsync(_renderer, hidden.Tabs)).Html;
        html.Should().Contain("Anna Visible").And.Contain("Mol B", "the folded molecule row is named, its people are not");
        html.Should().NotContain("Ben Hidden").And.NotContain("Cara Hidden");
        hidden.Tabs.View.Tables[0].Rows.Should().Contain(r => r.DomId == "m2" && r.IsLocked);

        var csv = AnalyticsPageKit.CsvOf(await _kit.RealModelOn(world.Db, $"tab=oncall&area={OnCallPoolTestWorld.AreaId}").OnGetExportCsvAsync(CancellationToken.None));
        csv.Should().Contain("Anna Visible").And.Contain("Mol B");
        csv.Should().NotContain("Ben Hidden").And.NotContain("Cara Hidden");
        csv.Split('\n').Single(l => l.Contains("Mol B", StringComparison.Ordinal)).Should().Contain("Yes", "the aggregate row says Locked = Yes");

        // control: a ViewAllAreas holder sees the area on the On-call calendar, so everybody is named
        _kit.Grants.Setup(g => g.HasGrantAsync(AnalyticsPageKit.ViewerId, "ViewAllAreas")).ReturnsAsync(true);
        var visible = _kit.RealModelOn(world.Db, $"tab=oncall&area={OnCallPoolTestWorld.AreaId}");
        await visible.OnGetAsync(CancellationToken.None);
        (await K.RenderTabsAsync(_renderer, visible.Tabs)).Html.Should().Contain("Ben Hidden").And.Contain("Cara Hidden");
    }

    // ---- the drawer's focus list -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Drawer_AnFmolOutsideTheGate_GivesNoFocusList_AndLeaksNoError()
    {
        Golden();
        _kit.Allow([Molecule], AllDesks);
        var shifts = _kit.FakeModel($"handler=Fragment&host=shifts&tab=shifts&mol={Molecule}&fmol={OtherMolecule}");
        var chores = _kit.FakeModel($"handler=Fragment&host=chores&tab=chores&area=1&fmol={OtherMolecule}");

        (await shifts.OnGetFragmentAsync(CancellationToken.None)).Should().BeOfType<PartialViewResult>();
        (await chores.OnGetFragmentAsync(CancellationToken.None)).Should().BeOfType<PartialViewResult>();

        _kit.FocusCalls.Should().BeEmpty("an fmol that fails its gate never reaches the focus query");
        shifts.Tabs.Focus.Should().BeEmpty();
        chores.Tabs.Focus.Should().BeEmpty();
        shifts.Error.Should().BeNull();
        chores.Error.Should().BeNull();
        chores.Tabs.Urls.Self().Should().NotContain("fmol=", "the forbidden molecule is not written into any link");
        _kit.Calls.Last().Query.PreferredMoleculeId.Should().BeNull("a Chores start path never descends into a molecule the viewer may not drill");
    }

    [Fact]
    public async Task Drawer_AHostThatIsNotTheTab_GivesNoFocusList()
    {
        Golden();
        _kit.Allow([Molecule], AllDesks);
        var mismatch = _kit.FakeModel($"handler=Fragment&host=chores&tab=shifts&mol={Molecule}&fmol={Molecule}");
        var onduty = _kit.FakeModel($"handler=Fragment&host=onduty&tab=shifts&mol={Molecule}&fmol={Molecule}");

        await mismatch.OnGetFragmentAsync(CancellationToken.None);
        await onduty.OnGetFragmentAsync(CancellationToken.None);

        _kit.FocusCalls.Should().BeEmpty();
        mismatch.Tabs.Focus.Should().BeEmpty();
    }

    // ---- unknown tokens ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task UnknownRowsBasisAndCompareValues_FallBackToTheDefaults_With200()
    {
        Golden();
        _kit.Allow([Molecule], AllDesks);
        var model = _kit.FakeModel($"tab=shifts&mol={Molecule}&rows=zzz&basis=7&cmp=zzz&cmpFrom=2026-11-01&cmpTo=2026-11-30");

        var result = await model.OnGetAsync(CancellationToken.None);

        result.Should().BeOfType<Microsoft.AspNetCore.Mvc.RazorPages.PageResult>();
        var query = _kit.Calls.Single().Query;
        query.Rows.Should().Be(FairnessRowsMode.People);
        query.Basis.Should().Be(FairnessBasis.BySize);
        query.Compare.Should().BeNull("an unknown compare token is no comparison, even with dates present");
    }
}
