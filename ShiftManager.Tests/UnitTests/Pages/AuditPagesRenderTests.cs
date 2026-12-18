using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Models;
using ShiftManager.Pages.Admin;
using ShiftManager.Pages.Owner.Hub;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-24: the two audit pages RENDERED (the real compiled Razor views on the booted app, no layout): the page model is created by
/// the app's own activator (so the resolver's optional constructor parameter is proven to work with no DI registration), filled
/// with rows, and the markup is read back. The source pins in <see cref="AuditLogPageFixesTests"/> say the toggle is a button; this
/// says the views compile and what they write: an inactive person is labelled, the toggle is a keyboard-operable button bound to
/// its (collapsed) details row, a row without details has no toggle, and a named description is HTML-encoded.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class AuditPagesRenderTests
{
    private readonly RazorPartialRenderer _host;

    public AuditPagesRenderTests(RazorPartialRenderer host) => _host = host;

    private static AuditLog Row(int id, string description, string? details = null, string? userAgent = null) => new()
    {
        Id = id, CompanyId = 1, Action = "TestAction", EntityType = "TestEntity", EntityId = 7, Description = description,
        Details = details, UserAgent = userAgent ?? string.Empty, UserDisplayName = "Actor", UserEmail = "actor@test",
        IpAddress = "10.0.0.1", Timestamp = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc)
    };

    private async Task<string> RenderDeskPageAsync(List<AuditLog> rows, Dictionary<int, string> named, List<AppUser> users)
        => await RenderAsync<AuditLogModel>("/Pages/Admin/AuditLog.cshtml", "/Admin/AuditLog", model =>
        {
            model.Users = users;
            model.AuditLogs = rows;
            foreach (var (id, text) in named)
                model.RenderedDescriptions[id] = text;
            model.TotalRecords = rows.Count;
            model.TotalPages = 1;
            model.CurrentPage = 1;
        });

    private async Task<string> RenderOwnerPageAsync(List<AuditLog> rows, Dictionary<int, string> named, List<AuditSearchModel.UserOption> users)
        => await RenderAsync<AuditSearchModel>("/Pages/Owner/Hub/AuditSearch.cshtml", "/Owner/Hub/AuditSearch", model =>
        {
            model.Users = users;
            model.AuditLogs = rows;
            foreach (var (id, text) in named)
                model.RenderedDescriptions[id] = text;
            model.TotalRecords = rows.Count;
            model.TotalPages = 1;
            model.CurrentPage = 1;
        });

    [Fact]
    public async Task DeskPage_Renders_WithAnInactiveLabel_AButtonToggle_AndNoRowOnclick()
    {
        var rows = new List<AuditLog>
        {
            Row(901, "Assigned user 5 to shift instance 9", details: "{\"k\":1}"),
            Row(902, "A row with nothing more to show")
        };
        var users = new List<AppUser>
        {
            new() { Id = 1, DisplayName = "Alef Active", IsActive = true },
            new() { Id = 2, DisplayName = "Bet Inactive", IsActive = false }
        };

        var html = await RenderDeskPageAsync(rows, new() { [901] = "Assigned Five (5) to Nine (9)" }, users);

        html.Should().Contain(">Bet Inactive (Inactive)</option>").And.Contain(">Alef Active</option>");
        html.Should().Contain("aria-expanded=\"false\"").And.Contain("aria-controls=\"details901\"");
        html.Should().Contain("<tr id=\"details901\" hidden class=\"details-row\">");
        html.Should().NotContain("details902", "a row with no details and no user agent has no toggle and no details row");
        html.Should().NotContain("onclick=").And.NotContain("toggleDetails");
        html.Should().Contain("Assigned Five (5) to Nine (9)").And.NotContain("Assigned user 5 to shift instance 9");
    }

    [Fact]
    public async Task DeskPage_ANamedDescription_IsHtmlEncoded()
    {
        var rows = new List<AuditLog> { Row(903, "Edited user 5") };

        var html = await RenderDeskPageAsync(rows, new() { [903] = "Edited <script>alert(1)</script> \"Q\" (5)" }, new());

        html.Should().Contain("Edited &lt;script&gt;alert(1)&lt;/script&gt; &quot;Q&quot; (5)")
            .And.NotContain("<script>alert(1)</script>");
    }

    [Fact]
    public async Task OwnerPage_Renders_WithAnInactiveLabel_AButtonToggle_AndNoRowOnclick()
    {
        var rows = new List<AuditLog>
        {
            Row(911, "Assigned user 5 to shift instance 9", userAgent: "TestAgent/1.0"),
            Row(912, "A row with nothing more to show")
        };
        var users = new List<AuditSearchModel.UserOption>
        {
            new() { Id = 1, DisplayName = "Alef Active", IsActive = true },
            new() { Id = 2, DisplayName = "Bet Inactive", IsActive = false }
        };

        var html = await RenderOwnerPageAsync(rows, new() { [911] = "Assigned Five (5) to Nine (9)" }, users);

        html.Should().Contain(">Bet Inactive (Inactive)</option>").And.Contain(">Alef Active</option>");
        html.Should().Contain("aria-expanded=\"false\"").And.Contain("aria-controls=\"details911\"");
        html.Should().Contain("<tr id=\"details911\" hidden class=\"details-row\">");
        html.Should().NotContain("details912");
        html.Should().NotContain("onclick=").And.NotContain("toggleDetails");
        html.Should().Contain("Assigned Five (5) to Nine (9)");
    }

    [Fact]
    public async Task OwnerPage_ANamedDescription_IsHtmlEncoded()
    {
        var rows = new List<AuditLog> { Row(913, "Edited user 5") };

        var html = await RenderOwnerPageAsync(rows, new() { [913] = "Edited <b>x</b> (5)" }, new());

        html.Should().Contain("Edited &lt;b&gt;x&lt;/b&gt; (5)").And.NotContain("Edited <b>x</b>");
    }

    // PT-26 (B3): the pages write the automatic rows in words, the change table and the hide-automatic option.

    private static AuditLog AutomaticRow(int id)
    {
        var row = Row(id, "Changed shift type 5", details: "{\"v\":1,\"op\":\"Modified\",\"changed\":[\"RowColor\"],\"before\":{\"RowColor\":\"#112233\"},\"after\":{\"RowColor\":\"#445566\"}}");
        row.Action = "Auto:ShiftType:Modified";
        row.EntityType = "ShiftType";
        return row;
    }

    [Fact]
    public async Task DeskPage_AnAutomaticRow_IsLabelledInWords_AndItsChangesAreATable()
    {
        var html = await RenderDeskPageAsync(new List<AuditLog> { AutomaticRow(921) }, new(), new());

        html.Should().Contain("Automatic: Shift Type changed").And.NotContain("Auto:ShiftType:Modified");
        html.Should().Contain("<table class=\"audit-change-table\">").And.Contain("<bdi>#112233</bdi>").And.Contain("<bdi>#445566</bdi>");
    }

    [Fact]
    public async Task OwnerPage_AnAutomaticRow_IsLabelledInWords_AndItsChangesAreATable()
    {
        var html = await RenderOwnerPageAsync(new List<AuditLog> { AutomaticRow(922) }, new(), new());

        html.Should().Contain("Automatic: Shift Type changed").And.NotContain("Auto:ShiftType:Modified");
        html.Should().Contain("<table class=\"audit-change-table\">").And.Contain("<bdi>#112233</bdi>").And.Contain("<bdi>#445566</bdi>");
    }

    [Fact]
    public async Task BothPages_TheHideAutomaticOption_IsOffByDefault_CheckedWhenSet_AndTheLinksCarryIt()
    {
        var rows = new List<AuditLog> { Row(923, "A row") };

        var deskOff = await RenderDeskPageAsync(rows, new(), new());
        var ownerOff = await RenderOwnerPageAsync(rows, new(), new());
        var deskOn = await RenderAsync<AuditLogModel>("/Pages/Admin/AuditLog.cshtml", "/Admin/AuditLog", m =>
        {
            m.HideAutomatic = true; m.AuditLogs = rows; m.TotalRecords = 120; m.TotalPages = 3; m.CurrentPage = 2;
        });
        var ownerOn = await RenderAsync<AuditSearchModel>("/Pages/Owner/Hub/AuditSearch.cshtml", "/Owner/Hub/AuditSearch", m =>
        {
            m.HideAutomatic = true; m.AuditLogs = rows; m.TotalRecords = 120; m.TotalPages = 3; m.CurrentPage = 2;
        });

        foreach (var html in new[] { deskOff, ownerOff, deskOn, ownerOn })
            html.Should().Contain("name=\"HideAutomatic\" value=\"true\"").And.Contain("Hide automatic change records")
                .And.Contain("Changes made by bulk operations appear as one summary row; mass updates and deletes are not recorded change by change.");
        foreach (var html in new[] { deskOff, ownerOff })
            html.Should().NotContain("checked=\"checked\"").And.Contain("handler=ExportCsv").And.Contain("HideAutomatic=False");
        foreach (var html in new[] { deskOn, ownerOn })
        {
            html.Should().Contain("value=\"true\" checked=\"checked\"");
            Regex.Matches(html, "HideAutomatic=True").Count.Should().BeGreaterThanOrEqualTo(5, "the CSV link and the pagination links carry the option");
            html.Should().NotContain("HideAutomatic=False");
        }
    }

    // ---- harness: the compiled page, rendered without a layout -----------------------------------------------------------

    private async Task<string> RenderAsync<TModel>(string pagePath, string route, Action<TModel> arrange) where TModel : PageModel
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentCulture = RazorPartialRenderer.DefaultCulture;
        CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;
        try
        {
            using var scope = _host.Services.CreateScope();
            var services = scope.ServiceProvider;

            var http = new DefaultHttpContext { RequestServices = services };
            var routeData = new RouteData();
            routeData.Values["page"] = route;
            http.SetEndpoint(new Endpoint(requestDelegate: null, EndpointMetadataCollection.Empty, displayName: route));
            var descriptor = new CompiledPageActionDescriptor
            {
                RelativePath = pagePath,
                ViewEnginePath = route,
                RouteValues = new Dictionary<string, string?> { ["page"] = route },
            };
            var actionContext = new ActionContext(http, routeData, descriptor);

            var engine = services.GetRequiredService<IRazorViewEngine>();
            var found = engine.GetPage(executingFilePath: string.Empty, pagePath: pagePath);
            found.Page.Should().NotBeNull("the compiled page is found by the view engine");
            var page = (Page)found.Page;
            var view = engine.GetView(executingFilePath: null, viewPath: pagePath, isMainPage: true).EnsureSuccessful(originalLocations: null).View!;

            // The app's own activator: proves the page can be created with the resolver left to its default (not registered in DI).
            var model = ActivatorUtilities.CreateInstance<TModel>(services);
            arrange(model);

            var viewData = new ViewDataDictionary<TModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model };
            var tempData = new TempDataDictionary(http, services.GetRequiredService<ITempDataProvider>());
            await using var body = new StringWriter(CultureInfo.InvariantCulture);
            var pageContext = new PageContext(actionContext) { ViewData = viewData };
            var viewContext = new ViewContext(pageContext, view, viewData, tempData, body, new HtmlHelperOptions());
            page.PageContext = pageContext;
            page.ViewContext = viewContext;
            model.PageContext = pageContext;
            page.Path = pagePath;
            services.GetRequiredService<IRazorPageActivator>().Activate(page, viewContext);

            await page.ExecuteAsync();
            return body.ToString();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }
}
