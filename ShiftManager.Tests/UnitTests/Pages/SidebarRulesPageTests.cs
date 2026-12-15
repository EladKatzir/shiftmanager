using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Authorization;
using ShiftManager.Models;
using ShiftManager.Models.Navigation;
using ShiftManager.Pages.Owner.Hub;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Navigation;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-20: the Owner's sidebar-rules editor (<see cref="SidebarRulesModel"/>) through its real handlers, over real SQLite, the real
/// <see cref="SidebarRuleService"/> and the real <see cref="AuditLogService"/> (the audit row is read back from the table).
///
/// <list type="bullet">
/// <item><b>Who.</b> The page and every handler sit behind <c>Grant:AdminAccess</c> (class-level attribute; no
/// <c>[AllowAnonymous]</c>, no <c>[IgnoreAntiforgeryToken]</c>); a person without the grant is refused by the real policy.</item>
/// <item><b>Write.</b> A save refuses exactly <see cref="NavTreeFilter.NeverHideKeys"/> (HTTP 400, the editor shown again with
/// the Owner's choices, nothing stored, no audit row) and accepts a hub that merely CONTAINS a never-hide page (controller
/// decision D4). Names are at most 120 characters, keys at most 128. A valid save stores the rule and writes the audit row
/// (<c>SidebarRuleSaved</c>, filters and item keys in <c>Details</c>); a delete takes the items with it and audits
/// <c>SidebarRuleDeleted</c>. Both answer with POST-redirect-GET.</item>
/// <item><b>Read.</b> A stored key that is no longer in the registry is listed as an unknown item and survives a save; a creator
/// who no longer exists is "unknown"; "covers N people" is the matching world's count; the user search and the preview read
/// across desks and never write.</item>
/// </list>
/// </summary>
public sealed class SidebarRulesPageTests : IAsyncLifetime
{
    private const int OwnerId = 100;

    private SidebarRuleWorld _world = null!;
    private SidebarRuleService _rules = null!;
    private readonly Mock<INavPreviewService> _preview = new();
    private DefaultHttpContext _http = null!;

    public async Task InitializeAsync()
    {
        _world = await SidebarRuleWorld.CreateAsync();
        var owner = await _world.AddUserAsync(SidebarRuleWorld.DeskAlhut, roleTemplateId: 1, jobTypeId: null);
        owner.Id.Should().Be(OwnerId, "the world numbers its users from 100; the first one is the acting Owner");
        // M-2 (fix round 1): a saved filter must exist, so the role template and job type the tests filter on are real rows.
        _world.Db.RoleTemplates.Add(new RoleTemplate { Id = 5, Key = "Employee", NameKey = "Role_Employee", IsActive = true });
        _world.Db.JobTypes.Add(new JobType { Id = 7, AreaId = 1, Name = "Techno", DisplayName = "Techno", IsActive = true });
        _world.Db.Molecules.Add(new Molecule { Id = SidebarRuleWorld.MoleculeNorth, AreaId = 1, Name = "North", DisplayName = "North" });
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
        _rules = _world.NewService();
    }

    public async Task DisposeAsync() => await _world.DisposeAsync();

    /// <summary>Echoes the key (and the arguments), so a test reads which message the page chose.</summary>
    private sealed class KeyEchoLocalizer : IStringLocalizer<SharedResources>
    {
        public LocalizedString this[string name] => new(name, name, resourceNotFound: false);

        public LocalizedString this[string name, params object[] arguments] =>
            new(name, arguments.Length == 0 ? name : name + ":" + string.Join(",", arguments), resourceNotFound: false);

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => Array.Empty<LocalizedString>();
    }

