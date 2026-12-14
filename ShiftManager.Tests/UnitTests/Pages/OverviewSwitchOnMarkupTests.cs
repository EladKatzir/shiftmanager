using System.Globalization;
using System.Security.Claims;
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
using ShiftManager.Models.Annotations;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FX-6 (OV-02 review M4): the Overview's switch-ON markup was source-pinned only, never rendered. The two period links carry
/// <c>data-cal-nav</c> through a constant <c>HtmlString</c> glued to the end of the link's last attribute
/// (<c>"@Localizer["Previous"]"@prevNavAttr&gt;</c>): it compiles (the switch-off pins render the page), but what it writes with the switch on
/// was only reasoned. This renders the REAL compiled <c>/Calendar/Overview</c> page with the mode builder answering a configuration (the
/// switch on for this page) and asserts the links, the keyboard script and the in-place refresh script.
/// <para>The switch-off twin is <see cref="LegacyNoteSwitchOffPinTests"/> (the same page, the base bytes).</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class OverviewSwitchOnMarkupTests
{
    private static readonly DateOnly Start = new(2099, 1, 3);

    private readonly RazorPartialRenderer _host;

    public OverviewSwitchOnMarkupTests(RazorPartialRenderer host) => _host = host;

    [Fact]
    public async Task WithTheSwitchOn_TheTwoPeriodLinksCarryDataCalNav_AndTheKeyboardScriptIsLinkedOnce()
    {
        var (body, scripts) = await RenderAsync(viewMode: "week");

        body.Should().Contain("title=\"Previous\" data-cal-nav=\"prev\">", "the attribute is glued to the end of the link's last attribute");
        body.Should().Contain("title=\"Next\" data-cal-nav=\"next\">");
        Regex.Matches(body, "data-cal-nav=").Count.Should().Be(2, "one per link, nothing else");
        Regex.Matches(scripts, @"calendar-keyboard-nav\.js").Count.Should().Be(1, "linked once");
    }

    [Fact]
    public async Task InNextSevenDays_TheLinksLeadNowhere_SoTheyCarryNoAttribute_ButTheScriptsAreStillThere()
    {
        var (body, scripts) = await RenderAsync(viewMode: "next7");

        body.Should().NotContain("data-cal-nav=", "an arrow key on the last day must stay on it (OV02f)");
        Regex.Matches(scripts, @"calendar-keyboard-nav\.js").Count.Should().Be(1);
    }

    [Fact]
    public async Task WithTheSwitchOn_TheInPlaceRefreshScript_AndItsStalenessCheck_AreEmittedOnce()
    {
        var (_, scripts) = await RenderAsync(viewMode: "week");

        Regex.Matches(scripts, @"async function refreshCalendarData\(\)").Count.Should().Be(2, "the page's own and the OV-02 one that replaces it");
        Regex.Matches(scripts, @"function overviewChromeIsStale\(").Count.Should().Be(1, "FX-6 M2/M3");
        scripts.Should().Contain("calendar:grid-refreshed").And.Contain("_calendarReloadFallback()");
    }

    // ---- harness: the compiled page, rendered with a mode builder that says "switch on" ---------------------------------------------

    private async Task<(string Body, string Scripts)> RenderAsync(string viewMode)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentCulture = RazorPartialRenderer.DefaultCulture;
        CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;
        try
        {
            const string pagePath = "/Pages/Calendar/Overview.cshtml";
            const string route = "/Calendar/Overview";

            using var scope = _host.Services.CreateScope();
            var builder = new Mock<ICalendarModeConfigBuilder>();
            builder.Setup(b => b.ForOverviewAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<int>(), It.IsAny<bool>()))
                .ReturnsAsync(new AnnotationConfig
                {
                    ScopeKey = "overview:5", CalendarKey = "overview:5", Enabled = true, UserId = 21,
                    Mode = CalendarInteractionMode.Regular, QuickEntryAvailable = false, CanAssign = false
                });
            var services = new WithBuilder(scope.ServiceProvider, builder.Object);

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

            var engine = scope.ServiceProvider.GetRequiredService<IRazorViewEngine>();
            var found = engine.GetPage(executingFilePath: string.Empty, pagePath: pagePath);
            found.Page.Should().NotBeNull("the compiled page is found by the view engine");
            var page = (Page)found.Page;
            var view = engine.GetView(executingFilePath: null, viewPath: pagePath, isMainPage: true).EnsureSuccessful(originalLocations: null).View!;

            var model = ActivatorUtilities.CreateInstance<OverviewModel>(services);
            model.Start = "2099-01-03";
            model.StartDate = Start;
            model.EndDate = Start.AddDays(6);
            model.PreviousStart = "2098-12-27";
            model.NextStart = "2099-01-10";
            model.ViewMode = viewMode;
            model.UsersFilter = "active";
            model.CompanyId = 5;
            model.CompanyName = "Desk 5";

            var viewData = new ViewDataDictionary<OverviewModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model };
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
            var bodyHtml = body.ToString();

            var scripts = string.Empty;
            foreach (var (name, writer) in page.SectionWriters)
            {
                await using var sectionOut = new StringWriter(CultureInfo.InvariantCulture);
                viewContext.Writer = sectionOut;
                await writer();
                if (name == "Scripts")
                    scripts = sectionOut.ToString();
            }

            scripts.Should().NotBeEmpty("the page defines a Scripts section");
            return (bodyHtml, scripts);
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
