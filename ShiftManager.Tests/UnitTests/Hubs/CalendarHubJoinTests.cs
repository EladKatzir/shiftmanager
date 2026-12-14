using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Hubs;

/// <summary>
/// FND-05 (DEF-HUB, 05 §10, NT-70): <see cref="CalendarHub.JoinCalendarGroup"/> over the REAL SQLite
/// <see cref="CalendarAnnotationWorld"/> with the real tenant resolver (switcher-aware), grant service and scope
/// resolver.
/// <list type="bullet">
/// <item>Switch ON: a join follows the calendar's VIEW rules — a member switched to another desk joins that desk's
/// Overview, an Assigner a sibling molecule's Chores, an AreaAdmin a sibling molecule's Shifts; a Project-2 listener
/// (or an Owner with grants in both Projects, from a Project-1 desk) joins nothing of the other Project; a group name
/// is parsed strictly and never trusted.</item>
/// <item>Switch OFF: the legacy claim-desk results, unchanged (characterized against the untouched legacy branch).</item>
/// </list>
/// </summary>
public sealed class CalendarHubJoinTests : IAsyncLifetime
{
    /// <summary>An AreaAdmin (role template 10) of Area 1, home Desk1 (Molecule 1).</summary>
    private const int AreaAdmin = 90;

    private W _world = null!;

    public async Task InitializeAsync()
    {
        _world = W.Create();
        await _world.SeedPersonasAsync();
        _world.Db.Users.Add(new AppUser
        {
            Id = AreaAdmin,
            CompanyId = W.Desk1,
            Email = "u90@fnd05.test",
            DisplayName = "Area Admin",
            IsActive = true,
            DoesShifts = true,
            DoesChores = true,
            AccountType = AccountType.Standard,
            JobTypeId = W.Alhut,
            Role = UserRole.AreaAdmin,
            Rank = MilitaryRank.Seren,
            RoleTemplateId = 10
        });
        await _world.Db.SaveChangesAsync();
        var grants = new GrantService(_world.Db, new HierarchyService(_world.Db), Mock.Of<IAuditLogService>());
        await grants.ApplyAutoGrantsAsync(AreaAdmin, 10, new GrantScope(
            ProjectId: W.Project1, AreaId: W.Area1, MoleculeId: W.Molecule1, CompanyId: W.Desk1, JobTypeId: W.Alhut));
        _world.Db.ChangeTracker.Clear();
        // PMil is switchable to Desk2 as well (the brief's "mil1 switched to desk 2").
        _world.AddMembership(W.PMil, W.Desk2);
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    private async Task<bool> JoinAsync(int userId, string group, bool switchOn, int? switchedDesk = null)
    {
        using var caller = _world.As(userId, switchedDesk);
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(switchOn);
        var rateLimiter = new Mock<IRateLimitingService>();
        rateLimiter.Setup(r => r.IsAllowed(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>())).Returns(true);
        var context = new Mock<HubCallerContext>();
        context.SetupGet(c => c.User).Returns(caller.Http.User);
        context.SetupGet(c => c.ConnectionId).Returns("conn-" + userId.ToString(CultureInfo.InvariantCulture));
        var joined = new List<string>();
        var groups = new Mock<IGroupManager>();
        groups.Setup(g => g.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, name, _) => joined.Add(name))
            .Returns(Task.CompletedTask);

        using var hub = new CalendarHub(NullLogger<CalendarHub>.Instance, caller.Db, rateLimiter.Object, caller.Grants,
            feature.Object, W.Resolver(caller), caller.Tenant, new HttpContextAccessor { HttpContext = caller.Http })
        {
            Context = context.Object,
            Groups = groups.Object
        };

        await hub.JoinCalendarGroup(group);
        joined.Should().BeSubsetOf(new[] { group }, "the hub joins exactly the requested group or nothing");
        return joined.Count == 1;
    }

