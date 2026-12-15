using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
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
/// PT-12b (deferred site): the Calendar Tabs editor listed the molecule's shift types (the checklist, the tab chips and the
/// "not in any tab" warning) by <c>NameEn</c>, else the key, in every language. They now use the company-localization resolver
/// for the VIEWED desk in the UI language. Which shift types are listed, the coverage arithmetic and the tab data are untouched.
/// Real page over the broadcast kit's real SQLite; the resolver is a recording double.
/// </summary>
public sealed class TabsEditorShiftNamesTests : IDisposable
{
    private const int JobType = 5;
    private readonly FxBroadcastKit _kit = new();
    private readonly ShiftNameResolverDouble _names = new();

    public void Dispose() => _kit.Dispose();

    private IndexModel Page(int viewedDesk)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(It.IsAny<int>(), "ManageCalendarTabs")).ReturnsAsync(new List<int> { W.Molecule1 });
        var jobTypes = new Mock<IJobTypeService>();
        jobTypes.Setup(j => j.GetJobTypesForMoleculeAsync(W.Molecule1)).ReturnsAsync(new List<JobType> { new() { Id = JobType, Name = "J5", DisplayName = "J5" } });
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        var page = new IndexModel(loc.Object, _kit.Db, NullLogger<IndexModel>.Instance, new ShiftTabService(_kit.Db, _kit.Shifts),
            jobTypes.Object, grants.Object, Mock.Of<ICompanyContext>(), Mock.Of<IAuditLogService>(),
            _names.Object, new PersonShiftWorld.PinnedDeskTenant(viewedDesk));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, W.Admin.ToString(CultureInfo.InvariantCulture)) }, "pt12b-test"))
        };
        page.PageContext = new Microsoft.AspNetCore.Mvc.RazorPages.PageContext { HttpContext = http };
        page.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        page.MoleculeId = W.Molecule1;
        page.JobTypeId = JobType;
        return page;
    }

    /// <summary>Two shift types with Hebrew and English names; one tab that covers only the morning (the evening is uncovered).</summary>
    private async Task<(int Morning, int Evening)> SeedAsync()
    {
        await _kit.SetJobTypeAsync(W.UserA, JobType);
        var morning = await _kit.AddShiftTypeAsync(W.Molecule1, JobType, "MORNING");
        var evening = await _kit.AddShiftTypeAsync(W.Molecule1, JobType, "EVENING");
        await _kit.Db.ShiftTypes.Where(s => s.Id == morning).ExecuteUpdateAsync(s => s.SetProperty(x => x.NameEn, "Morning").SetProperty(x => x.NameHe, "בוקר"));
        await _kit.Db.ShiftTypes.Where(s => s.Id == evening).ExecuteUpdateAsync(s => s.SetProperty(x => x.NameEn, "Evening").SetProperty(x => x.NameHe, "ערב"));
        _kit.Db.ChangeTracker.Clear();

        var create = Page(W.DeskA);
        create.NameEn = "Alpha";
        create.NameHe = "אלפא";
        create.SelectedShiftTypeIds = new List<int> { morning };
        await create.OnPostCreateAsync();
        _kit.Db.ChangeTracker.Clear();
        return (morning, evening);
    }

    [Fact]
    public async Task TheEditorList_AndTheUncoveredWarning_UseTheHebrewNames_ForAHebrewViewer_AndTheViewedDesk()
    {
        var (morning, evening) = await SeedAsync();
        _names.Calls.Clear();
        using var _ = UiCulture.Set("he-IL");
        var page = Page(W.DeskB);

        await page.OnGetAsync();

        page.ScopeShiftTypes.Select(s => (s.Id, s.Name)).Should().BeEquivalentTo(new[] { (morning, "בוקר"), (evening, "ערב") });
        page.UncoveredShiftTypeNames.Should().Equal("ערב");
        _names.Calls.Should().OnlyContain(c => c.CompanyId == W.DeskB && c.Culture == "he-IL");
        _names.Calls.Select(c => c.Key).Should().BeEquivalentTo(new[] { "MORNING", "EVENING" }, "one call per distinct shift type");
    }

    [Fact]
    public async Task TheEditorList_InEnglish_UsesTheEnglishNames()
    {
        var (morning, evening) = await SeedAsync();
        using var _ = UiCulture.Set("en-US");
        var page = Page(W.DeskA);

        await page.OnGetAsync();

        page.ScopeShiftTypes.Select(s => (s.Id, s.Name)).Should().BeEquivalentTo(new[] { (morning, "Morning"), (evening, "Evening") });
        page.UncoveredShiftTypeNames.Should().Equal("Evening");
    }
}