    private SidebarRulesModel BuildModel(int? callerId = OwnerId)
    {
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(() => _world.ViewedDesk);
        _http = new DefaultHttpContext();
        if (callerId is int id)
        {
            _http.User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, id.ToString(CultureInfo.InvariantCulture)) }, "test"));
        }
        var accessor = new Mock<IHttpContextAccessor>();
        accessor.SetupGet(a => a.HttpContext).Returns(_http);
        var audit = new AuditLogService(_world.Db, tenant.Object, accessor.Object, NullLogger<AuditLogService>.Instance);

        var model = new SidebarRulesModel(_rules, _preview.Object, _world.Db, audit, new KeyEchoLocalizer(), NullLogger<SidebarRulesModel>.Instance)
        {
            PageContext = new PageContext { HttpContext = _http },
        };
        model.TempData = new TempDataDictionary(_http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private static string[] K(params string[] keys) => keys;

    private static SidebarRulesModel.RuleInput Input(
        string name, string[] keys, int? id = null, int? role = null, int? job = null, int? molecule = null, int? desk = null) =>
        new() { Id = id, Name = name, RoleTemplateId = role, JobTypeId = job, MoleculeId = molecule, DeskCompanyId = desk, HiddenKeys = keys.ToList() };

    private async Task<List<SidebarHideRule>> StoredRulesAsync()
    {
        _world.Db.ChangeTracker.Clear();
        return await _world.Db.SidebarHideRules.Include(r => r.Items).AsNoTracking().OrderBy(r => r.Id).ToListAsync();
    }

    private async Task<List<AuditLog>> AuditRowsAsync(string? action = null)
    {
        _world.Db.ChangeTracker.Clear();
        // SECURITY-AUDITED: test reads the audit rows of every desk to prove that a refused save wrote none.
        var query = _world.Db.AuditLogs.IgnoreQueryFilters().AsNoTracking();
        if (action is not null) query = query.Where(a => a.Action == action);
        return await query.OrderBy(a => a.Id).ToListAsync();
    }

    public static TheoryData<string> NeverHideKeyData()
    {
        var data = new TheoryData<string>();
        foreach (var key in NavTreeFilter.NeverHideKeys.OrderBy(k => k, StringComparer.Ordinal)) data.Add(key);
        return data;
    }

    // ---- who may open it ------------------------------------------------------------------------------------------

    [Fact]
    public void ThePage_IsBehindAdminAccess_ForEveryHandler_AndAcceptsNoAnonymousOrUnprotectedPost()
    {
        var type = typeof(SidebarRulesModel);

        type.GetCustomAttributes<AuthorizeAttribute>().Should().ContainSingle(a => a.Policy == "Grant:AdminAccess");
        type.GetCustomAttributes<AllowAnonymousAttribute>().Should().BeEmpty();
        type.GetCustomAttributes<IgnoreAntiforgeryTokenAttribute>().Should().BeEmpty("every write needs its antiforgery token");
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            method.GetCustomAttributes<AllowAnonymousAttribute>().Should().BeEmpty($"{method.Name} must not open the page up");
            method.GetCustomAttributes<IgnoreAntiforgeryTokenAttribute>().Should().BeEmpty($"{method.Name} must keep its antiforgery check");
        }

        // The handlers the plan names exist, and the writes are POST handlers.
        type.GetMethod("OnPostSaveRuleAsync").Should().NotBeNull();
        type.GetMethod("OnPostDeleteRuleAsync").Should().NotBeNull();
        type.GetMethod("OnGetPreviewAsync").Should().NotBeNull();
        type.GetMethod("OnGetCoverageAsync").Should().NotBeNull();
        type.GetMethods().Where(m => m.Name.StartsWith("OnGet", StringComparison.Ordinal))
            .Select(m => m.Name).Should().NotContain(n => n.Contains("Save") || n.Contains("Delete"), "no write may hang off a GET");
    }

    [Fact]
    public async Task APersonWithoutAdminAccess_IsRefusedByThePagePolicy()
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<GrantScope>())).ReturnsAsync(false);
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(c => c.IsAuthenticated).Returns(true);
        current.SetupGet(c => c.UserId).Returns(7);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationPolicyProvider, GrantPolicyProvider>();
        services.AddSingleton<IAuthorizationHandler, GrantAuthorizationHandler>();
        services.AddSingleton(grants.Object);
        services.AddSingleton(current.Object);
        await using var provider = services.BuildServiceProvider();
        var policy = typeof(SidebarRulesModel).GetCustomAttributes<AuthorizeAttribute>().Single().Policy!;

        var result = await provider.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(NavSidebarRenderKit.SignedIn(7), policy);

        result.Succeeded.Should().BeFalse("only a person holding AdminAccess (the Owner) may open or write the rules");
        grants.Verify(g => g.HasGrantAsync(7, "AdminAccess", It.IsAny<GrantScope>()), Times.Once);
    }

    // ---- save ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASave_StoresTheRuleItsItemsAndTheCreator_AuditsIt_AndRedirects()
    {
        var model = BuildModel();

        var result = await model.OnPostSaveRuleAsync(Input("  Oren hides things ", K("Nav2_Approvals", "Nav2_People", "Nav2_Approvals", "  "),
            role: 5, job: 7, molecule: 10, desk: 2));

        var stored = (await StoredRulesAsync()).Should().ContainSingle().Subject;
        result.Should().BeOfType<RedirectToPageResult>().Which.RouteValues!["ruleId"].Should().Be(stored.Id, "POST-redirect-GET to the saved rule");
        stored.Name.Should().Be("Oren hides things", "the name is trimmed");
        (stored.RoleTemplateId, stored.JobTypeId, stored.MoleculeId, stored.DeskCompanyId).Should().Be((5, 7, 10, 2));
        stored.Items.Select(i => i.NavKey).Should().BeEquivalentTo(new[] { "Nav2_Approvals", "Nav2_People" }, "duplicates and blanks are dropped");
        stored.CreatedByUserId.Should().Be(OwnerId);
        stored.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        stored.UpdatedAt.Should().Be(stored.CreatedAt);
        model.TempData.Should().ContainKey("SuccessMessage");

        var audit = (await AuditRowsAsync("SidebarRuleSaved")).Should().ContainSingle().Subject;
        audit.EntityType.Should().Be("SidebarHideRule");
        audit.EntityId.Should().Be(stored.Id);
        audit.UserId.Should().Be(OwnerId);
        using var details = JsonDocument.Parse(audit.Details!);
        var rule = details.RootElement.GetProperty("rule");
        rule.GetProperty("name").GetString().Should().Be("Oren hides things");
        rule.GetProperty("roleTemplateId").GetInt32().Should().Be(5);
        rule.GetProperty("jobTypeId").GetInt32().Should().Be(7);
        rule.GetProperty("moleculeId").GetInt32().Should().Be(10);
        rule.GetProperty("deskCompanyId").GetInt32().Should().Be(2);
        rule.GetProperty("navKeys").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo("Nav2_Approvals", "Nav2_People");
    }

    [Fact]
    public async Task AnAllEverywhereRule_IsAccepted_NullFiltersMeanAll()
    {
        var result = await BuildModel().OnPostSaveRuleAsync(Input("For everybody", K("Nav2_Approvals")));

        result.Should().BeOfType<RedirectToPageResult>();
        var stored = (await StoredRulesAsync()).Should().ContainSingle().Subject;
        (stored.RoleTemplateId, stored.JobTypeId, stored.MoleculeId, stored.DeskCompanyId).Should().Be((null, null, null, null));
    }

    [Theory]
    [MemberData(nameof(NeverHideKeyData))]
    public async Task ASave_WithANeverHideKey_Is400_NothingIsStored_NoAuditRow(string neverHideKey)
    {
        var model = BuildModel();

        var result = await model.OnPostSaveRuleAsync(Input("Lock everyone out", K("Nav2_Approvals", neverHideKey)));

        result.Should().BeOfType<PageResult>("the editor is shown again with the Owner's choices");
        model.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        model.View.ErrorKey.Should().Be("SidebarRules_Err_NeverHide");
        model.View.ErrorItemKeys.Should().Contain(neverHideKey);
        (await StoredRulesAsync()).Should().BeEmpty("all or nothing: the valid key beside it is not stored either");
        (await _world.Db.SidebarHideRuleItems.CountAsync()).Should().Be(0);
        (await AuditRowsAsync()).Should().BeEmpty();
        model.View.Editor.Name.Should().Be("Lock everyone out", "the editor keeps what the Owner typed");
        model.View.Editor.Tree.Where(e => e.Checked).Select(e => e.Key).Should().Contain("Nav2_Approvals");
    }

    [Fact]
    public async Task TheNeverHideSet_IsRefusedWhateverThePaddingOfTheKey()
    {
        var model = BuildModel();

        await model.OnPostSaveRuleAsync(Input("x", K("  Nav2_Home  ")));

        model.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        (await StoredRulesAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("Nav2_People")]
    [InlineData("Nav2_Access")]
    [InlineData("Nav2_Insights")]
    [InlineData("Nav2_System")]
    public async Task AHub_ThatMerelyContainsANeverHidePage_IsAccepted(string hubKey)
    {
        // Controller decision D4 (amends PD-2): only the never-hide pages themselves are refused, never the hub around them.
        NavTreeFilter.NeverHideKeys.Should().NotContain(hubKey);
        var model = BuildModel();

        var result = await model.OnPostSaveRuleAsync(Input("Hide a hub", K(hubKey)));

        result.Should().BeOfType<RedirectToPageResult>();
        (await StoredRulesAsync()).Single().Items.Single().NavKey.Should().Be(hubKey);
    }

    [Theory]
    [InlineData("", "SidebarRules_Err_NameRequired")]
    [InlineData("   ", "SidebarRules_Err_NameRequired")]
    public async Task ASave_WithoutAName_Is400(string name, string expectedError)
    {
        var model = BuildModel();

        var result = await model.OnPostSaveRuleAsync(Input(name, K("Nav2_Approvals")));

        result.Should().BeOfType<PageResult>();
        model.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        model.View.ErrorKey.Should().Be(expectedError);
        (await StoredRulesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ANameOver120Characters_IsRefused_AndExactly120IsAccepted()
    {
        var tooLong = BuildModel();
        await tooLong.OnPostSaveRuleAsync(Input(new string('n', 121), K("Nav2_Approvals")));

        tooLong.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        tooLong.View.ErrorKey.Should().Be("SidebarRules_Err_NameTooLong");
        (await StoredRulesAsync()).Should().BeEmpty();

        var exact = BuildModel();
        (await exact.OnPostSaveRuleAsync(Input(new string('n', 120), K("Nav2_Approvals")))).Should().BeOfType<RedirectToPageResult>();
        (await StoredRulesAsync()).Should().ContainSingle().Which.Name.Should().HaveLength(120);
    }

    [Fact]
    public async Task AKeyOver128Characters_IsRefusedAsTooLong_AndExactly128PassesTheLengthCheck_ButIsStillNotARegistryKey()
    {
        var tooLong = BuildModel();
        await tooLong.OnPostSaveRuleAsync(Input("k", K(new string('k', 129))));

        tooLong.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        tooLong.View.ErrorKey.Should().Be("SidebarRules_Err_KeyTooLong");
        (await StoredRulesAsync()).Should().BeEmpty();

        // Fix round 1 (M-1): the length cap is only the first gate; a 128-character key passes it but is not a registry key.
        var exact = BuildModel();
        await exact.OnPostSaveRuleAsync(Input("k", K(new string('k', 128))));
        exact.View.ErrorKey.Should().Be("SidebarRules_Err_UnknownKey", "128 characters is within the cap, but only registry keys are storable");
        (await StoredRulesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ARuleThatHidesNothing_IsRefused()
    {
        var model = BuildModel();

        await model.OnPostSaveRuleAsync(Input("empty", K(), role: 5));

        model.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        model.View.ErrorKey.Should().Be("SidebarRules_Err_NoItems");
        (await StoredRulesAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task AFilterThatIsNotAPositiveId_IsRefused(int bad)
    {
        var model = BuildModel();

        await model.OnPostSaveRuleAsync(Input("bad filter", K("Nav2_Approvals"), role: bad));

        model.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        model.View.ErrorKey.Should().Be("SidebarRules_Err_BadFilter");
        (await StoredRulesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task AnUpdate_ReplacesFiltersAndItems_KeepsTheCreator_BumpsUpdatedAt_AndAuditsBeforeAndAfter()
    {
        var created = await _world.AddRuleAsync("Original", 5, null, null, null, "Nav2_Approvals", "Nav2_People");
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await _world.Db.SidebarHideRules.Where(r => r.Id == created.Id).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.CreatedByUserId, 555).SetProperty(r => r.CreatedAt, old).SetProperty(r => r.UpdatedAt, old));
        var before = (await StoredRulesAsync()).Single();
        var model = BuildModel();

        var result = await model.OnPostSaveRuleAsync(Input("Renamed", K("Nav2_Approvals", "Requests"), created.Id, role: null, job: 7, molecule: null, desk: 3));

        result.Should().BeOfType<RedirectToPageResult>();
        var after = (await StoredRulesAsync()).Should().ContainSingle("an update does not create a second rule").Subject;
        after.Id.Should().Be(created.Id);
        after.Name.Should().Be("Renamed");
        (after.RoleTemplateId, after.JobTypeId, after.MoleculeId, after.DeskCompanyId).Should().Be((null, 7, null, 3));
        after.Items.Select(i => i.NavKey).Should().BeEquivalentTo("Nav2_Approvals", "Requests");
        after.CreatedByUserId.Should().Be(555, "the creator is whoever saved it first");
        after.CreatedAt.Should().Be(before.CreatedAt);
        after.UpdatedAt.Should().BeAfter(before.UpdatedAt);

        var audit = (await AuditRowsAsync("SidebarRuleSaved")).Should().ContainSingle().Subject;
        using var details = JsonDocument.Parse(audit.Details!);
        details.RootElement.GetProperty("before").GetProperty("navKeys").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo("Nav2_Approvals", "Nav2_People");
        details.RootElement.GetProperty("before").GetProperty("name").GetString().Should().Be("Original");
        details.RootElement.GetProperty("rule").GetProperty("navKeys").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo("Nav2_Approvals", "Requests");
    }

    [Fact]
    public async Task AnUpdate_OfARuleThatNoLongerExists_CreatesNothing_AndSaysSo()
    {
        var model = BuildModel();

        var result = await model.OnPostSaveRuleAsync(Input("Ghost", K("Nav2_Approvals"), id: 4242));

        result.Should().BeOfType<RedirectToPageResult>();
        model.TempData.Should().ContainKey("ErrorMessage");
        (await StoredRulesAsync()).Should().BeEmpty();
        (await AuditRowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ARefusedUpdate_LeavesTheStoredRuleAsItWas()
    {
        var created = await _world.AddRuleAsync("Keep me", 5, null, null, null, "Nav2_Approvals");
        var model = BuildModel();

        await model.OnPostSaveRuleAsync(Input("Keep me", K("Requests", "Nav2_SidebarRules"), created.Id, role: 5));

        model.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        var stored = (await StoredRulesAsync()).Single();
        stored.Items.Select(i => i.NavKey).Should().Equal("Nav2_Approvals");
        stored.UpdatedAt.Should().Be(created.UpdatedAt);
    }

    // ---- unknown keys and the editor --------------------------------------------------------------------------------

    [Fact]
    public async Task AStoredKeyThatLeftTheRegistry_IsAnUnknownItem_AndSurvivesASave()
    {
        var created = await _world.AddRuleAsync("Old", 5, null, null, null, "Nav2_Approvals", "Gone_Old_Key");
        var model = BuildModel();

        (await model.OnGetAsync(created.Id)).Should().BeOfType<PageResult>();

        model.View.Editor.UnknownKeys.Should().Equal("Gone_Old_Key");
        model.View.Editor.Tree.Select(e => e.Key).Should().NotContain("Gone_Old_Key", "an unknown key has no node in the registry tree");
        model.View.Editor.Tree.Where(e => e.Checked).Select(e => e.Key).Should().Equal("Nav2_Approvals");

        // The editor posts the checked boxes, unknown ones included; adding one item keeps the unknown key.
        var save = BuildModel();
        await save.OnPostSaveRuleAsync(Input("Old", K("Nav2_Approvals", "Gone_Old_Key", "Nav2_People"), created.Id, role: 5));

        (await StoredRulesAsync()).Single().Items.Select(i => i.NavKey).Should().BeEquivalentTo("Nav2_Approvals", "Gone_Old_Key", "Nav2_People");

        // Unticked, it is removed.
        var untick = BuildModel();
        await untick.OnPostSaveRuleAsync(Input("Old", K("Nav2_Approvals"), created.Id, role: 5));
        (await StoredRulesAsync()).Single().Items.Select(i => i.NavKey).Should().Equal("Nav2_Approvals");
    }

    [Fact]
    public async Task TheEditorTree_IsTheFullRegistry_WithTheNeverHideNodesMarked()
    {
        var model = BuildModel();

        (await model.OnGetAsync(null)).Should().BeOfType<PageResult>();

        static IEnumerable<NavNode> All(IEnumerable<NavNode> nodes) => nodes.SelectMany(n => new[] { n }.Concat(All(n.ChildNodes)));
        var registry = All(NavRegistry.Root).Select(n => n.LocKey).ToList();
        var tree = model.View.Editor.Tree;
        tree.Select(e => e.Key).Should().Equal(registry, "every node of the registry, in display order, exactly once");
        tree.Where(e => e.NeverHide).Select(e => e.Key).Should().BeEquivalentTo(NavTreeFilter.NeverHideKeys);
        tree.Where(e => e.PartlyHideable).Select(e => e.Key).Should().Contain(new[] { "Nav2_People", "Nav2_Access", "Nav2_Insights", "Nav2_System" })
            .And.NotContain(new[] { "Nav2_Scheduling", "Nav2_Home", "Nav2_SidebarRules", "Nav2_Approvals" });
        tree.Single(e => e.Key == "Nav2_Home").Depth.Should().Be(0);
        tree.Single(e => e.Key == "Schedule").Depth.Should().Be(2, "a leaf under a subgroup of a hub");
        tree.Single(e => e.Key == "Nav2_Eligibility").Depth.Should().Be(1);
        tree.Should().OnlyContain(e => !e.Checked, "a new rule starts with nothing hidden");
    }

    [Fact]
    public async Task AnUnknownRuleId_OnTheEditor_GoesBackToTheListWithAMessage()
    {
        var model = BuildModel();

        var result = await model.OnGetAsync(31337);

        result.Should().BeOfType<RedirectToPageResult>();
        model.TempData.Should().ContainKey("ErrorMessage");
    }

    [Fact]
    public async Task AFilterWhoseTargetWasDeleted_IsShownAsUnknown_NotAsAll()
    {
        await _world.AddRuleAsync("Stale", roleTemplateId: 9999, jobTypeId: null, moleculeId: null, deskId: SidebarRuleWorld.DeskAlhut, "Nav2_Approvals");
        var model = BuildModel();

        await model.OnGetAsync(null);

        var row = model.View.Rules.Single();
        row.Role.Kind.Should().Be(FilterTextKind.Unknown, "a dangling id matches nobody and is shown as unknown, never as 'all'");
        row.Job.Kind.Should().Be(FilterTextKind.All);
        row.Desk.Kind.Should().Be(FilterTextKind.Named);
        row.Desk.Text.Should().Be("Alhut");
        row.Covers.Should().Be(0);
    }

    [Fact]
    public async Task ACreatorWhoNoLongerExists_HasNoName_AndAKnownCreatorIsNamed()
    {
        var orphan = await _world.AddRuleAsync("Orphan", null, null, null, null, "Nav2_Approvals");
        var known = await _world.AddRuleAsync("Known", null, null, null, null, "Requests");
        await _world.Db.SidebarHideRules.Where(r => r.Id == orphan.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedByUserId, 999999));
        await _world.Db.SidebarHideRules.Where(r => r.Id == known.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedByUserId, OwnerId));
        var model = BuildModel();

        await model.OnGetAsync(null);

        model.View.Rules.Single(r => r.Name == "Orphan").CreatorName.Should().BeNull("the view shows 'unknown'");
        model.View.Rules.Single(r => r.Name == "Known").CreatorName.Should().Be($"User {OwnerId}");
    }

    [Fact]
    public async Task TheRuleList_ShowsEachRulesItemCountAndCoverage()
    {
        await _world.AddUserAsync(SidebarRuleWorld.DeskAlhut, 5, 7);
        await _world.AddUserAsync(SidebarRuleWorld.DeskTzafona, 5, 7);
        await _world.AddUserAsync(SidebarRuleWorld.DeskDror, 6, 7);
        await _world.AddRuleAsync("Roles five", 5, null, null, null, "Nav2_Approvals", "Requests");
        await _world.AddRuleAsync("Dror", null, null, null, SidebarRuleWorld.DeskDror, "Nav2_People");
        var model = BuildModel();

        await model.OnGetAsync(null);

        var five = model.View.Rules.Single(r => r.Name == "Roles five");
        (five.ItemCount, five.Covers).Should().Be((2, 2));
        var dror = model.View.Rules.Single(r => r.Name == "Dror");
        (dror.ItemCount, dror.Covers).Should().Be((1, 1));
    }

    // ---- delete ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ADelete_RemovesTheRuleAndItsItems_AuditsIt_AndRedirects()
    {
        var doomed = await _world.AddRuleAsync("Doomed", 5, 7, null, 2, "Nav2_Approvals", "Requests");
        var kept = await _world.AddRuleAsync("Kept", null, null, null, null, "Nav2_People");
        var model = BuildModel();

        var result = await model.OnPostDeleteRuleAsync(doomed.Id);

        result.Should().BeOfType<RedirectToPageResult>();
        var left = await StoredRulesAsync();
        left.Select(r => r.Id).Should().Equal(kept.Id);
        (await _world.Db.SidebarHideRuleItems.CountAsync()).Should().Be(1, "the deleted rule's items went with it, the other rule's item stays");
        model.TempData.Should().ContainKey("SuccessMessage");

        var audit = (await AuditRowsAsync("SidebarRuleDeleted")).Should().ContainSingle().Subject;
        audit.EntityType.Should().Be("SidebarHideRule");
        audit.EntityId.Should().Be(doomed.Id);
        using var details = JsonDocument.Parse(audit.Details!);
        var rule = details.RootElement.GetProperty("rule");
        rule.GetProperty("name").GetString().Should().Be("Doomed");
        rule.GetProperty("roleTemplateId").GetInt32().Should().Be(5);
        rule.GetProperty("deskCompanyId").GetInt32().Should().Be(2);
        rule.GetProperty("navKeys").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo("Nav2_Approvals", "Requests");
    }

    [Fact]
    public async Task ADelete_OfARuleThatIsAlreadyGone_ChangesNothing_AndWritesNoAuditRow()
    {
        var kept = await _world.AddRuleAsync("Kept", null, null, null, null, "Nav2_People");
        var model = BuildModel();

        var result = await model.OnPostDeleteRuleAsync(777);

        result.Should().BeOfType<RedirectToPageResult>();
        model.TempData.Should().ContainKey("ErrorMessage");
        (await StoredRulesAsync()).Select(r => r.Id).Should().Equal(kept.Id);
        (await AuditRowsAsync()).Should().BeEmpty();
    }

    // ---- coverage, search, preview ---------------------------------------------------------------------------------

    private async Task<int> CoverageAsync(int? role, int? job, int? molecule, int? desk)
    {
        var result = await BuildModel().OnGetCoverageAsync(role, job, molecule, desk);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result.Should().BeOfType<JsonResult>().Subject.Value));
        return json.RootElement.GetProperty("count").GetInt32();
    }

    [Fact]
    public async Task TheCoverageCount_MatchesTheMatchingWorld()
    {
        await _world.AddUserAsync(SidebarRuleWorld.DeskAlhut, 5, 7);          // 101
        await _world.AddUserAsync(SidebarRuleWorld.DeskTzafona, 5, 8);        // 102
        await _world.AddUserAsync(SidebarRuleWorld.DeskDror, 6, 7);           // 103
        await _world.AddUserAsync(SidebarRuleWorld.DeskDror, 5, null);        // 104
        await _world.AddUserAsync(SidebarRuleWorld.DeskAlhut, 5, 7, active: false); // inactive: never counted
        _world.ViewedDesk = SidebarRuleWorld.DeskDror; // the viewed desk must not limit the count

        (await CoverageAsync(null, null, null, null)).Should().Be(5, "the Owner (desk 1) and four more active people; the inactive one is not counted");
        (await CoverageAsync(5, null, null, null)).Should().Be(3);
        (await CoverageAsync(5, 7, null, null)).Should().Be(1);
        (await CoverageAsync(null, 7, null, null)).Should().Be(2);
        (await CoverageAsync(null, null, SidebarRuleWorld.MoleculeNorth, null)).Should().Be(3, "desks 1 and 2 are in molecule 10");
        (await CoverageAsync(null, null, null, SidebarRuleWorld.DeskDror)).Should().Be(2);
        (await CoverageAsync(5, 7, SidebarRuleWorld.MoleculeNorth, SidebarRuleWorld.DeskAlhut)).Should().Be(1);
        (await CoverageAsync(9999, null, null, null)).Should().Be(0, "a filter that names nobody covers nobody");
    }

    [Fact]
    public async Task TheCoverageHandler_ReturnsACountOnly()
    {
        await _world.AddUserAsync(SidebarRuleWorld.DeskAlhut, 5, 7);
        var model = BuildModel();

        var result = (JsonResult)await model.OnGetCoverageAsync(5, null, null, null);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result.Value));
        json.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal(new[] { "count" }, "the Owner gets a number, never a list of people");
    }

    [Fact]
    public async Task TheUserSearch_FindsActivePeopleOfEveryDesk_NeedsTwoCharacters_AndCapsTheList()
    {
        var other = await _world.AddUserAsync(SidebarRuleWorld.DeskDror, 6, 7);
        await _world.AddUserAsync(SidebarRuleWorld.DeskDror, 6, 7, active: false);
        _world.ViewedDesk = SidebarRuleWorld.DeskAlhut;
        var model = BuildModel();

        async Task<List<JsonElement>> SearchAsync(string? q)
        {
            var result = await model.OnGetSearchUsersAsync(q);
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(result.Should().BeOfType<JsonResult>().Subject.Value));
            return json.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
        }

        var found = await SearchAsync($"User {other.Id}");
        found.Should().ContainSingle("the inactive person with a different number is not found");
        found[0].GetProperty("id").GetInt32().Should().Be(other.Id);
        found[0].GetProperty("name").GetString().Should().Be($"User {other.Id}");
        found[0].GetProperty("desk").GetString().Should().Be("Dror", "the Owner finds people of a desk they are not viewing");

        (await SearchAsync("u")).Should().BeEmpty("one character is not a search");
        (await SearchAsync(null)).Should().BeEmpty();
        (await SearchAsync("   ")).Should().BeEmpty();
        for (var i = 0; i < 25; i++) await _world.AddUserAsync(SidebarRuleWorld.DeskAlhut, 5, 7);
        (await SearchAsync("User 1")).Should().HaveCountLessThanOrEqualTo(20);
    }

    [Fact]
    public async Task ThePreviewHandler_PreviewsTheRequestedPerson_NotTheCaller()
    {
        var target = await _world.AddUserAsync(SidebarRuleWorld.DeskTzafona, 5, 7);
        _preview.Setup(p => p.PreviewForUserAsync(target.Id)).ReturnsAsync(new List<NavNode>
        {
            new("Nav2_Home", Route: "/Home/Index", Icon: "home"),
            new("Nav2_Scheduling", Icon: "calendar", Children: new List<NavNode>
            {
                new("Nav2_Sched_Calendars", Children: new List<NavNode> { new("Schedule", Route: "/Calendar/Shifts") }),
            }),
        });
        var model = BuildModel();

        var result = await model.OnGetPreviewAsync(target.Id);

        _preview.Verify(p => p.PreviewForUserAsync(target.Id), Times.Once);
        _preview.Verify(p => p.PreviewForUserAsync(OwnerId), Times.Never);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result.Should().BeOfType<JsonResult>().Subject.Value));
        json.RootElement.GetProperty("user").GetProperty("id").GetInt32().Should().Be(target.Id);
        json.RootElement.GetProperty("user").GetProperty("name").GetString().Should().Be($"User {target.Id}");
        var items = json.RootElement.GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("key").GetString()).Should().Equal("Nav2_Home", "Nav2_Scheduling");
        items[0].GetProperty("route").GetString().Should().Be("/Home/Index");
        var hubLabel = items[1].GetProperty("label").GetString();
        hubLabel.Should().Be("Nav2_MyScheduleLabel", "a person who sees only the Calendars subgroup gets 'My Schedule', as in the sidebar");
        items[1].GetProperty("children")[0].GetProperty("children")[0].GetProperty("key").GetString().Should().Be("Schedule");
    }

    [Fact]
    public async Task ThePreviewHandler_ForAHubWithPlanningPages_KeepsTheSchedulingLabel()
    {
        var target = await _world.AddUserAsync(SidebarRuleWorld.DeskAlhut, 5, 7);
        _preview.Setup(p => p.PreviewForUserAsync(target.Id)).ReturnsAsync(new List<NavNode>
        {
            new("Nav2_Scheduling", Icon: "calendar", Children: new List<NavNode>
            {
                new("Nav2_Sched_Calendars", Children: new List<NavNode> { new("Schedule", Route: "/Calendar/Shifts") }),
                new("Nav2_Sched_Planning", Children: new List<NavNode> { new("Nav2_ShiftPlans", Route: "/Owner/Programs") }),
            }),
        });

        var result = await BuildModel().OnGetPreviewAsync(target.Id);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result.Should().BeOfType<JsonResult>().Subject.Value));
        json.RootElement.GetProperty("items")[0].GetProperty("label").GetString().Should().Be("Nav2_Scheduling");
    }

    [Fact]
    public async Task ThePreviewHandler_ForAnUnknownPerson_Is404_AndAsksNoPreview()
    {
        var model = BuildModel();

        var result = await model.OnGetPreviewAsync(424242);

        result.Should().BeOfType<NotFoundResult>();
        _preview.Verify(p => p.PreviewForUserAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task EveryReadHandler_LeavesTheDatabaseAsItWas()
    {
        var rule = await _world.AddRuleAsync("Read me", 5, null, null, null, "Nav2_Approvals");
        var target = await _world.AddUserAsync(SidebarRuleWorld.DeskAlhut, 5, 7);
        _preview.Setup(p => p.PreviewForUserAsync(target.Id)).ReturnsAsync(new List<NavNode>());
        var model = BuildModel();
        _world.Counter.Reset();

        await model.OnGetAsync(rule.Id);
        await model.OnGetCoverageAsync(5, null, null, null);
        await model.OnGetSearchUsersAsync("User");
        await model.OnGetPreviewAsync(target.Id);

        _world.Counter.Commands.Should().NotBeEmpty().And.OnlyContain(sql => sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase));
        (await AuditRowsAsync()).Should().BeEmpty();
    }
}
