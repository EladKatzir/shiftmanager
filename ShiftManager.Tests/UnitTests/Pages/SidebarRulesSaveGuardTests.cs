using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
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
/// PT-20 fix round 1 (review of batch 2, M-1 / M-2 / M-3). What a SAVED rule may hold, and how the save is audited.
///
/// <list type="bullet">
/// <item><b>M-1 item keys.</b> A key is accepted only when it is a navigation key of the registry (<c>NavNode.LocKey</c>, exact
/// case) or one that is already stored on THAT rule (a page that left the registry stays and can be unticked). Anything else is
/// refused with HTTP 400 and <c>SidebarRules_Err_UnknownKey</c>: nothing stored, no audit row. That also bounds the number of
/// rows one save can add to the registry's size (plus the rule's own stored leftovers); thousands of forged keys are refused, and
/// the 400 page neither lists them all nor echoes them as editor rows.</item>
/// <item><b>M-2 filter ids.</b> A non-null role template, job type, molecule or desk must EXIST; a made-up id is refused
/// (<c>SidebarRules_Err_BadFilter</c>). A rule whose stored target was deleted can still be saved (renamed, items changed) as long
/// as that stored id is kept; moving it to another missing id is refused. (The rule tables are global and the Owner pages are
/// system-wide, so existence is the check: there is no per-project subset.)</item>
/// <item><b>M-3 audit.</b> The rows are written through <c>IAuditLogService.LogAsync(AuditEntry)</c> (PT-22), never the legacy
/// string overload, and the entry carries no desk of its own: the desk is the one the SERVER resolves (the viewed desk), never a
/// value from the request, so a posted filter id cannot steer which desk's trail the row lands in.</item>
/// </list>
/// </summary>
public sealed class SidebarRulesSaveGuardTests : IAsyncLifetime
{
    private const int OwnerId = 100;
    private const int RoleEmployee = 5;
    private const int JobTechno = 7;

    private SidebarRuleWorld _world = null!;
    private SidebarRuleService _rules = null!;
    private readonly Mock<IAuditLogService> _audit = new();
    private readonly List<AuditEntry> _entries = new();
    private int _legacyAuditCalls;

