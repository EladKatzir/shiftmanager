using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin.Organization.Tabs;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FX-2 round 3 (review C-1): the Tabs admin page runs Create / Update inside ONE transaction (<c>BeginTransactionAsync</c> ...
/// <c>CommitAsync</c>) that calls the tab service several times. The service must stay silent while that transaction is open and the
/// page announces ONCE after the commit - never before it (a peer's reload would read half a tab) and never for a write that
/// rolled back. Real page over real SQLite, the real tab service and broadcaster over the recording hub (which records
/// <c>InTransaction</c> per send).
/// </summary>
public sealed class FxTabsPageBroadcastTests : IDisposable
{
    private static readonly int[] Ids999999 = { 999_999 };

    private readonly FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private IndexModel Page()
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(It.IsAny<int>(), "ManageCalendarTabs")).ReturnsAsync(new List<int> { W.Molecule1 });
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        var page = new IndexModel(loc.Object, _kit.Db, NullLogger<IndexModel>.Instance, new ShiftTabService(_kit.Db, _kit.Shifts),
            Mock.Of<IJobTypeService>(), grants.Object, Mock.Of<ICompanyContext>(), Mock.Of<IAuditLogService>(),
            new ShiftNameResolverDouble().Object, Mock.Of<ITenantResolver>());
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, W.Admin.ToString(CultureInfo.InvariantCulture)) }, "fx2-test"))
        };
        page.PageContext = new Microsoft.AspNetCore.Mvc.RazorPages.PageContext { HttpContext = http };
        page.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return page;
    }

    private async Task<int> SeedScopeAsync()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        return await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
    }

    private IndexModel CreateForm(IReadOnlyCollection<int>? shiftTypes = null, bool prioritize = true)
    {
        var page = Page();
        page.MoleculeId = W.Molecule1;
        page.JobTypeId = 5;
        page.NameEn = "Alpha";
        page.NameHe = "Alpha-he";
        page.PrioritizeCompanyUsers = prioritize;
        page.SelectedShiftTypeIds = (shiftTypes ?? Array.Empty<int>()).ToList();
        return page;
    }

    private async Task<int> SeedTabAsync()
    {
        var tab = await new ShiftTabService(_kit.Db).CreateAsync(W.Molecule1, 5, "Alpha", "Alpha-he");
        return tab!.Id;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Create_AnnouncesExactlyOnce_AfterTheCommit(bool prioritize)
    {
        var shiftType = await SeedScopeAsync();

        var result = await CreateForm(new[] { shiftType }, prioritize).OnPostCreateAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        (await _kit.Db.ShiftTabs.CountAsync()).Should().Be(1);
        var sent = _kit.Hub.Tabs.Should().ContainSingle("one create = ONE event, not one per service call").Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.ChangeType.Should().Be(ShiftChange.Created);
        sent.Event.TabId.Should().Be((await _kit.Db.ShiftTabs.SingleAsync()).Id);
        sent.InTransaction.Should().BeFalse("announced after the page's CommitAsync");
        _kit.Hub.Total.Should().Be(1);
    }

    [Fact]
    public async Task Create_ThatRollsBack_AnnouncesNothing_AndLeavesNoTab()
    {
        await SeedScopeAsync();

        var result = await CreateForm(Ids999999).OnPostCreateAsync();   // a shift type that is not in the calendar's scope

        result.Should().BeOfType<RedirectToPageResult>();
        (await _kit.Db.ShiftTabs.CountAsync()).Should().Be(0, "the transaction rolled the insert back");
        _kit.Hub.Total.Should().Be(0, "a rolled-back create must not tell anyone");
        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Create_WithADuplicateName_AnnouncesNothing()
    {
        await SeedScopeAsync();
        await SeedTabAsync();

        await CreateForm().OnPostCreateAsync();

        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Update_AnnouncesExactlyOnce_AfterTheCommit()
    {
        var shiftType = await SeedScopeAsync();
        var tabId = await SeedTabAsync();
        var page = CreateForm(new[] { shiftType });
        page.EditTabId = tabId;
        page.NameEn = "Beta";
        page.NameHe = "Beta-he";

        await page.OnPostUpdateAsync();

        (await _kit.Db.ShiftTabs.SingleAsync()).NameEn.Should().Be("Beta");
        var sent = _kit.Hub.Tabs.Should().ContainSingle("rename + companies + shift types are ONE update").Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.ChangeType.Should().Be(ShiftChange.Updated);
        sent.Event.TabId.Should().Be(tabId);
        sent.InTransaction.Should().BeFalse();
        _kit.Hub.Total.Should().Be(1);
    }

    [Fact]
    public async Task Update_ThatFailsValidation_RollsBack_AndAnnouncesNothing()
    {
        await SeedScopeAsync();
        var tabId = await SeedTabAsync();
        var page = CreateForm(Ids999999);   // the rename succeeds first, then the shift-type set is refused
        page.EditTabId = tabId;
        page.NameEn = "Beta";
        page.NameHe = "Beta-he";

        await page.OnPostUpdateAsync();

        _kit.Db.ChangeTracker.Clear();
        (await _kit.Db.ShiftTabs.SingleAsync()).NameEn.Should().Be("Alpha", "the whole update rolled back");
        _kit.Hub.Total.Should().Be(0, "peers must not hear about a change that never happened");
        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Delete_AnnouncesOnce_AfterTheDelete()
    {
        await SeedScopeAsync();
        var tabId = await SeedTabAsync();

        await Page().OnPostDeleteAsync(tabId);

        (await _kit.Db.ShiftTabs.CountAsync()).Should().Be(0);
        var sent = _kit.Hub.Tabs.Should().ContainSingle().Subject;
        sent.Event.ChangeType.Should().Be(ShiftChange.Deleted);
        sent.InTransaction.Should().BeFalse();
    }
}
