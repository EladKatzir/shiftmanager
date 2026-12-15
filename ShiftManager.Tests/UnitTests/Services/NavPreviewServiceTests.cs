using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using ShiftManager.Authorization;
using ShiftManager.Models;
using ShiftManager.Models.Navigation;
using ShiftManager.Services;
using ShiftManager.Services.Navigation;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-20: "preview as user" of the sidebar rules editor (<see cref="NavPreviewService"/>). The Owner picks a person and sees the
/// sidebar THAT person gets. <c>GrantAuthorizationHandler</c> authorizes the current user, never the principal it is handed, so
/// <c>GetVisibleNavAsync(otherPrincipal)</c> would return the Owner's sidebar; the preview therefore evaluates the target's
/// grants itself, through the same <c>IGrantService.HasGrantAsync(userId, key, GrantScope)</c> the handler calls (nothing in the
/// grant system changes), and runs the same one filter step (<see cref="NavTreeFilter"/>).
///
/// <para><b>The equality test is the contract.</b> The sidebar the target gets as the current user is built here by the REAL
/// <c>IAuthorizationService</c> (real <see cref="GrantPolicyProvider"/> and <see cref="GrantAuthorizationHandler"/>) over a
/// grant service that answers only when it is asked with the target's id AND the scope the handler builds from the target's
/// claims (project, area, molecule, home desk, job type). A preview that asked with another user or another scope would get no
/// grant and differ.</para>
/// </summary>
public sealed class NavPreviewServiceTests : IAsyncLifetime
{
    private const int OwnerId = 1;
    private const int ProjectId = 1;
    private const int AreaId = 2;
    private const int JobTypeId = 7;
    private const int RoleTemplateId = 5;

    private static readonly HashSet<string> TargetGrants = new(StringComparer.Ordinal)
    {
        "ManagerHomeAccess", "EditCompany", "ViewChores", "ManageAnnouncements", "ViewSettings",
    };

    private SidebarRuleWorld _world = null!;
    private AppUser _target = null!;
    private readonly Mock<IGrantService> _grants = new();
    private readonly Mock<IFeatureFlagService> _flags = new();
    private readonly Mock<IHierarchyService> _hierarchy = new();
    private readonly List<(int UserId, string Key, GrantScope Scope)> _grantCalls = new();

    private GrantScope ExpectedScope =>
        new(ProjectId: ProjectId, AreaId: AreaId, MoleculeId: SidebarRuleWorld.MoleculeNorth,
            CompanyId: SidebarRuleWorld.DeskAlhut, JobTypeId: JobTypeId);

