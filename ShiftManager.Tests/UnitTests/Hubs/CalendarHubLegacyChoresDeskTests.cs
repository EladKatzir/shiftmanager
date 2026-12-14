using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Hubs;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Hubs;

/// <summary>
/// FX-1 / C35: with the annotation switch OFF the legacy <c>chores-{m}</c> join rule used the LOGIN-CLAIM desk, while the
/// Chores page (R93) shows a switched member the ACTIVE desk's molecule — so the member's live updates never arrived.
/// The legacy rule now also accepts the ACTIVE desk's molecule (membership-validated by the tenant resolver). It stays
/// what it was for everything else: the claim desk's molecule and the DirectorHubAccess fallback are still accepted
/// (nobody loses a join), and no other group type changes (pinned by <c>CalendarHubJoinTests.Off_Legacy...</c>).
/// Real SQLite <see cref="CalendarAnnotationWorld"/>, real tenant resolver, grant service and scope resolver.
/// </summary>
public sealed class CalendarHubLegacyChoresDeskTests : IAsyncLifetime
{
    private W _world = null!;

    public async Task InitializeAsync()
    {
        _world = W.Create();
        await _world.SeedPersonasAsync();
        // PMil may switch to Desk3 (Molecule 2); PGroupUser to Desk2 (Molecule 1, same molecule as home).
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    private async Task<bool> JoinOffAsync(int userId, string group, int? switchedDesk = null)
    {
        using var caller = _world.As(userId, switchedDesk);
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(false);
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
        joined.Should().BeSubsetOf(new[] { group });
        return joined.Count == 1;
    }

    /// <summary>A long-polling-like invocation: the accessor carries NO HttpContext; the connection's own is offered.</summary>
    private async Task<bool> JoinOffWithoutAmbientHttpContextAsync(int userId, string group, int? switchedDesk, bool connectionHasHttpContext)
    {
        using var caller = _world.As(userId, switchedDesk);
        var accessor = new HttpContextAccessor();
        var tenant = new TenantResolver(accessor);
        var resolver = W.Resolver(caller);
        accessor.HttpContext = null;

        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(false);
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
    public async Task ASwitchedMember_JoinsTheActiveDesksChores()
    {
        // PMil: home Desk1 (Molecule 1), switched to Desk3 (Molecule 2). The Chores page shows Molecule 2; the join was refused.
        (await JoinOffAsync(W.PMil, "chores-2", switchedDesk: W.Desk3)).Should().BeTrue();
    }

    [Fact]
    public async Task ASwitchedMember_StillJoinsTheClaimDesksChores_NobodyLosesAJoin()
    {
        (await JoinOffAsync(W.PMil, "chores-1", switchedDesk: W.Desk3)).Should().BeTrue();
    }

    [Fact]
    public async Task ASwitchedMember_JoinsNoOtherMoleculesChores()
    {
        // Desk7 (Molecule 7, Area 2) is where MultiDesk switches; Molecule 2 is neither the active nor the home molecule.
        (await JoinOffAsync(W.MultiDesk, "chores-7", switchedDesk: W.Desk7)).Should().BeTrue();
        (await JoinOffAsync(W.MultiDesk, "chores-2", switchedDesk: W.Desk7)).Should().BeFalse();
        (await JoinOffAsync(W.MultiDesk, "chores-4", switchedDesk: W.Desk7)).Should().BeFalse();
    }

    [Fact]
    public async Task AnOwnerWhoSelectedADesk_JoinsThatDesksChores()
    {
        (await JoinOffAsync(W.Owner, "chores-4", switchedDesk: W.Desk4)).Should().BeTrue();
    }

    [Fact]
    public async Task ANonSwitchedMember_IsUnchanged()
    {
        (await JoinOffAsync(W.PEmployee, "chores-1")).Should().BeTrue();
        (await JoinOffAsync(W.PEmployee, "chores-2")).Should().BeFalse();
        (await JoinOffAsync(W.PAssigner, "chores-2")).Should().BeFalse("no events for an Assigner on a sibling molecule (legacy, pinned)");
        (await JoinOffAsync(W.PP2Manager, "chores-1")).Should().BeFalse();
    }

    [Fact]
    public async Task AForgedSwitcherCookie_NeverOpensAnotherDesksChores()
    {
        // M-5: member_selected_company names a desk the caller is not a member of (no MemberCompanyIds entry): ignored.
        (await ForgedJoinAsync(W.PEmployee, "chores-2", forgedDesk: W.Desk3)).Should().BeFalse();
        (await ForgedJoinAsync(W.PEmployee, "chores-4", forgedDesk: W.Desk4)).Should().BeFalse();
        (await ForgedJoinAsync(W.PEmployee, "chores-1", forgedDesk: W.Desk3)).Should().BeTrue("the login desk's molecule is unchanged");
    }

    private async Task<bool> ForgedJoinAsync(int userId, string group, int forgedDesk)
    {
        using var caller = _world.As(userId);
        caller.Http.Request.Headers["Cookie"] = $"member_selected_company={forgedDesk}";
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(false);
        var rateLimiter = new Mock<IRateLimitingService>();
        rateLimiter.Setup(r => r.IsAllowed(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>())).Returns(true);
        var context = new Mock<HubCallerContext>();
        context.SetupGet(c => c.User).Returns(caller.Http.User);
        context.SetupGet(c => c.ConnectionId).Returns("forged-" + userId.ToString(CultureInfo.InvariantCulture));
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
        joined.Should().BeSubsetOf(new[] { group });     // FX-6 (FX-1 re-review m-2): the guard JoinOffAsync has - a join only ever adds the asked group
        return joined.Count == 1;
    }

    [Fact]
    public async Task OtherLegacyGroupTypes_DoNotFollowTheSwitchedDesk()
    {
        // C35 is Chores only: shifts / overview / oncall keep the claim-desk rule (CalendarHubJoinTests pins the rest).
        (await JoinOffAsync(W.PMil, "shifts-2-1", switchedDesk: W.Desk3)).Should().BeFalse();
        (await JoinOffAsync(W.PMil, "overview-3", switchedDesk: W.Desk3)).Should().BeFalse();
    }

    [Fact]
    public async Task OnALongPollingInvocation_TheConnectionsHttpContextCarriesTheSwitchedDesk()
    {
        (await JoinOffWithoutAmbientHttpContextAsync(W.PMil, "chores-2", W.Desk3, connectionHasHttpContext: true))
            .Should().BeTrue();
    }

    [Fact]
    public async Task WithNoHttpContextAnywhere_TheLegacyRuleKeepsTheClaimDesk()
    {
        // The active desk cannot be established: the join behaves exactly as before (claim desk), never worse.
        (await JoinOffWithoutAmbientHttpContextAsync(W.PEmployee, "chores-1", null, connectionHasHttpContext: false))
            .Should().BeTrue();
        (await JoinOffWithoutAmbientHttpContextAsync(W.PMil, "chores-2", W.Desk3, connectionHasHttpContext: false))
            .Should().BeFalse();
    }
}