    public async Task InitializeAsync()
    {
        _world = await SidebarRuleWorld.CreateAsync();
        await _world.AddUserAsync(SidebarRuleWorld.DeskAlhut, 1, null); // 100: the acting Owner
        _world.Db.RoleTemplates.Add(new RoleTemplate { Id = RoleEmployee, Key = "Employee", NameKey = "Role_Employee", IsActive = true });
        _world.Db.JobTypes.Add(new JobType { Id = JobTechno, AreaId = 1, Name = "Techno", DisplayName = "Techno", IsActive = true });
        _world.Db.Molecules.Add(new Molecule { Id = SidebarRuleWorld.MoleculeNorth, AreaId = 1, Name = "North", DisplayName = "North" });
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
        _rules = _world.NewService();

        _audit.Setup(a => a.LogAsync(It.IsAny<AuditEntry>())).Callback<AuditEntry>(_entries.Add).Returns(Task.CompletedTask);
        _audit.Setup(a => a.LogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Callback(() => _legacyAuditCalls++).Returns(Task.CompletedTask);
    }

    public async Task DisposeAsync() => await _world.DisposeAsync();

    private sealed class KeyEchoLocalizer : IStringLocalizer<SharedResources>
    {
        public LocalizedString this[string name] => new(name, name, resourceNotFound: false);

        public LocalizedString this[string name, params object[] arguments] =>
            new(name, arguments.Length == 0 ? name : name + ":" + string.Join(",", arguments), resourceNotFound: false);

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => Array.Empty<LocalizedString>();
    }

    private SidebarRulesModel BuildModel()
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, OwnerId.ToString(CultureInfo.InvariantCulture)) }, "test")),
        };
        var model = new SidebarRulesModel(
            _rules, Mock.Of<INavPreviewService>(), _world.Db, _audit.Object, new KeyEchoLocalizer(), NullLogger<SidebarRulesModel>.Instance)
        {
            PageContext = new PageContext { HttpContext = http },
        };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private static SidebarRulesModel.RuleInput Input(
        string name, IEnumerable<string> keys, int? id = null, int? role = null, int? job = null, int? molecule = null, int? desk = null) =>
        new() { Id = id, Name = name, RoleTemplateId = role, JobTypeId = job, MoleculeId = molecule, DeskCompanyId = desk, HiddenKeys = keys.ToList() };

    private async Task<List<SidebarHideRule>> StoredRulesAsync()
    {
        _world.Db.ChangeTracker.Clear();
        return await _world.Db.SidebarHideRules.Include(r => r.Items).AsNoTracking().OrderBy(r => r.Id).ToListAsync();
    }

    private void NothingWasAudited()
    {
        _entries.Should().BeEmpty("a refused save writes no audit row");
        _legacyAuditCalls.Should().Be(0);
    }

    private static IEnumerable<string> RegistryKeys()
    {
        static IEnumerable<NavNode> All(IEnumerable<NavNode> nodes) => nodes.SelectMany(n => new[] { n }.Concat(All(n.ChildNodes)));
        return All(NavRegistry.Root).Select(n => n.LocKey);
    }

    // ---- M-1: item keys ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Nav2_DoesNotExist")]
    [InlineData("nav2_approvals")]
    [InlineData("NAV2_APPROVALS")]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("../../Admin/Users")]
    [InlineData("Requests;DROP TABLE SidebarHideRules")]
    public async Task AKeyThatIsNotAnExactRegistryKey_IsRefused_NothingStored_NoAudit(string forged)
    {
        var model = BuildModel();

        var result = await model.OnPostSaveRuleAsync(Input("Forged", new[] { "Nav2_Approvals", forged }, role: RoleEmployee));

        result.Should().BeOfType<PageResult>();
        model.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        model.View.ErrorKey.Should().Be("SidebarRules_Err_UnknownKey");
        model.View.ErrorItemKeys.Should().Equal(new[] { forged.Trim() });
        (await StoredRulesAsync()).Should().BeEmpty("the valid key beside it is not stored either: the save is refused as a whole");
        NothingWasAudited();
    }

    [Fact]
    public async Task TheServiceAnswersUnknownKey_AndNamesTheKeys()
    {
        var result = await _rules.SaveRuleAsync(
            new SidebarRuleInput(null, "Svc", null, null, null, null, new[] { "Nav2_Approvals", "Fake_A", "Fake_B" }), OwnerId);

        result.Status.ToString().Should().Be("UnknownKey");
        result.RefusedKeys.Should().BeEquivalentTo("Fake_A", "Fake_B");
        (await StoredRulesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task AKeyStoredOnThatRule_IsKept_ButAnotherUnknownKeyIsRefused()
    {
        var created = await _world.AddRuleAsync("Old", RoleEmployee, null, null, null, "Nav2_Approvals", "Gone_Old_Key");

        var kept = await BuildModel().OnPostSaveRuleAsync(Input("Old", new[] { "Nav2_Approvals", "Gone_Old_Key", "Requests" }, created.Id, role: RoleEmployee));
        kept.Should().BeOfType<RedirectToPageResult>("a page that left the registry stays on the rule that already holds it");
        (await StoredRulesAsync()).Single().Items.Select(i => i.NavKey).Should().BeEquivalentTo("Nav2_Approvals", "Gone_Old_Key", "Requests");

        var model = BuildModel();
        var refused = await model.OnPostSaveRuleAsync(Input("Old", new[] { "Nav2_Approvals", "Gone_Old_Key", "Other_Gone_Key" }, created.Id, role: RoleEmployee));
        refused.Should().BeOfType<PageResult>();
        model.View.ErrorKey.Should().Be("SidebarRules_Err_UnknownKey");
        model.View.ErrorItemKeys.Should().BeEquivalentTo(new[] { "Other_Gone_Key" }, "only the key that is neither a registry key nor stored on this rule");
        (await StoredRulesAsync()).Single().Items.Select(i => i.NavKey).Should().BeEquivalentTo("Nav2_Approvals", "Gone_Old_Key", "Requests");
    }

    [Fact]
    public async Task AKeyStoredOnAnotherRule_IsNotAcceptedOnThisOneOrOnANewOne()
    {
        await _world.AddRuleAsync("A", RoleEmployee, null, null, null, "Nav2_Approvals", "Gone_Old_Key");
        var b = await _world.AddRuleAsync("B", RoleEmployee, null, null, null, "Requests");

        var onB = BuildModel();
        await onB.OnPostSaveRuleAsync(Input("B", new[] { "Requests", "Gone_Old_Key" }, b.Id, role: RoleEmployee));
        onB.View.ErrorKey.Should().Be("SidebarRules_Err_UnknownKey");

        var onNew = BuildModel();
        await onNew.OnPostSaveRuleAsync(Input("C", new[] { "Gone_Old_Key" }, role: RoleEmployee));
        onNew.View.ErrorKey.Should().Be("SidebarRules_Err_UnknownKey");

        (await StoredRulesAsync()).Should().HaveCount(2);
    }

    [Fact]
    public async Task ThousandsOfKeys_AreRefused_NothingStored_TheErrorListIsShort_AndTheEditorEchoesNone()
    {
        var model = BuildModel();
        var flood = Enumerable.Range(0, 5000).Select(i => "Fake_" + i.ToString(CultureInfo.InvariantCulture)).ToList();

        var result = await model.OnPostSaveRuleAsync(Input("Flood", flood.Concat(new[] { "Nav2_Approvals" }), role: RoleEmployee));

        result.Should().BeOfType<PageResult>();
        model.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        model.View.ErrorKey.Should().Be("SidebarRules_Err_UnknownKey");
        model.View.ErrorItemKeys.Count.Should().BeInRange(1, 10, "the message names a few keys, not thousands");
        model.View.Editor.UnknownKeys.Should().BeEmpty("forged keys are not echoed back as editor rows");
        model.View.Editor.Tree.Where(e => e.Checked).Select(e => e.Key).Should().BeEquivalentTo(new[] { "Nav2_Approvals" }, "the Owner's valid choice is kept on screen");
        (await StoredRulesAsync()).Should().BeEmpty();
        _world.Db.SidebarHideRuleItems.Count().Should().Be(0);
        NothingWasAudited();
    }

    [Fact]
    public async Task EveryHideableRegistryKeyAtOnce_IsAccepted_AndTheStoredCountIsBoundedByTheRegistry()
    {
        var hideable = RegistryKeys().Where(k => !NavTreeFilter.NeverHideKeys.Contains(k)).ToList();
        var model = BuildModel();

        var result = await model.OnPostSaveRuleAsync(Input("All of it", hideable, role: RoleEmployee));

        result.Should().BeOfType<RedirectToPageResult>();
        var stored = (await StoredRulesAsync()).Single();
        stored.Items.Select(i => i.NavKey).Should().BeEquivalentTo(hideable);
        stored.Items.Count.Should().BeLessThanOrEqualTo(RegistryKeys().Count());
    }

    // ---- M-2: filter ids ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("role")]
    [InlineData("job")]
    [InlineData("molecule")]
    [InlineData("desk")]
    public async Task AFilterIdThatDoesNotExist_IsRefused_NothingStored_NoAudit(string which)
    {
        var model = BuildModel();
        const int missing = 99999;
        var input = Input("Ghost target", new[] { "Nav2_Approvals" },
            role: which == "role" ? missing : null, job: which == "job" ? missing : null,
            molecule: which == "molecule" ? missing : null, desk: which == "desk" ? missing : null);

        var result = await model.OnPostSaveRuleAsync(input);

        result.Should().BeOfType<PageResult>();
        model.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        model.View.ErrorKey.Should().Be("SidebarRules_Err_BadFilter");
        (await StoredRulesAsync()).Should().BeEmpty();
        NothingWasAudited();
    }

    [Fact]
    public async Task FiltersThatExist_AreAccepted()
    {
        var result = await BuildModel().OnPostSaveRuleAsync(Input("Real targets", new[] { "Nav2_Approvals" },
            role: RoleEmployee, job: JobTechno, molecule: SidebarRuleWorld.MoleculeNorth, desk: SidebarRuleWorld.DeskTzafona));

        result.Should().BeOfType<RedirectToPageResult>();
        var stored = (await StoredRulesAsync()).Single();
        (stored.RoleTemplateId, stored.JobTypeId, stored.MoleculeId, stored.DeskCompanyId)
            .Should().Be((RoleEmployee, JobTechno, SidebarRuleWorld.MoleculeNorth, SidebarRuleWorld.DeskTzafona));
    }

    [Fact]
    public async Task ARuleWhoseTargetWasDeleted_CanBeRenamed_KeepingThatId_ButNotMovedToAnotherMissingId()
    {
        const int deleted = 777;
        var created = await _world.AddRuleAsync("Dangling", deleted, null, null, null, "Nav2_Approvals");

        var renamed = await BuildModel().OnPostSaveRuleAsync(Input("Dangling, renamed", new[] { "Nav2_Approvals", "Requests" }, created.Id, role: deleted));
        renamed.Should().BeOfType<RedirectToPageResult>("the stored id is kept, so the rule stays editable");
        var after = (await StoredRulesAsync()).Single();
        after.Name.Should().Be("Dangling, renamed");
        after.RoleTemplateId.Should().Be(deleted);

        var model = BuildModel();
        var moved = await model.OnPostSaveRuleAsync(Input("Dangling, renamed", new[] { "Nav2_Approvals" }, created.Id, role: 778));
        moved.Should().BeOfType<PageResult>();
        model.View.ErrorKey.Should().Be("SidebarRules_Err_BadFilter");
        (await StoredRulesAsync()).Single().RoleTemplateId.Should().Be(deleted, "the refused move changed nothing");

        var fixedUp = await BuildModel().OnPostSaveRuleAsync(Input("Dangling, renamed", new[] { "Nav2_Approvals" }, created.Id, role: RoleEmployee));
        fixedUp.Should().BeOfType<RedirectToPageResult>("an existing target can always be chosen");
        (await StoredRulesAsync()).Single().RoleTemplateId.Should().Be(RoleEmployee);
    }

    [Fact]
    public async Task AStoredDanglingId_OfAnotherFilter_DoesNotLetANewMissingIdThrough()
    {
        var created = await _world.AddRuleAsync("Two dangling", 777, 888, null, null, "Nav2_Approvals");

        var model = BuildModel();
        await model.OnPostSaveRuleAsync(Input("Two dangling", new[] { "Nav2_Approvals" }, created.Id, role: 777, job: 999));

        model.View.ErrorKey.Should().Be("SidebarRules_Err_BadFilter", "only the id the rule already stores in THAT filter is tolerated");
    }

    // ---- M-3: audit through AuditEntry ---------------------------------------------------------------------------------

    [Fact]
    public async Task TheSaveAudit_IsAnAuditEntry_WithNoDeskOfItsOwn_AndTheLegacyOverloadIsNotUsed()
    {
        var model = BuildModel();

        // The rule filters on desk 3, the viewed desk is 1: the filter must not decide which desk's trail the row lands in.
        var result = await model.OnPostSaveRuleAsync(Input("Dror hides", new[] { "Nav2_Approvals", "Requests" }, role: RoleEmployee, desk: SidebarRuleWorld.DeskDror));

        result.Should().BeOfType<RedirectToPageResult>();
        _legacyAuditCalls.Should().Be(0, "PT-22: call sites use the AuditEntry overload");
        var entry = _entries.Should().ContainSingle().Subject;
        var stored = (await StoredRulesAsync()).Single();
        entry.Action.Should().Be("SidebarRuleSaved");
        entry.EntityType.Should().Be(nameof(SidebarHideRule));
        entry.EntityId.Should().Be(stored.Id);
        entry.Description.Should().Contain("Dror hides").And.Contain(stored.Id.ToString(CultureInfo.InvariantCulture));
        entry.Description.Should().NotContain("\n").And.NotContain("\r");
        entry.SubjectUserId.Should().BeNull("the action is about a rule, not about a person");
        entry.CompanyId.Should().BeNull("no desk from the request: the audit service resolves the viewed desk itself");
        using var details = JsonDocument.Parse(entry.Details!);
        details.RootElement.GetProperty("rule").GetProperty("name").GetString().Should().Be("Dror hides");
        details.RootElement.GetProperty("rule").GetProperty("deskCompanyId").GetInt32().Should().Be(SidebarRuleWorld.DeskDror);
        details.RootElement.GetProperty("rule").GetProperty("navKeys").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo("Nav2_Approvals", "Requests");
        details.RootElement.GetProperty("before").ValueKind.Should().Be(JsonValueKind.Null, "a new rule has no before");
    }

    [Fact]
    public async Task AnUpdateAudit_CarriesTheBefore_AndTheDeleteAudit_IsAnAuditEntryToo()
    {
        var created = await _world.AddRuleAsync("Original", RoleEmployee, null, null, null, "Nav2_Approvals");

        await BuildModel().OnPostSaveRuleAsync(Input("Renamed", new[] { "Requests" }, created.Id, role: RoleEmployee));
        var update = _entries.Should().ContainSingle().Subject;
        update.Action.Should().Be("SidebarRuleSaved");
        update.EntityId.Should().Be(created.Id);
        update.CompanyId.Should().BeNull();
        using (var details = JsonDocument.Parse(update.Details!))
        {
            details.RootElement.GetProperty("before").GetProperty("name").GetString().Should().Be("Original");
            details.RootElement.GetProperty("rule").GetProperty("name").GetString().Should().Be("Renamed");
        }

        _entries.Clear();
        var result = await BuildModel().OnPostDeleteRuleAsync(created.Id);

        result.Should().BeOfType<RedirectToPageResult>();
        _legacyAuditCalls.Should().Be(0);
        var delete = _entries.Should().ContainSingle().Subject;
        delete.Action.Should().Be("SidebarRuleDeleted");
        delete.EntityType.Should().Be(nameof(SidebarHideRule));
        delete.EntityId.Should().Be(created.Id);
        delete.Description.Should().Contain("Renamed").And.Contain(created.Id.ToString(CultureInfo.InvariantCulture));
        delete.SubjectUserId.Should().BeNull();
        delete.CompanyId.Should().BeNull();
        using var deleted = JsonDocument.Parse(delete.Details!);
        deleted.RootElement.GetProperty("rule").GetProperty("id").GetInt32().Should().Be(created.Id);
    }

    [Fact]
    public async Task ADeleteOfAMissingRule_AuditsNothing()
    {
        await BuildModel().OnPostDeleteRuleAsync(424242);

        NothingWasAudited();
    }
}