    /// <summary>A switch-on join over a long-polling-like invocation: the accessor carries NO HttpContext (the
    /// invocation does not run in the request's flow); the connection's own HttpContext is offered (or not) through
    /// <c>Context.GetHttpContext()</c>.</summary>
    private async Task<bool> JoinWithoutAmbientHttpContextAsync(int userId, string group, int? switchedDesk,
        bool connectionHasHttpContext)
    {
        using var caller = _world.As(userId, switchedDesk);
        var accessor = new HttpContextAccessor();
        var tenant = new TenantResolver(accessor);
        var resolver = W.Resolver(caller);
        accessor.HttpContext = null; // clears the ambient context the world's caller set for this flow
        accessor.HttpContext.Should().BeNull();

        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(true);
        var rateLimiter = new Mock<IRateLimitingService>();
        rateLimiter.Setup(r => r.IsAllowed(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>())).Returns(true);
        var features = new FeatureCollection();
        if (connectionHasHttpContext)
            features.Set<IHttpContextFeature>(new ConnectionHttpContext { HttpContext = caller.Http });
        var context = new Mock<HubCallerContext>();
        context.SetupGet(c => c.User).Returns(caller.Http.User);
        context.SetupGet(c => c.ConnectionId).Returns("lp-" + userId.ToString(CultureInfo.InvariantCulture));
        context.SetupGet(c => c.Features).Returns(features);
        var joined = new List<string>();
        var groups = new Mock<IGroupManager>();
        groups.Setup(g => g.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, name, _) => joined.Add(name))
            .Returns(Task.CompletedTask);

        using var hub = new CalendarHub(NullLogger<CalendarHub>.Instance, caller.Db, rateLimiter.Object, caller.Grants,
            feature.Object, resolver, tenant, accessor)
        {
            Context = context.Object,
            Groups = groups.Object
        };

