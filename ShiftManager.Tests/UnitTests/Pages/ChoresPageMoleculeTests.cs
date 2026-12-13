using FluentAssertions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Tests.Helpers;
using Xunit;
using ChoresModel = ShiftManager.Pages.Calendar.ChoresModel;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// CH-01 / R93 (ALWAYS ON, no feature switch): the Chores page takes "the caller's own molecule" from the ACTIVE desk
/// (<c>ITenantResolver.GetCurrentTenantId()</c>: the Owner selector, a multi-desk member's validated switcher cookie,
/// else the home desk), as the annotation scope resolver does (05 §3), and no longer from the login claim. Before, a
/// member who had switched to a desk of another molecule still got the home molecule's Chores calendar - with annotation
/// scope <c>chores:{home}</c>, which the resolver refuses for them.
///
/// <para>What must hold for every persona, switched or not: the page shows a molecule only if the caller holds
/// ViewChores or AssignChores for it or it is the active desk's molecule, and every row is a person of that
/// molecule's desks. A switcher cookie that the login claims do not back changes nothing.</para>
///
/// <para>Real SQLite (<see cref="CalendarAnnotationWorld"/>), the real <c>TenantResolver</c> and <c>GrantService</c>;
/// the page model is built by constructor injection (<see cref="ChoresPageHarness"/>).</para>
/// </summary>
public sealed class ChoresPageMoleculeTests : IDisposable
{
    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    private async Task<ChoresModel> OpenAsync(W.Caller caller, int? asksFor = null)
    {
        var model = ChoresPageHarness.Model(caller);
        model.MoleculeId = asksFor;
        (await model.OnGetAsync()).Should().BeOfType<PageResult>();
        return model;
    }

    private static int[] Offered(ChoresModel model) => model.AvailableMolecules.Select(m => m.Id).Order().ToArray();

    // ---- home desk only -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AHomeDeskCaller_GetsTheHomeMolecule_AsBefore()
    {
        using var caller = _world.As(W.Employee);

        var model = await OpenAsync(caller);

        model.MoleculeId.Should().Be(W.Molecule1);
        Offered(model).Should().Equal(W.Molecule1);
        model.Users.Select(u => u.Id).Should().Contain(new[] { W.Alice, W.Bob }).And.NotContain(W.Dan);
    }

    [Theory]
    [InlineData(W.Molecule2)]
    [InlineData(W.Molecule4)]
    [InlineData(W.Molecule7NoJobTypes)]
    [InlineData(W.Molecule8Inactive)]
    [InlineData(9999)]
    public async Task AHomeDeskCaller_AskingForAMoleculeTheyHaveNoAccessTo_GetsTheirOwn(int asksFor)
    {
        using var caller = _world.As(W.Employee);

        var model = await OpenAsync(caller, asksFor);

        model.MoleculeId.Should().Be(W.Molecule1);
        Offered(model).Should().Equal(W.Molecule1);
    }

    // ---- a member of two desks ------------------------------------------------------------------------------------------

    [Fact]
    public async Task AMultiDeskMember_WhoDidNotSwitch_GetsTheHomeMolecule()
    {
        using var caller = _world.As(W.MultiDesk);

        var model = await OpenAsync(caller);

        model.MoleculeId.Should().Be(W.Molecule1);
        Offered(model).Should().Equal(W.Molecule1);
    }

    [Fact]
    public async Task AMemberSwitchedToADeskOfAnotherMolecule_GetsThatDesksMolecule_AndItsPeople()
    {
        using var caller = _world.As(W.MultiDesk, switchedDesk: W.Desk7);

        var model = await OpenAsync(caller);

        model.MoleculeId.Should().Be(W.Molecule7NoJobTypes, "the active desk is Desk7, a desk of Molecule 7");
        Offered(model).Should().Equal(W.Molecule7NoJobTypes);
        model.SelectedMolecule!.Id.Should().Be(W.Molecule7NoJobTypes);
        model.Users.Select(u => u.Id).Should().BeEquivalentTo(new[] { W.OnCallEditor, W.AreaChoreViewer },
            "the rows are the chore people of Desk7");
        model.CalendarData.RowOrderContextKey.Should().Be($"chores:{W.Molecule7NoJobTypes}");
    }

    [Fact]
    public async Task AMemberSwitchedAway_NoLongerGetsTheHomeMolecule_WithoutAGrantForIt()
    {
        // The behaviour change of R93, stated: "own molecule" follows the switcher. The home molecule is then reachable
        // only through a ViewChores / AssignChores grant (MultiDesk holds none) - exactly the resolver's rule for chores:{m}.
        using var caller = _world.As(W.MultiDesk, switchedDesk: W.Desk7);

        var model = await OpenAsync(caller, asksFor: W.Molecule1);

        model.MoleculeId.Should().Be(W.Molecule7NoJobTypes);
        model.Users.Select(u => u.Id).Should().NotContain(new[] { W.Alice, W.Bob, W.Employee });
    }

    [Fact]
    public async Task ASwitchedMember_WithAGrantForTheHomeMolecule_KeepsItInTheList()
    {
        _world.Grant(W.MultiDesk, "ViewChores", moleculeId: W.Molecule1);
        using var caller = _world.As(W.MultiDesk, switchedDesk: W.Desk7);

        var byDefault = await OpenAsync(caller);
        var asked = await OpenAsync(caller, asksFor: W.Molecule1);

        byDefault.MoleculeId.Should().Be(W.Molecule7NoJobTypes);
        Offered(byDefault).Should().Equal(W.Molecule1, W.Molecule7NoJobTypes);
        asked.MoleculeId.Should().Be(W.Molecule1);
    }

