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
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FX-6 fix round 1 (review FX-6 M-5): <see cref="ShiftsNoJobTypesHintTests"/> pins the RULE and the source order; this renders the
/// REAL compiled <c>/Calendar/Shifts</c> page for a Workforce molecule without job types that still has its HOME / OFFLINE rows
/// (data and mode configuration from <see cref="ShiftsPageKit"/>, over the real SQLite world) and asserts the markup the user gets:
/// the paragraph is there, above the grid, once, with its text, with the switch on - and not with the switch off.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ShiftsNoJobTypesHintMarkupTests : IAsyncLifetime
{
    private const int Home7 = 980, Offline7 = 981;

    private readonly CalendarAnnotationWorld _world = W.Create();
    private readonly RazorPartialRenderer _host;

    public ShiftsNoJobTypesHintMarkupTests(RazorPartialRenderer host) => _host = host;

    public async Task InitializeAsync()
    {
        await _world.SeedPersonasAsync();
        _world.Db.ShiftTypes.AddRange(
            new ShiftType
            {
                Id = Home7, Key = ShiftType.KEY_HOME, NameEn = "HOME-980", Scope = ShiftScope.Molecule, MoleculeId = W.Molecule7NoJobTypes,
                Start = new TimeOnly(0, 0), End = new TimeOnly(8, 0)
            },
            new ShiftType
            {
                Id = Offline7, Key = ShiftType.KEY_OFFLINE, NameEn = "OFFLINE-981", Scope = ShiftScope.Molecule, MoleculeId = W.Molecule7NoJobTypes,
                Start = new TimeOnly(1, 0), End = new TimeOnly(9, 0)
            });
        await _world.Db.SaveChangesAsync();
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task WithTheSwitchOn_AMoleculeWithoutJobTypes_ThatDrawsItsRows_RendersTheHintOnceAboveTheGrid()
    {
        var html = await RenderPageAsync(switchOn: true, W.Molecule7NoJobTypes, jobTypeId: null);

        var hints = Regex.Matches(html, "<p class=\"cal-empty__message cal-no-jobtypes-hint\" role=\"status\"[^>]*>([^<]*)</p>");
        hints.Count.Should().Be(1, "one paragraph; page length {0}", html.Length);
        hints[0].Groups[1].Value.Should().NotBeNullOrWhiteSpace().And.NotBe("Calendar_Empty_NoJobTypes", "the text is the localized value, not the key");
        var hintAt = hints[0].Index;
        var gridAt = html.IndexOf("class=\"excel-calendar", hintAt, StringComparison.Ordinal);
        gridAt.Should().BeGreaterThan(hintAt, "the grid comes after the hint; markup:\n{0}", html.Length > 3000 ? html[hintAt..Math.Min(html.Length, hintAt + 1500)] : html);
    }

    [Fact]
    public async Task WithTheSwitchOff_TheSamePage_HasNoHintMarkupAtAll()
    {
        var html = await RenderPageAsync(switchOn: false, W.Molecule7NoJobTypes, jobTypeId: null);

        html.Should().NotContain("cal-no-jobtypes-hint").And.NotContain("Calendar_Empty_NoJobTypes");
    }

    [Fact]
    public async Task WithTheSwitchOn_AMoleculeWithJobTypes_HasNoHint()
    {
        var html = await RenderPageAsync(switchOn: true, W.Molecule1, W.Alhut);

        html.Should().NotContain("cal-no-jobtypes-hint");
    }

    // ---- harness: the compiled page over the kit's model, with the kit's mode configuration --------------------------------------------

    private async Task<string> RenderPageAsync(bool switchOn, int moleculeId, int? jobTypeId)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentCulture = RazorPartialRenderer.DefaultCulture;
        CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;
        try
        {
            using var kit = new ShiftsPageKit(_world, W.POwner, switchOn);
            var model = kit.Model(moleculeId, jobTypeId);
            (await model.OnGetAsync()).Should().BeOfType<PageResult>();
            var config = await kit.ModeConfigAsync(model);

            const string pagePath = "/Pages/Calendar/Shifts.cshtml";
            const string route = "/Calendar/Shifts";

            using var scope = _host.Services.CreateScope();
            var builder = new Mock<ICalendarModeConfigBuilder>();
            builder.Setup(b => b.ForShiftsAsync(It.IsAny<System.Security.Claims.ClaimsPrincipal>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<int?>()))
                .ReturnsAsync(config);
            var services = new WithBuilder(scope.ServiceProvider, builder.Object);

            var http = new DefaultHttpContext { RequestServices = services, User = kit.Http.User };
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

            var engine = scope.ServiceProvider.GetRequiredService<IRazorViewEngine>();
            var found = engine.GetPage(executingFilePath: string.Empty, pagePath: pagePath);
            found.Page.Should().NotBeNull("the compiled page is found by the view engine");
            var page = (Page)found.Page;
            var view = engine.GetView(executingFilePath: null, viewPath: pagePath, isMainPage: true).EnsureSuccessful(originalLocations: null).View!;

            var viewData = new ViewDataDictionary<ShiftsModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model };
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

    /// <summary>The request's services, except that the mode builder is the fake (the page injects it with @inject).</summary>
    private sealed class WithBuilder : IServiceProvider
    {
        private readonly IServiceProvider _inner;
        private readonly ICalendarModeConfigBuilder _builder;

        public WithBuilder(IServiceProvider inner, ICalendarModeConfigBuilder builder)
        {
            _inner = inner;
            _builder = builder;
        }

        public object? GetService(Type serviceType) =>
            serviceType == typeof(ICalendarModeConfigBuilder) ? _builder : _inner.GetService(serviceType);
    }
}