        await hub.JoinCalendarGroup(group);
        return joined.Count == 1;
    }

    private sealed class ConnectionHttpContext : IHttpContextFeature
    {
        public HttpContext? HttpContext { get; set; }
    }

    [Fact]
    public async Task On_ALongPollingInvocation_UsesTheConnectionsHttpContext_ForTheSwitchedDesk()
    {
        // Only the switched desk (Desk3, Molecule 2) makes shifts-2-1 viewable for PMil: a join that succeeds proves the
        // connection's HttpContext (and its switcher cookie) reached the tenant resolver.
        (await JoinWithoutAmbientHttpContextAsync(W.PMil, "shifts-2-1", W.Desk3, connectionHasHttpContext: true))
            .Should().BeTrue();
    }

    [Fact]
    public async Task On_NoHttpContextAnywhere_TheJoinIsRefused()
    {
        (await JoinWithoutAmbientHttpContextAsync(W.PEmployee, "shifts-1-1", null, connectionHasHttpContext: false))
            .Should().BeFalse("no active desk can be established: fail closed");
    }

    // ---- switch ON: the view rules ----------------------------------------------------------------------------------

    [Fact]
    public async Task On_AMemberSwitchedToDesk2_JoinsOverview2_AndNoLongerTheirHomeDesksOverview()
    {
        (await JoinAsync(W.PMil, "overview-2", switchOn: true, switchedDesk: W.Desk2)).Should().BeTrue();
        (await JoinAsync(W.PMil, "overview-1", switchOn: true, switchedDesk: W.Desk2)).Should().BeFalse(
            "the Overview page renders the active desk only");
    }

    [Fact]
    public async Task On_AMemberSwitchedToAnotherMolecule_JoinsThatMoleculesShifts()
    {
        (await JoinAsync(W.PMil, "shifts-2-1", switchOn: true, switchedDesk: W.Desk3)).Should().BeTrue();
    }

    [Fact]
    public async Task On_AnAssigner_JoinsASiblingMoleculesChores()
    {
        (await JoinAsync(W.PAssigner, "chores-2", switchOn: true)).Should().BeTrue();
    }

    [Fact]
    public async Task On_AnAreaAdmin_JoinsASiblingMoleculesShifts()
    {
        (await JoinAsync(AreaAdmin, "shifts-2-1", switchOn: true)).Should().BeTrue();
    }

    [Fact]
    public async Task On_AnEmployee_StillJoinsTheirOwnCalendars()
    {
        (await JoinAsync(W.PEmployee, "overview-1", switchOn: true)).Should().BeTrue();
        (await JoinAsync(W.PEmployee, "shifts-1-1", switchOn: true)).Should().BeTrue();
        (await JoinAsync(W.PEmployee, "chores-1", switchOn: true)).Should().BeTrue();
        (await JoinAsync(W.PEmployee, "oncall-1", switchOn: true)).Should().BeTrue();
    }

    [Fact]
    public async Task On_TheTechCalendarsGroup_UsesJobType0()
    {
        (await JoinAsync(W.PTechEmployee, "shifts-6-0", switchOn: true)).Should().BeTrue();
    }

    [Theory]
    [InlineData("shifts-1-1")]
    [InlineData("chores-1")]
    [InlineData("oncall-1")]
    [InlineData("overview-1")]
    public async Task On_AProject2Listener_JoinsNoProject1Group(string group)
    {
        (await JoinAsync(W.PP2Manager, group, switchOn: true)).Should().BeFalse();
        (await JoinAsync(W.P2User, group, switchOn: true)).Should().BeFalse();
    }

    [Theory]
    [InlineData("shifts-4-3")]
    [InlineData("chores-4")]
    [InlineData("oncall-3")]
    [InlineData("overview-4")]
    public async Task On_AnOwnerWithGrantsInBothProjects_FromAProject1Desk_JoinsNoProject2Group(string group)
    {
        (await JoinAsync(W.Owner, group, switchOn: true)).Should().BeFalse();
    }

    [Fact]
    public async Task On_ATeamProjection_IsNotAnOverviewJoin()
    {
        // POtherDeskDirector (active Desk2) can open Desk1 on Team: that is the team-1 group (CalendarHubTeamJoinTests), never an overview-1 join.
        (await JoinAsync(W.POtherDeskDirector, "overview-1", switchOn: true)).Should().BeFalse();
    }

    [Fact]
    public async Task On_AnotherMoleculesAdmin_JoinsNeitherShiftsNorChoresOfMolecule1()
    {
        (await JoinAsync(W.POtherMoleculeAdmin, "shifts-1-1", switchOn: true)).Should().BeFalse();
        (await JoinAsync(W.POtherMoleculeAdmin, "chores-1", switchOn: true)).Should().BeFalse();
        (await JoinAsync(W.POtherMoleculeAdmin, "overview-1", switchOn: true)).Should().BeFalse();
    }

    [Theory]
    [InlineData("shifts-01-1")]
    [InlineData("shifts-1-01")]
    [InlineData("shifts-1")]
    [InlineData("shifts-1-1-1")]
    [InlineData("overview-1-")]
    [InlineData("overview-01")]
    [InlineData("Overview-1")]
    [InlineData("chores-1 ")]
    [InlineData(" chores-1")]
    [InlineData("oncall-x")]
    [InlineData("oncall-0")]
    [InlineData("notes-1")]
    [InlineData("overview-99999999999")]
    [InlineData("")]
    public async Task On_ANonCanonicalGroupName_IsRefused(string group)
    {
        (await JoinAsync(W.PEmployee, group, switchOn: true)).Should().BeFalse();
    }

    [Fact]
    public async Task On_AnInactiveOrUnknownMolecule_IsRefused()
    {
        (await JoinAsync(W.POwner, "shifts-8-1", switchOn: true)).Should().BeFalse();
        (await JoinAsync(W.POwner, "shifts-999-1", switchOn: true)).Should().BeFalse();
    }

    // ---- switch OFF: legacy results unchanged ------------------------------------------------------------------------

    [Theory]
    // persona, group, switched desk, legacy result
    [InlineData(W.PEmployee, "overview-1", null, true)]
    [InlineData(W.PEmployee, "shifts-1-1", null, true)]
    [InlineData(W.PEmployee, "chores-1", null, true)]
    [InlineData(W.PEmployee, "oncall-1", null, true)]
    [InlineData(W.PMil, "overview-2", W.Desk2, false)]          // the claim desk decides: the switched member gets nothing
    [InlineData(W.PMil, "overview-1", W.Desk2, true)]
    [InlineData(W.PMil, "shifts-2-1", W.Desk3, false)]
    [InlineData(W.PAssigner, "chores-2", null, false)]          // no events for an Assigner on a sibling molecule
    [InlineData(AreaAdmin, "shifts-2-1", null, true)]           // the AreaAdmin template carries DirectorHubAccess area-wide (RoleTemplateSeed G(10, 113, ETA))
    [InlineData(W.PP2Manager, "shifts-1-1", null, false)]
    [InlineData(W.PP2Manager, "overview-1", null, false)]
    [InlineData(W.POtherDeskDirector, "overview-1", null, false)]
    [InlineData(W.PBRDirector, "shifts-1-1", null, true)]
    [InlineData(W.PBRDirector, "shifts-2-1", null, false)]      // its DirectorHubAccess is SameAsRole (desk-scoped): no sibling molecule
    [InlineData(W.PEmployee, "overview-01", null, true)]        // legacy int.TryParse accepts a leading zero
    [InlineData(W.PEmployee, "shifts-1-01", null, true)]        // legacy parsing accepts this spelling
    [InlineData(W.PEmployee, "team-1", null, false)]            // FX-2 round 3: the Team group exists with the switch on only
    [InlineData(W.POtherDeskDirector, "team-1", null, false)]
    public async Task Off_LegacyJoinResultsAreUnchanged(int persona, string group, int? switchedDesk, bool expected)
    {
        (await JoinAsync(persona, group, switchOn: false, switchedDesk)).Should().Be(expected);
    }
}