    [Fact]
    public async Task AMilAccount_SwitchedToItsSecondDesk_GetsThatDesksMolecule()
    {
        await _world.SeedPersonasAsync();
        // One request at a time: the fixture's HttpContextAccessor is process-wide, the caller made last is "the request".
        using (var home = _world.As(W.PMil))
            (await OpenAsync(home)).MoleculeId.Should().Be(W.Molecule1);

        using var switched = _world.As(W.PMil, switchedDesk: W.Desk3);
        var model = await OpenAsync(switched);

        model.MoleculeId.Should().Be(W.Molecule2, "Desk3 is a desk of Molecule 2");
        model.Users.Select(u => u.Id).Should().Contain(W.Dan).And.NotContain(new[] { W.Alice, W.Bob });
    }

    // ---- a switcher cookie nobody backed ----------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Desk3)]
    [InlineData(W.Desk4)]
    [InlineData(W.Desk7)]
    public async Task ASwitcherCookie_WithoutTheMembershipClaim_ChangesNothing(int forgedDesk)
    {
        using var caller = _world.As(W.Employee);
        caller.Http.Request.Headers["Cookie"] = $"member_selected_company={forgedDesk}";

        var model = await OpenAsync(caller);

        model.MoleculeId.Should().Be(W.Molecule1);
        Offered(model).Should().Equal(W.Molecule1);
    }

    // ---- no access ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Molecule1)]
    [InlineData(W.Molecule2)]
    [InlineData(W.Molecule7NoJobTypes)]
    public async Task ACallerOfAnotherProject_NeverGetsAMoleculeOfThisOne(int asksFor)
    {
        using var caller = _world.As(W.P2User);

        var model = await OpenAsync(caller, asksFor);

        model.MoleculeId.Should().Be(W.Molecule4);
        Offered(model).Should().Equal(W.Molecule4);
        model.Users.Select(u => u.Id).Should().NotContain(new[] { W.Alice, W.Bob, W.Dan });
    }

    // ---- grants and the Owner selector ---------------------------------------------------------------------------------------

    [Fact]
    public async Task AGrantHolder_KeepsTheGrantedMolecule_BesideTheActiveDesksOwn()
    {
        using var caller = _world.As(W.ChoreAssigner); // AssignChores at Molecule 2, home Desk1

        var byDefault = await OpenAsync(caller);
        var asked = await OpenAsync(caller, asksFor: W.Molecule2);

        byDefault.MoleculeId.Should().Be(W.Molecule1);
        Offered(byDefault).Should().Equal(W.Molecule1, W.Molecule2);
        asked.MoleculeId.Should().Be(W.Molecule2);
        asked.CanEdit.Should().BeTrue();
    }

    [Fact]
    public async Task TheOwner_WithADeskSelected_StartsOnThatDesksMolecule()
    {
        using (var home = _world.As(W.Owner))
            (await OpenAsync(home)).MoleculeId.Should().Be(W.Molecule1);

        using var selected = _world.As(W.Owner, switchedDesk: W.Desk4);
        (await OpenAsync(selected)).MoleculeId.Should().Be(W.Molecule4);
    }

    // ---- the rule, for everyone -------------------------------------------------------------------------------------------------

    public static TheoryData<int, int?, int?> Requests()
    {
        var data = new TheoryData<int, int?, int?>();
        var callers = new (int User, int? Switched)[]
        {
            (W.Employee, null), (W.MultiDesk, null), (W.MultiDesk, W.Desk7), (W.ChoreAssigner, null),
            (W.AreaChoreViewer, null), (W.P2User, null), (W.Owner, null), (W.Owner, W.Desk4), (W.Lead, null)
        };
        foreach (var (user, switched) in callers)
        {
            foreach (var asks in new int?[] { null, W.Molecule1, W.Molecule2, W.Molecule4, W.Molecule6Tech, W.Molecule7NoJobTypes })
                data.Add(user, switched, asks);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task ThePage_ShowsOnlyAMoleculeTheCallerMayView_AndOnlyItsPeople(int userId, int? switchedDesk, int? asksFor)
    {
        using var caller = _world.As(userId, switchedDesk);
        var activeDesk = caller.Tenant.GetCurrentTenantId();
        // SECURITY-AUDITED: SAFE - test oracle; reads the fixture's desks whatever the caller's tenant filter.
        var desks = await _world.Db.Companies.IgnoreQueryFilters().AsNoTracking()
            .Select(c => new { c.Id, c.MoleculeId }).ToListAsync();
        var allowed = new HashSet<int>(await caller.Grants.GetAccessibleMoleculeIdsForGrantAsync(userId, "ViewChores"));
        allowed.UnionWith(await caller.Grants.GetAccessibleMoleculeIdsForGrantAsync(userId, "AssignChores"));
        allowed.Add(desks.Single(d => d.Id == activeDesk).MoleculeId!.Value);

        var model = await OpenAsync(caller, asksFor);

        model.MoleculeId.Should().NotBeNull();
        allowed.Should().Contain(model.MoleculeId!.Value);
        Offered(model).Should().BeSubsetOf(allowed);
        if (asksFor is int asked && allowed.Contains(asked))
            model.MoleculeId.Should().Be(asked, "a molecule the caller may view is shown when asked for");
        var desksOfTheMolecule = desks.Where(d => d.MoleculeId == model.MoleculeId).Select(d => d.Id).ToHashSet();
        model.Users.Should().OnlyContain(u => desksOfTheMolecule.Contains(u.CompanyId));
    }
}