    public async Task InitializeAsync()
    {
        _world = await SidebarRuleWorld.CreateAsync();
        _target = await _world.AddUserAsync(SidebarRuleWorld.DeskAlhut, RoleTemplateId, JobTypeId);

        _grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<GrantScope>()))
            .ReturnsAsync((int userId, string key, GrantScope scope) =>
            {
                _grantCalls.Add((userId, key, scope));
                return userId == _target.Id && TargetGrants.Contains(key) && scope == ExpectedScope;
            });

        // Feature flags: on only for exactly (target, target's home desk): the same two values the sidebar passes.
        _flags.Setup(f => f.IsEnabled(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>()))
            .Returns((string _, int? userId, int? companyId) => userId == _target.Id && companyId == SidebarRuleWorld.DeskAlhut);

        _hierarchy.Setup(h => h.GetUserHierarchyContextAsync(It.IsAny<int>()))
            .ReturnsAsync((int userId) => userId == _target.Id ? Context() : null);
    }

    public async Task DisposeAsync() => await _world.DisposeAsync();

    private static UserHierarchyContext Context() => new(
        UserId: 0,
        Path: new HierarchyPath(
            new Project { Id = ProjectId },
            new Area { Id = AreaId },
            new Molecule { Id = SidebarRuleWorld.MoleculeNorth },
            new Company { Id = SidebarRuleWorld.DeskAlhut },
            null),
        JobType: new JobType { Id = JobTypeId },
        IsWorkforce: true,
        IsTech: false);

    private NavPreviewService BuildPreview(ISidebarRuleService? rules = null) =>
        new(_grants.Object, _flags.Object, rules ?? _world.NewService(), _hierarchy.Object, _world.Db);

    /// <summary>The sidebar the target gets when THEY are the signed-in user: real authorization pipeline, their claims.</summary>
    private async Task<IReadOnlyList<NavNode>> SidebarAsCurrentUserAsync()
    {
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(c => c.IsAuthenticated).Returns(true);
        current.SetupGet(c => c.UserId).Returns(_target.Id);
        current.SetupGet(c => c.ProjectId).Returns(ProjectId);
        current.SetupGet(c => c.AreaId).Returns(AreaId);
        current.SetupGet(c => c.MoleculeId).Returns(SidebarRuleWorld.MoleculeNorth);
        current.SetupGet(c => c.CompanyId).Returns(SidebarRuleWorld.DeskAlhut);
        current.SetupGet(c => c.JobTypeId).Returns(JobTypeId);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationPolicyProvider, GrantPolicyProvider>();
        services.AddSingleton<IAuthorizationHandler, GrantAuthorizationHandler>();
        services.AddSingleton(_grants.Object);
        services.AddSingleton(current.Object);
        await using var provider = services.BuildServiceProvider();

        var nav = new NavigationService(
            provider.GetRequiredService<IAuthorizationService>(), _flags.Object, current.Object, _world.NewService());
        return await nav.GetVisibleNavAsync(NavSidebarRenderKit.SignedIn(_target.Id));
    }

    private static List<string> Shape(IEnumerable<NavNode> nodes, int depth = 0)
    {
        var result = new List<string>();
        foreach (var n in nodes)
        {
            result.Add(string.Create(CultureInfo.InvariantCulture, $"{depth}:{n.LocKey}"));
            result.AddRange(Shape(n.ChildNodes, depth + 1));
        }
        return result;
    }

    private static IEnumerable<string> Keys(IEnumerable<NavNode> nodes) => Shape(nodes).Select(s => s[(s.IndexOf(':') + 1)..]);

    [Fact]
    public async Task ThePreview_EqualsTheSidebarTheTargetGetsAsTheCurrentUser()
    {
        var preview = await BuildPreview().PreviewForUserAsync(_target.Id);
        var asCurrentUser = await SidebarAsCurrentUserAsync();

        Shape(preview).Should().Equal(Shape(asCurrentUser));

        // Not vacuous: the target's grants show up, and what they lack (the Owner's pages, the Director tools) does not.
        var keys = Keys(preview).ToList();
        keys.Should().Contain(new[] { "Nav2_Home", "Schedule", "Chores", "Nav2_Approvals", "Nav2_People", "Companies", "Nav_Personal" });
        keys.Should().NotContain(new[] { "Nav2_RoleTemplates", "Nav2_SidebarRules", "Nav2_LockedUsers", "Section_DirectorTools", "OnDuty" });
    }

    [Fact]
    public async Task ARuleHiding_Nav2_People_IsReflected_AndStillEqualsTheSidebarTheTargetGets()
    {
        await _world.AddRuleAsync("Hide people and approvals", RoleTemplateId, null, null, null, "Nav2_People", "Nav2_Approvals");

        var preview = await BuildPreview().PreviewForUserAsync(_target.Id);
        var asCurrentUser = await SidebarAsCurrentUserAsync();

        var keys = Keys(preview).ToList();
        keys.Should().NotContain(new[] { "Nav2_People", "People", "Companies", "Nav2_Approvals" },
            "the rule hides the People hub with everything below it, and Approvals");
        keys.Should().Contain(new[] { "Nav2_Home", "Nav2_Scheduling", "Requests" });
        Shape(preview).Should().Equal(Shape(asCurrentUser));
    }

    [Fact]
    public async Task ARuleForAnotherRoleTemplate_DoesNotChangeThePreview()
    {
        var without = Shape(await BuildPreview().PreviewForUserAsync(_target.Id));
        await _world.AddRuleAsync("Not for them", RoleTemplateId + 1, null, null, null, "Nav2_People", "Nav2_Approvals");

        var with = Shape(await BuildPreview().PreviewForUserAsync(_target.Id));

        with.Should().Equal(without);
    }

    [Fact]
    public async Task TheDeskFilter_UsesTheTargetsHomeDesk_NotTheDeskTheOwnerIsViewing()
    {
        // The Owner looks at desk 1 (the desk switcher); the target lives at desk 2 and a rule is written for desk 2.
        var other = await _world.AddUserAsync(SidebarRuleWorld.DeskTzafona, RoleTemplateId, JobTypeId);
        _world.ViewedDesk = SidebarRuleWorld.DeskAlhut;
        await _world.AddRuleAsync("Tzafona only", null, null, null, SidebarRuleWorld.DeskTzafona, "Nav2_Approvals");
        var allowAll = new Mock<IGrantService>();
        allowAll.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<GrantScope>())).ReturnsAsync(true);
        var hierarchy = new Mock<IHierarchyService>();
        hierarchy.Setup(h => h.GetUserHierarchyContextAsync(It.IsAny<int>())).ReturnsAsync((UserHierarchyContext?)null);
        var preview = new NavPreviewService(allowAll.Object, _flags.Object, _world.NewService(), hierarchy.Object, _world.Db);

        Keys(await preview.PreviewForUserAsync(other.Id)).Should().NotContain("Nav2_Approvals", "the target's home desk is the rule's desk");
        Keys(await preview.PreviewForUserAsync(_target.Id)).Should().Contain("Nav2_Approvals", "a person of another desk is not covered");
    }

    [Fact]
    public async Task APersonWithoutAHierarchyPath_StillGetsAPreview_ScopedToTheirHomeDesk()
    {
        var scopes = new List<GrantScope>();
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<GrantScope>()))
            .ReturnsAsync((int _, string _, GrantScope scope) => { scopes.Add(scope); return false; });
        var hierarchy = new Mock<IHierarchyService>();
        hierarchy.Setup(h => h.GetUserHierarchyContextAsync(It.IsAny<int>())).ReturnsAsync((UserHierarchyContext?)null);
        var preview = new NavPreviewService(grants.Object, _flags.Object, _world.NewService(), hierarchy.Object, _world.Db);

        var tree = await preview.PreviewForUserAsync(_target.Id);

        Keys(tree).Should().Contain("Nav2_Home", "every signed-in person has Home and the null-policy pages");
        var homeDeskOnly = new GrantScope(CompanyId: SidebarRuleWorld.DeskAlhut);
        scopes.Should().NotBeEmpty().And.OnlyContain(s => s == homeDeskOnly);
    }

    [Fact]
    public async Task ThePreview_NeverReadsAnyGrantButTheTargets()
    {
        await BuildPreview().PreviewForUserAsync(_target.Id);

        _grantCalls.Should().NotBeEmpty("the registry has policy nodes to evaluate");
        _grantCalls.Select(c => c.UserId).Distinct().Should().Equal(_target.Id);
        _grantCalls.Should().NotContain(c => c.UserId == OwnerId, "the previewing Owner's grants must never decide what the target is shown");
        _grantCalls.Select(c => c.Scope).Distinct().Should().Equal(ExpectedScope);
        _grantCalls.Select(c => c.Key).Should().Contain("AdminAccess", "the Owner's pages are asked about too: the target just does not hold them");
        _flags.Verify(f => f.IsEnabled(It.IsAny<string>(), It.Is<int?>(u => u != _target.Id), It.IsAny<int?>()), Times.Never);
    }

    [Fact]
    public void ThePreviewService_HasNoDependencyOnTheCallersIdentityOrTheAuthorizationPipeline()
    {
        var parameters = typeof(NavPreviewService).GetConstructors().Single().GetParameters().Select(p => p.ParameterType).ToList();

        parameters.Should().NotContain(typeof(ICurrentUserService));
        parameters.Should().NotContain(typeof(IAuthorizationService));
        parameters.Should().NotContain(typeof(Microsoft.AspNetCore.Http.IHttpContextAccessor));
        typeof(INavPreviewService).GetMethods().Select(m => m.Name).Should().Equal(new[] { "PreviewForUserAsync" }, "the preview has exactly one entry point");
    }

    [Fact]
    public async Task ThePreview_OnlyReads()
    {
        _world.Counter.Reset();

        await BuildPreview().PreviewForUserAsync(_target.Id);

        _world.Db.ChangeTracker.HasChanges().Should().BeFalse();
        _world.Counter.Commands.Should().NotBeEmpty().And.OnlyContain(sql => sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase),
            "a preview is a read: no INSERT, UPDATE or DELETE");
    }

    [Fact]
    public async Task FeatureFlags_AreAskedForTheTargetAndTheirHomeDesk()
    {
        await BuildPreview().PreviewForUserAsync(_target.Id);

        _flags.Verify(f => f.IsEnabled(It.IsAny<string>(), _target.Id, SidebarRuleWorld.DeskAlhut), Times.AtLeastOnce);
    }

    [Fact]
    public async Task HomeAndTheOwnersPages_SurviveEveryRule_ForATargetWhoHoldsThem()
    {
        var ownerLike = new Mock<IGrantService>();
        ownerLike.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<GrantScope>())).ReturnsAsync(true);
        await _world.AddRuleAsync("Everything", null, null, null, null,
            "Nav2_Home", "Nav2_RoleTemplates", "Nav2_SidebarRules", "Nav2_Approvals", "Nav2_Access");
        var preview = new NavPreviewService(ownerLike.Object, _flags.Object, _world.NewService(), _hierarchy.Object, _world.Db);

        var keys = Keys(await preview.PreviewForUserAsync(_target.Id)).ToList();

        keys.Should().Contain(new[] { "Nav2_Home", "Nav2_RoleTemplates", "Nav2_SidebarRules", "Nav2_Access" },
            "the never-hide pages stay, and so does the hub that holds them (it only keeps its protected pages)");
        keys.Should().NotContain("Nav2_Approvals");
        keys.Should().NotContain("Access_Permissions", "the hub's other pages go with the hidden hub key");
    }

    [Fact]
    public async Task AnUnknownUser_GivesAnEmptyPreview_AndAsksNoGrant()
    {
        var tree = await BuildPreview().PreviewForUserAsync(987654);

        tree.Should().BeEmpty();
        _grantCalls.Should().BeEmpty();
    }

    [Fact]
    public void EveryNavigationPolicy_IsNullOrAGrantPolicy_SoThePreviewCanEvaluateIt()
    {
        static IEnumerable<NavNode> All(IEnumerable<NavNode> nodes) => nodes.SelectMany(n => new[] { n }.Concat(All(n.ChildNodes)));

        var policies = All(NavRegistry.Root).Select(n => n.Policy).Where(p => p is not null).Distinct().ToList();

        policies.Should().NotBeEmpty().And.OnlyContain(p => p!.StartsWith("Grant:", StringComparison.Ordinal),
            "the preview can evaluate only Grant:<key> policies for another person; a new kind of policy needs a preview rule");
    }
}
