using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Pages.Admin.HomeTypes;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// /Admin/HomeTypes for a מפ"צ who has never seen it: there is an Edit button on every rotation, a short explanation with a worked
/// example sits under the title, the rotation summary and every message are in the user's language, the date-range generator is tucked
/// into a collapsed "Advanced" section, and a rotation can not be saved without a name, a day and a week.
/// The page's parts are partial views (rendered here); the handlers are driven like HomeTypesIdorTests drives them.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class HomeTypesPageUsabilityTests : IDisposable
{
    private const string Dir = "~/Pages/Admin/HomeTypes/";
    private const string PageRoute = "/Admin/HomeTypes/Index";
    private const int Caller = 100;
    private const int Molecule = 1;
    private const int Company = 1;
    private const string GrantKey = "ManageHomeTypes";
    private static readonly DateOnly Anchor = new(2026, 1, 5);
    private static readonly Regex Hebrew = new("[֐-׿]", RegexOptions.Compiled);

    private readonly RazorPartialRenderer _renderer;
    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IGrantService> _grants = new();
    private readonly CultureInfo _savedUi = CultureInfo.CurrentUICulture;

    public HomeTypesPageUsabilityTests(RazorPartialRenderer renderer)
    {
        _renderer = renderer;
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        _db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        _db.Molecules.Add(new Molecule { Id = Molecule, AreaId = 1, Name = "M1", DisplayName = "M1" });
        _db.Companies.Add(new Company { Id = Company, MoleculeId = Molecule, Name = "C1", DisplayName = "C1" });
        _db.SaveChanges();
        _grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(Caller, GrantKey)).ReturnsAsync(new List<int> { Molecule });
    }

    public void Dispose()
    {
        CultureInfo.CurrentUICulture = _savedUi;
        _db.Dispose();
        _conn.Dispose();
    }

    // ------------------------------------------------------------ fixtures

    private IStringLocalizer<SharedResources> RealLocalizer()
    {
        using var scope = _renderer.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IStringLocalizer<SharedResources>>();
    }

    private IndexModel BuildModel(bool realLocalizer = false)
    {
        IStringLocalizer<SharedResources> localizer;
        if (realLocalizer)
        {
            localizer = RealLocalizer();
        }
        else
        {
            var loc = new Mock<IStringLocalizer<SharedResources>>();
            loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
            loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, a) => new LocalizedString(k, k + ":" + string.Join("|", a)));
            localizer = loc.Object;
        }

        var service = new HomeTypeService(_db, NullLogger<HomeTypeService>.Instance, Mock.Of<IShiftBroadcaster>());
        var model = new IndexModel(_db, service, Mock.Of<ICompanyContext>(), NullLogger<IndexModel>.Instance, localizer, _grants.Object);
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Caller.ToString()) }, "test")) };
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private HomeType AddHomeType(string name, string? nameHe = null, int cycle = 4, DayOfWeek[]? days = null, int[]? weeks = null)
    {
        var rule = new DerivedRotationRule(cycle, (days ?? new[] { DayOfWeek.Sunday, DayOfWeek.Monday }).ToList(), (weeks ?? new[] { 1 }).ToList(), Anchor, null, null);
        var ht = new HomeType { CompanyId = Company, MoleculeId = Molecule, Name = name, NameHe = nameHe, IsActive = true, CreatedBy = Caller, DerivedRule = JsonSerializer.Serialize(rule) };
        _db.HomeTypes.Add(ht);
        _db.SaveChanges();
        return ht;
    }

    /// <summary>A page model whose list is loaded the way OnGet loads it (through the service), ready to render a partial.</summary>
    private async Task<IndexModel> ListedModelAsync()
    {
        var model = BuildModel();
        model.MoleculeId = Molecule;
        var service = new HomeTypeService(_db, NullLogger<HomeTypeService>.Instance);
        model.HomeTypes = await service.GetHomeTypesAsync(Molecule);
        return model;
    }

    private Task<string> RenderAsync(string partial, object? model, string culture = "en-US")
        => _renderer.RenderAsync(Dir + partial + ".cshtml", model, new CultureInfo(culture), PageRoute);

    private static string Decoded(string html) => System.Net.WebUtility.HtmlDecode(html);

    // ------------------------------------------------------------ the list

    [Fact]
    public async Task Table_RendersAnEditButtonPerHomeType_CarryingTheRuleToPrefillTheEditor()
    {
        var a = AddHomeType("Round A", "סבב א", 4, new[] { DayOfWeek.Sunday, DayOfWeek.Monday }, new[] { 1 });
        AddHomeType("Round B", null, 2, new[] { DayOfWeek.Friday }, new[] { 0, 1 });
        var model = await ListedModelAsync();

        var html = Decoded(await RenderAsync("_HomeTypesTable", model));

        Regex.Matches(html, "data-home-type-edit").Count.Should().Be(2, "one Edit button per rotation");
        html.Should().Contain($"data-home-type-id=\"{a.Id}\"")
            .And.Contain("data-name=\"Round A\"").And.Contain("data-name-he=\"סבב א\"")
            .And.Contain("data-cycle-weeks=\"4\"").And.Contain("data-home-days=\"0,1\"").And.Contain("data-week-offsets=\"1\"")
            .And.Contain("data-anchor=\"2026-01-05\"");
        html.Should().Contain("data-cycle-weeks=\"2\"").And.Contain("data-home-days=\"5\"").And.Contain("data-week-offsets=\"0,1\"");
    }

    [Fact]
    public async Task Table_NoGenerateButtonPerRow_TheGeneratorIsInTheAdvancedSection()
    {
        AddHomeType("Round A");
        var model = await ListedModelAsync();

        var html = await RenderAsync("_HomeTypesTable", model);

        html.Should().NotContain("showGenerateDialog", "the per-row Generate button is gone; sync keeps the calendar up to date");
    }

    [Fact]
    public async Task Table_CycleSummary_IsEnglishInEnglish()
    {
        AddHomeType("Round A", null, 4, new[] { DayOfWeek.Sunday, DayOfWeek.Monday }, new[] { 1 });
        var model = await ListedModelAsync();

        var html = Decoded(await RenderAsync("_HomeTypesTable", model, "en-US"));

        html.Should().Contain("4-week cycle").And.Contain("Sunday").And.Contain("Monday").And.Contain("Week 2");
        Hebrew.IsMatch(html).Should().BeFalse("an English page has no Hebrew in it unless a name is Hebrew");
    }

    [Fact]
    public async Task Table_CycleSummary_IsHebrewInHebrew()
    {
        AddHomeType("Round A", null, 4, new[] { DayOfWeek.Sunday, DayOfWeek.Monday }, new[] { 1 });
        var model = await ListedModelAsync();

        var html = Decoded(await RenderAsync("_HomeTypesTable", model, "he-IL"));

        html.Should().Contain("יום ראשון").And.Contain("יום שני").And.Contain("שבוע 2").And.Contain("עריכה");
        html.Should().NotContain("4-week").And.NotContain("Sun/Mon").And.NotContain("Week 2").And.NotContain(">Edit<");
    }

    [Fact]
    public async Task Table_WithNoHomeTypes_RendersTheEmptyStateAndNoTable()
    {
        var model = await ListedModelAsync();

        var html = await RenderAsync("_HomeTypesTable", model);

        html.Should().NotContain("data-home-type-edit");
        html.Should().Contain("empty-state");
    }

    // ------------------------------------------------------------ the explanation

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task HowItWorks_IsACollapsedPanel_InBothLanguages_WithNoMissingKey(string culture)
    {
        var html = Decoded(await RenderAsync("_HowItWorks", null, culture));

        html.Should().Contain("<details").And.NotContain("<details open");
        html.Should().NotContain("HomeTypes_HowItWorks", "a missing resx key renders as its own name");
        Hebrew.IsMatch(html).Should().Be(culture == "he-IL");
        Regex.Matches(html, "<p[ >]").Count.Should().BeGreaterThanOrEqualTo(2, "the rule explanation and the behaviour sentences are separate paragraphs");
    }

    [Fact]
    public async Task HowItWorks_English_HasTheWorkedExample()
    {
        var html = Decoded(await RenderAsync("_HowItWorks", null, "en-US"));

        html.Should().Contain("four-week cycle").And.Contain("Sunday and Monday of week 2");
        html.Should().Contain("never overwritten");
    }

    // ------------------------------------------------------------ the editor card

    [Fact]
    public async Task Editor_IsOneFormForBothModes_WithEveryRuleField()
    {
        var model = BuildModel();
        model.MoleculeId = Molecule;

        var html = Decoded(await RenderAsync("_RuleEditor", model));

        html.Should().Contain("id=\"home-type-form\"").And.Contain("name=\"EditId\"").And.Contain("name=\"CreateMoleculeId\"")
            .And.Contain("name=\"Name\"").And.Contain("name=\"NameHe\"").And.Contain("name=\"RuleCycleWeeks\"").And.Contain("name=\"RuleAnchor\"");
        Regex.Matches(html, "name=\"RuleHomeDays\"").Count.Should().Be(7);
        html.Should().Contain("rule-preview-calendar");
    }

    [Fact]
    public async Task Editor_WeekLabels_AreLocalized()
    {
        var model = BuildModel();
        model.MoleculeId = Molecule;

        var hebrew = Decoded(await RenderAsync("_RuleEditor", model, "he-IL"));
        var english = Decoded(await RenderAsync("_RuleEditor", model, "en-US"));

        hebrew.Should().Contain("שבוע 1").And.NotContain("Week 1");
        english.Should().Contain("Week 1");
    }

    // ------------------------------------------------------------ advanced

    [Fact]
    public async Task Advanced_GenerateSection_IsCollapsed_AndListsTheHomeTypes()
    {
        AddHomeType("Round A");
        var model = await ListedModelAsync();

        var html = Decoded(await RenderAsync("_AdvancedGenerate", model));

        html.Should().Contain("<details").And.NotContain("<details open");
        html.Should().Contain("name=\"GenerateHomeTypeId\"").And.Contain("Round A").And.Contain("name=\"GenerateMode\"");
    }

    [Fact]
    public async Task Advanced_GenerateForm_AsksForConfirmation_BeforeAnythingIsOverwritten()
    {
        AddHomeType("Round A");
        var model = await ListedModelAsync();

        var html = Decoded(await RenderAsync("_AdvancedGenerate", model));

        html.Should().Contain("<form method=\"post\"").And.Contain("data-confirm-modal")
            .And.Contain("data-confirm-message=\"Create the home days").And.Contain("data-confirm-level=\"warning\"",
                "\"Overwrite all\" replaces days added by hand; nobody is to do that by accident");
    }

    [Fact]
    public void Advanced_OverwriteConfirmation_ExistsInBothLanguages_AndTheHebrewOneIsHebrew()
    {
        foreach (var culture in new[] { "en-US", "he-IL" })
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var localizer = RealLocalizer();
            var message = localizer["HomeType_ConfirmGenerate"].Value;
            localizer["HomeType_ConfirmGenerate"].ResourceNotFound.Should().BeFalse(culture);
            localizer["HomeType_ConfirmGenerate_Title"].ResourceNotFound.Should().BeFalse(culture);
            localizer["Generate"].ResourceNotFound.Should().BeFalse(culture + ": the Generate button and the confirm button use this key");
            message.Length.Should().BeGreaterThan(40, culture);
            if (culture == "he-IL") Hebrew.IsMatch(message).Should().BeTrue("the Hebrew UI gets a Hebrew warning");
        }
    }

    [Fact]
    public async Task Table_ARotationHoldingSomebodyMoreSenior_HasNoEditSwitchOffOrDeleteButtons_ButAnExplanation()
    {
        var locked = AddHomeType("Round A");
        var open = AddHomeType("Round B");
        var model = await ListedModelAsync();
        model.LockedHomeTypeIds = new HashSet<int> { locked.Id };

        var html = Decoded(await RenderAsync("_HomeTypesTable", model));

        Regex.Matches(html, "data-home-type-edit").Count.Should().Be(1, "only the rotation the viewer may change keeps its Edit button");
        html.Should().Contain($"data-home-type-id=\"{open.Id}\"").And.NotContain($"data-home-type-id=\"{locked.Id}\"");
        html.Should().Contain("home-types-table__locked").And.Contain("HomeType_LockedBySenior");
        html.Should().Contain($"name=\"id\" value=\"{open.Id}\"", "the open rotation keeps its Deactivate / Delete forms");
        html.Should().NotContain($"name=\"id\" value=\"{locked.Id}\"", "no Deactivate / Delete form for the locked rotation");
    }

    [Fact]
    public async Task Table_UserRows_OfferOverrideAndRemoveOnlyForPeopleTheViewerMayActOn()
    {
        var a = AddHomeType("Round A");
        var model = await ListedModelAsync();
        model.AssignedUsersPerHomeType = new Dictionary<int, List<IndexModel.AssignedUserInfo>>
        {
            [a.Id] = new() { new IndexModel.AssignedUserInfo(5, "Peer"), new IndexModel.AssignedUserInfo(6, "Senior") }
        };
        model.ActableUserIds = new HashSet<int> { 5 };

        var html = Decoded(await RenderAsync("_HomeTypesTable", model));

        html.Should().Contain("data-user-id=\"5\"").And.Contain("name=\"UnassignUserId\" value=\"5\"");
        html.Should().NotContain("data-user-id=\"6\"").And.NotContain("name=\"UnassignUserId\" value=\"6\"");
        html.Should().Contain("Senior", "the person is still listed: only the buttons that would end in a refusal are hidden");
    }

    [Fact]
    public async Task Advanced_EveryRotationLocked_RendersNoGenerator()
    {
        var a = AddHomeType("Round A");
        var model = await ListedModelAsync();
        model.LockedHomeTypeIds = new HashSet<int> { a.Id };

        var html = await RenderAsync("_AdvancedGenerate", model);

        html.Should().NotContain("name=\"GenerateHomeTypeId\"");
    }

    // ------------------------------------------------------------ service

    [Fact]
    public async Task GetHomeTypes_ReturnsTheRuleFields_ForThePrefill()
    {
        var a = AddHomeType("Round A", null, 3, new[] { DayOfWeek.Tuesday }, new[] { 0, 2 });
        var service = new HomeTypeService(_db, NullLogger<HomeTypeService>.Instance);

        var dto = (await service.GetHomeTypesAsync(Molecule)).Single(d => d.Id == a.Id);

        dto.CycleWeeks.Should().Be(3);
        dto.HomeDays.Should().Equal(DayOfWeek.Tuesday);
        dto.WeekOffsets.Should().Equal(0, 2);
        dto.Anchor.Should().Be(Anchor);
    }

    // ------------------------------------------------------------ handlers: localized messages

    [Fact]
    public async Task Handlers_UseLocalizedMessages_InHebrew()
    {
        CultureInfo.CurrentUICulture = new CultureInfo("he-IL");
        var ht = AddHomeType("Round A");
        var messages = new List<(string Handler, string? Text)>();

        var create = BuildModel(realLocalizer: true);
        create.CreateMoleculeId = Molecule; create.Name = "New"; create.RuleHomeDays = new List<DayOfWeek> { DayOfWeek.Monday }; create.RuleWeekOffsets = new List<int> { 0 };
        await create.OnPostCreateAsync();
        messages.Add(("Create", create.TempData["SuccessMessage"] as string));

        var edit = BuildModel(realLocalizer: true);
        edit.EditId = ht.Id; edit.Name = "Round A2"; edit.RuleHomeDays = new List<DayOfWeek> { DayOfWeek.Monday }; edit.RuleWeekOffsets = new List<int> { 0 };
        await edit.OnPostEditAsync();
        messages.Add(("Edit", edit.TempData["SuccessMessage"] as string));

        var user = new AppUser { CompanyId = Company, Email = "u1@example.test", DisplayName = "U1", HomeTypeId = ht.Id };
        _db.Users.Add(user); _db.SaveChanges();
        var assign = BuildModel(realLocalizer: true);
        assign.AssignHomeTypeId = ht.Id; assign.AssignUserIds = user.Id.ToString();
        await assign.OnPostAssignUsersAsync();
        messages.Add(("Assign", assign.TempData["SuccessMessage"] as string));

        var unassign = BuildModel(realLocalizer: true);
        unassign.UnassignHomeTypeId = ht.Id; unassign.UnassignUserId = user.Id;
        await unassign.OnPostUnassignUserAsync();
        messages.Add(("Unassign", unassign.TempData["SuccessMessage"] as string));

        var noUsers = BuildModel(realLocalizer: true);
        noUsers.GenerateHomeTypeId = ht.Id;
        await noUsers.OnPostGenerateAsync();
        messages.Add(("GenerateNoUsers", noUsers.TempData["ErrorMessage"] as string));

        var delete = BuildModel(realLocalizer: true);
        await delete.OnPostDeleteAsync(ht.Id);
        messages.Add(("Delete", delete.TempData["SuccessMessage"] as string));

        foreach (var (handler, text) in messages)
        {
            text.Should().NotBeNullOrWhiteSpace($"{handler} flashes a message");
            Hebrew.IsMatch(text!).Should().BeTrue($"{handler}'s message must be Hebrew in a Hebrew UI, was: {text}");
            text.Should().NotMatchRegex("^HomeTypes?_", $"{handler}: a missing resx key renders as its own name");
        }
    }

    [Fact]
    public async Task Handlers_UseEnglishMessages_InEnglish()
    {
        CultureInfo.CurrentUICulture = new CultureInfo("en-US");
        var delete = BuildModel(realLocalizer: true);
        var ht = AddHomeType("Round A");

        await delete.OnPostDeleteAsync(ht.Id);

        (delete.TempData["SuccessMessage"] as string).Should().Be("Deleted");
    }

    // ------------------------------------------------------------ handlers: validation

    private static void FillRule(IndexModel model, int[]? weeks = null, DayOfWeek[]? days = null)
    {
        model.RuleCycleWeeks = 2;
        model.RuleHomeDays = (days ?? new[] { DayOfWeek.Monday }).ToList();
        model.RuleWeekOffsets = (weeks ?? new[] { 0 }).ToList();
        model.RuleAnchor = Anchor;
    }

    [Fact]
    public async Task Create_WithoutAName_IsRefused_WithAMessage_AndCreatesNothing()
    {
        var model = BuildModel();
        model.CreateMoleculeId = Molecule; model.Name = "   ";
        FillRule(model);

        var result = await model.OnPostCreateAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        model.TempData["ErrorMessage"].Should().Be("HomeTypes_NameRequired");
        (await _db.HomeTypes.IgnoreQueryFilters().CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Create_WithoutADayOrWithoutAWeek_IsRefused(bool noDays, bool noWeeks)
    {
        var model = BuildModel();
        model.CreateMoleculeId = Molecule; model.Name = "Round";
        FillRule(model, weeks: noWeeks ? Array.Empty<int>() : null, days: noDays ? Array.Empty<DayOfWeek>() : null);

        await model.OnPostCreateAsync();

        model.TempData["ErrorMessage"].Should().Be("HomeTypes_RuleIncomplete");
        (await _db.HomeTypes.IgnoreQueryFilters().CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Create_WithOnlyWeeksOutsideTheCycle_IsRefused()
    {
        var model = BuildModel();
        model.CreateMoleculeId = Molecule; model.Name = "Round";
        FillRule(model, weeks: new[] { 5 }); // the cycle is 2 weeks: week index 5 does not exist, nothing would be chosen

        await model.OnPostCreateAsync();

        model.TempData["ErrorMessage"].Should().Be("HomeTypes_RuleIncomplete");
    }

    [Fact]
    public async Task Edit_WithoutDays_IsRefused_AndTheRuleIsKept()
    {
        var ht = AddHomeType("Round A");
        var before = ht.DerivedRule;
        var model = BuildModel();
        model.EditId = ht.Id; model.Name = "Renamed";
        FillRule(model, days: Array.Empty<DayOfWeek>());

        await model.OnPostEditAsync();

        model.TempData["ErrorMessage"].Should().Be("HomeTypes_RuleIncomplete");
        var after = await _db.HomeTypes.IgnoreQueryFilters().AsNoTracking().SingleAsync(h => h.Id == ht.Id);
        after.DerivedRule.Should().Be(before);
        after.Name.Should().Be("Round A");
    }

    [Fact]
    public async Task Edit_TakesTheNameFromTheEditorCard()
    {
        var ht = AddHomeType("Round A");
        var model = BuildModel();
        model.EditId = ht.Id; model.Name = "Round A (new)"; model.NameHe = "סבב א חדש";
        FillRule(model);

        await model.OnPostEditAsync();

        var after = await _db.HomeTypes.IgnoreQueryFilters().AsNoTracking().SingleAsync(h => h.Id == ht.Id);
        after.Name.Should().Be("Round A (new)");
        after.NameHe.Should().Be("סבב א חדש");
    }

    // ------------------------------------------------------------ banner / resync

    [Fact]
    public async Task Banner_IsOnlyForARotationWithUsers_ThatIsOutOfDate()
    {
        AddHomeType("Empty"); // never generated, nobody on it: nothing to regenerate
        var withUsers = AddHomeType("Busy");
        _db.Users.Add(new AppUser { CompanyId = Company, Email = "b1@example.test", DisplayName = "B1", HomeTypeId = withUsers.Id });
        _db.SaveChanges();
        var model = BuildModel();
        model.MoleculeId = Molecule;

        await model.OnGetAsync();

        model.Banners.Single(b => b.Name == "Empty").NeedsRegen.Should().BeFalse();
        model.Banners.Single(b => b.Name == "Busy").NeedsRegen.Should().BeTrue("it has a user and was never generated");
    }

    [Fact]
    public async Task Resync_BringsTheRotationsCalendarRowsUpToDate_AndClearsTheBanner()
    {
        var ht = AddHomeType("Busy", null, 1, new[] { DayOfWeek.Wednesday }, new[] { 0 });
        var user = new AppUser { CompanyId = Company, Email = "r1@example.test", DisplayName = "R1", HomeTypeId = ht.Id };
        _db.Users.Add(user); _db.SaveChanges();
        var model = BuildModel();

        var result = await model.OnPostResyncAsync(ht.Id);

        result.Should().BeOfType<RedirectToPageResult>();
        (await _db.ShiftAssignments.IgnoreQueryFilters().CountAsync(a => a.UserId == user.Id)).Should().BeGreaterThan(0);
        var reloaded = BuildModel(); reloaded.MoleculeId = Molecule;
        await reloaded.OnGetAsync();
        reloaded.Banners.Single().NeedsRegen.Should().BeFalse();
    }

    [Fact]
    public async Task Resync_ForAMoleculeOutsideTheCallersScope_IsForbidden()
    {
        var ht = AddHomeType("Busy");
        _grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(Caller, GrantKey)).ReturnsAsync(new List<int>());

        var result = await BuildModel().OnPostResyncAsync(ht.Id);

        result.Should().BeOfType<ForbidResult>();
    }
}
