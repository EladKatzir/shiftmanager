using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
/// PT-20: the markup of the rules editor, rendered by the app's real view engine (<see cref="RazorPartialRenderer"/>). The page
/// itself needs <c>_Layout</c>, so the editor lives in the partial <c>_SidebarRulesEditor.cshtml</c> (view model
/// <see cref="SidebarRulesViewModel"/>, built by the real page handler over a real SQLite world). What the Owner sees:
/// the four filters with "All" first; the whole registry tree with one eye checkbox per node; the never-hide nodes disabled with
/// a hint; a hub that holds one marked "partly hideable"; unknown stored keys listed and checked; the header "covers N people";
/// the creator "unknown" when gone; the delete button behind the app's confirm modal; user-controlled text (rule names, user
/// names, keys) only through Razor encoding. Both cultures, no raw resource key on screen.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class SidebarRulesEditorRenderTests : IAsyncLifetime
{
    private const string Partial = "~/Pages/Owner/Hub/_SidebarRulesEditor.cshtml";
    private const string PagePath = "/Owner/Hub/SidebarRules";
    private const int OwnerId = 100;

    private static readonly CultureInfo Hebrew = CultureInfo.GetCultureInfo("he-IL");

    private readonly RazorPartialRenderer _renderer;
    private SidebarRuleWorld _world = null!;

    public SidebarRulesEditorRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public async Task InitializeAsync()
    {
        _world = await SidebarRuleWorld.CreateAsync();
        await _world.AddUserAsync(SidebarRuleWorld.DeskAlhut, 5, 7); // 100: the acting Owner
        _world.Db.RoleTemplates.Add(new RoleTemplate { Id = 5, Key = "Employee", NameKey = "Role_Employee", IsActive = true });
        _world.Db.JobTypes.Add(new JobType { Id = 7, AreaId = 1, Name = "Techno", DisplayName = "Techno", IsActive = true });
        _world.Db.Molecules.Add(new Molecule { Id = SidebarRuleWorld.MoleculeNorth, AreaId = 1, Name = "North", DisplayName = "North" });
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync() => await _world.DisposeAsync();

    private SidebarRulesModel BuildModel(CultureInfo culture)
    {
        var localizer = _renderer.Services.GetRequiredService<IStringLocalizer<SharedResources>>();
        var http = new DefaultHttpContext
        {
            User = NavSidebarRenderKit.SignedIn(OwnerId),
        };
        var model = new SidebarRulesModel(
            _world.NewService(), Mock.Of<INavPreviewService>(), _world.Db, Mock.Of<IAuditLogService>(), localizer,
            NullLogger<SidebarRulesModel>.Instance)
        {
            PageContext = new PageContext { HttpContext = http },
        };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private async Task<string> RenderEditorAsync(int? ruleId = null, CultureInfo? culture = null)
    {
        culture ??= RazorPartialRenderer.DefaultCulture;
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = culture; // the page handler resolves the role-template names in the request culture
        try
        {
            var model = BuildModel(culture);
            await model.OnGetAsync(ruleId);
            return await _renderer.RenderAsync(Partial, model.View, culture, page: PagePath);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static List<string> HiddenKeyBoxes(string html) =>
        Regex.Matches(html, "<input[^>]*name=\"input\\.HiddenKeys\"[^>]*>").Select(m => m.Value).ToList();

    private static string? Attr(string tag, string name)
    {
        var m = Regex.Match(tag, $"\\s{Regex.Escape(name)}=\"([^\"]*)\"");
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
    }

    private static bool Has(string tag, string boolAttr) => Regex.IsMatch(tag, $"\\s{boolAttr}(\\s|=|/|>)");

    private static IEnumerable<NavNode> All(IEnumerable<NavNode> nodes) => nodes.SelectMany(n => new[] { n }.Concat(All(n.ChildNodes)));

    [Fact]
    public void ThePartial_IsReachableFromThePage_AndTheServicesResolveFromTheBootedApp()
    {
        _renderer.CanFindPartialFrom(PagePath, "_SidebarRulesEditor").Should().BeTrue();
        using var scope = _renderer.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<INavPreviewService>().Should().BeOfType<NavPreviewService>();
        scope.ServiceProvider.GetRequiredService<ISidebarRuleService>().Should().BeOfType<SidebarRuleService>();
    }

    [Fact]
    public async Task TheEditor_OffersEveryNodeOfTheRegistry_OneEyeBoxEach_NeverHideOnesDisabled()
    {
        var html = await RenderEditorAsync();

        var boxes = HiddenKeyBoxes(html);
        var keys = boxes.Select(b => Attr(b, "value")!).ToList();
        keys.Should().Equal(All(NavRegistry.Root).Select(n => n.LocKey), "every node, in display order, one box each");
        foreach (var box in boxes)
        {
            var key = Attr(box, "value")!;
            Has(box, "disabled").Should().Be(NavTreeFilter.NeverHideKeys.Contains(key), $"{key}: only the never-hide pages are disabled");
            Has(box, "checked").Should().BeFalse("a new rule hides nothing yet");
            Attr(box, "type").Should().Be("checkbox");
        }
        html.Should().Contain("data-key=\"Nav2_Home\"");
    }

    [Fact]
    public async Task HubsThatHoldAProtectedPage_AreMarkedPartlyHideable_OthersAreNot()
    {
        var html = await RenderEditorAsync();

        var expected = All(NavRegistry.Root)
            .Where(n => n.IsGroup && !NavTreeFilter.IsNeverHide(n) && All(n.ChildNodes).Any(NavTreeFilter.IsNeverHide))
            .Select(n => n.LocKey).ToList();
        expected.Should().Contain(new[] { "Nav2_People", "Nav2_Access", "Nav2_Insights", "Nav2_System" }).And.NotContain("Nav2_Scheduling");
        Regex.Matches(html, "data-partly-hideable=\"([^\"]*)\"").Select(m => m.Groups[1].Value).Should().BeEquivalentTo(expected);
        WebUtility.HtmlDecode(html).Should().Contain("Owner pages stay", "the hint says what 'partly hideable' means");
    }

    [Fact]
    public async Task ARulesHiddenKeys_AreChecked_AndAnUnknownKeyIsListedAsAnUnknownItem_Encoded()
    {
        const string evil = "<img src=x onerror=alert(1)>";
        var rule = await _world.AddRuleAsync("Oren \"quoted\" <b>bold</b>", 5, 7, SidebarRuleWorld.MoleculeNorth, SidebarRuleWorld.DeskTzafona,
            "Nav2_Approvals", evil);

        var html = await RenderEditorAsync(rule.Id);

        var boxes = HiddenKeyBoxes(html);
        boxes.Where(b => Has(b, "checked")).Select(b => Attr(b, "value")).Should().BeEquivalentTo("Nav2_Approvals", evil);
        html.Should().NotContain("<img src=x", "an unknown key is output encoded");
        html.Should().NotContain("<b>bold</b>", "a rule name is output encoded");
        WebUtility.HtmlDecode(html).Should().Contain("Oren \"quoted\" <b>bold</b>").And.Contain("Unknown item");
        Regex.Matches(html, "class=\"[^\"]*sr-unknown[^\"]*\"").Should().HaveCount(1);
        html.Should().NotContain("<script", "no script is ever emitted into the editor's own markup");
    }

    [Fact]
    public async Task TheFilters_AreFourSelects_AllFirst_AndTheRulesValuesAreSelected()
    {
        var rule = await _world.AddRuleAsync("Filters", 5, 7, SidebarRuleWorld.MoleculeNorth, SidebarRuleWorld.DeskTzafona, "Nav2_Approvals");

        var html = await RenderEditorAsync(rule.Id);

        foreach (var field in new[] { "RoleTemplateId", "JobTypeId", "MoleculeId", "DeskCompanyId" })
        {
            var select = Regex.Match(html, $"<select[^>]*name=\"input\\.{field}\"[^>]*>.*?</select>", RegexOptions.Singleline);
            select.Success.Should().BeTrue($"the {field} filter is a select");
            var options = Regex.Matches(select.Value, "<option[^>]*>").Select(m => m.Value).ToList();
            Attr(options[0], "value").Should().Be(string.Empty, "the first option is 'All' (null = all)");
            options.Should().HaveCountGreaterThan(1);
        }
        Regex.Match(html, "<option[^>]*value=\"5\"[^>]*>").Value.Should().Contain("selected");
        Regex.Match(html, "<option[^>]*value=\"7\"[^>]*>").Value.Should().Contain("selected");
        Regex.Match(html, "<option[^>]*value=\"10\"[^>]*>").Value.Should().Contain("selected");
        Regex.Match(html, $"<select[^>]*name=\"input\\.DeskCompanyId\"[^>]*>.*?</select>", RegexOptions.Singleline).Value
            .Should().MatchRegex($"<option[^>]*value=\"{SidebarRuleWorld.DeskTzafona}\"[^>]*selected");
    }

    [Fact]
    public async Task TheHeader_SaysHowManyPeopleTheRuleCovers()
    {
        await _world.AddUserAsync(SidebarRuleWorld.DeskAlhut, 5, 7);
        await _world.AddUserAsync(SidebarRuleWorld.DeskAlhut, 5, 7);
        var rule = await _world.AddRuleAsync("Covers", 5, null, null, null, "Nav2_Approvals");

        var html = WebUtility.HtmlDecode(await RenderEditorAsync(rule.Id));

        html.Should().MatchRegex("Covers\\s*(<[^>]+>\\s*)?3(\\s*<[^>]+>)?\\s*people", "the Owner (role 5) and two more");
        html.Should().Contain("data-covers-many=", "the script re-renders the count in the same words");
    }

    [Fact]
    public async Task ARuleWhoseCreatorIsGone_ShowsUnknown_AndEachRuleHasEditAndAConfirmedDelete()
    {
        var rule = await _world.AddRuleAsync("Orphan", null, null, null, null, "Nav2_Approvals");
        await _world.AddRuleAsync("Second", null, null, null, null, "Requests");
        await _world.Db.SidebarHideRules.Where(r => r.Id == rule.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedByUserId, 999999));

        var html = await RenderEditorAsync();

        var decoded = WebUtility.HtmlDecode(html);
        decoded.Should().MatchRegex("Orphan[\\s\\S]*?Unknown");
        Regex.Matches(html, "<form[^>]*data-confirm-modal[^>]*>").Should().HaveCount(2, "one confirmed delete form per rule");
        foreach (System.Text.RegularExpressions.Match form in Regex.Matches(html, "<form[^>]*data-confirm-modal[^>]*>[\\s\\S]*?</form>"))
        {
            form.Value.Should().Contain("handler=DeleteRule").And.Contain("name=\"ruleId\"").And.Contain("__RequestVerificationToken");
        }
        html.Should().Contain("ruleId=" + rule.Id, "each rule has an edit link");
    }

    [Fact]
    public async Task TheSaveForm_PostsToTheSaveHandler_WithAnAntiforgeryToken_AndNoInlineHandlers()
    {
        var html = await RenderEditorAsync();

        var form = Regex.Match(html, "<form[^>]*handler=SaveRule[^>]*>[\\s\\S]*?</form>");
        form.Success.Should().BeTrue();
        form.Value.Should().Contain("method=\"post\"").And.Contain("__RequestVerificationToken");
        html.Should().NotMatchRegex("\\son(click|change|input|submit)=", "no inline event handlers: the page's script wires them (CSP)");
        html.Should().Contain("id=\"sidebarRulesEditor\"").And.Contain("data-covers-many=");
    }

    [Fact]
    public async Task TheEditor_ShowsTheErrorMessage_WhenTheSaveWasRefused()
    {
        var model = BuildModel(RazorPartialRenderer.DefaultCulture);
        await model.OnPostSaveRuleAsync(new SidebarRulesModel.RuleInput
        {
            Name = "Lock out",
            HiddenKeys = new List<string> { "Nav2_Home", "Nav2_Approvals" },
        });

        var html = WebUtility.HtmlDecode(await _renderer.RenderAsync(Partial, model.View, page: PagePath));

        html.Should().Contain("role=\"alert\"");
        html.Should().Contain("cannot be hidden");
        html.Should().Contain("Home", "the refused item is named");
        HiddenKeyBoxes(html).Where(b => Has(b, "checked")).Select(b => Attr(b, "value")).Should().Contain("Nav2_Approvals");
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task TheEditor_ShowsNoRawResourceKey_InEitherCulture(string cultureName)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        var rule = await _world.AddRuleAsync("Both", 5, 7, SidebarRuleWorld.MoleculeNorth, SidebarRuleWorld.DeskAlhut, "Nav2_Approvals", "Gone");

        var html = WebUtility.HtmlDecode(await RenderEditorAsync(rule.Id, culture));

        html.Should().NotContain("SidebarRules_", "every string of the editor is localized");
        html.Should().NotMatchRegex(">\\s*Nav2_[A-Za-z_]+\\s*<", "a navigation title is localized, never its key");
        if (cultureName == "he-IL")
        {
            html.Should().Contain("דסק", "the Hebrew word for 'company' is desk");
            html.Should().Contain("הכל");
        }
    }

    [Fact]
    public void TheEditorViews_NeverOutputUserTextRaw()
    {
        var root = RepoRoot();
        foreach (var file in new[] { "Pages/Owner/Hub/SidebarRules.cshtml", "Pages/Owner/Hub/_SidebarRulesEditor.cshtml" })
        {
            var source = File.ReadAllText(Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar)));
            source.Should().NotContain("Html.Raw", $"{file}: rule names, user names and keys go through Razor encoding");
            source.Should().NotContain("@Html.Raw");
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShiftManager.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("ShiftManager.csproj not found above the test output");
    }
}
