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
using ShiftManager.Data.SeedData;
using ShiftManager.Models.Annotations;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-10 (owner question Q15 = A; sweep target 7): <c>/Calendar/Team</c> renders the same grid as the other calendars (every cell is
/// focusable) and loads Quick Entry, but not <c>calendar-keyboard-nav.js</c>, so a keyboard user could Tab onto a cell and neither move
/// with the arrows nor press Enter. The page now links the script - with the annotation switch ON only, exactly as the Overview does
/// (<c>Overview.cshtml</c>, OV-02) - before <c>calendar-quick-entry.js</c> (the script looks Quick Entry and the mode router up at event
/// time, so the order is a convention, not a dependency).
/// <list type="bullet">
/// <item>switch ON (the page's mode builder answers a configuration): the script is in the Scripts section exactly once, before Quick Entry;</item>
/// <item>switch OFF (the application's own builder, which answers null while the switch is off): no tag, and the Scripts section is
/// the BASE bytes - the same SHA-256 <see cref="LegacyNoteSwitchOffPinTests.PinTeamEmptyScripts"/> pins.</item>
/// </list>
/// This renders the REAL compiled <c>/Calendar/Team</c> page, as <see cref="OverviewSwitchOnMarkupTests"/> does for the Overview.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class TeamKeyboardNavScriptTests
{
    private static readonly DateOnly Start = new(2099, 1, 3);

    private readonly RazorPartialRenderer _host;

    public TeamKeyboardNavScriptTests(RazorPartialRenderer host) => _host = host;

    [Fact]
    public async Task WithTheSwitchOn_TheKeyboardScriptIsLinkedOnce_BeforeQuickEntry()
    {
        var scripts = await RenderScriptsAsync(switchOn: true);

        Regex.Matches(scripts, @"calendar-keyboard-nav\.js").Count.Should().Be(1, "linked once");
        Regex.Matches(scripts, @"calendar-quick-entry\.js").Count.Should().Be(1, "the premise: Quick Entry is on the page");
        scripts.IndexOf("calendar-keyboard-nav.js", StringComparison.Ordinal).Should()
            .BeLessThan(scripts.IndexOf("calendar-quick-entry.js", StringComparison.Ordinal), "before Quick Entry, as on the Overview");
    }

    [Fact]
    public async Task WithTheSwitchOff_NoKeyboardScriptIsLinked_AndTheScriptsAreTheBaseBytes()
    {
        var scripts = await RenderScriptsAsync(switchOn: false);

        scripts.Should().NotContain("calendar-keyboard-nav.js", "with the switch off Team keeps today's keys (none)");
        scripts.Should().Contain("calendar-quick-entry.js", "the premise: it is the Team page's Scripts section");
        var actual = LegacyNoteSwitchOffPinTests.Sha(scripts);
        (actual == LegacyNoteSwitchOffPinTests.PinTeamEmptyScripts).Should().BeTrue(
            "the switch-off Team Scripts section must stay byte-identical to BASE; actual SHA-256 = {0}", actual);
    }

    // ---- harness: the compiled page, rendered with a mode builder that says "switch on" (or the application's own, which says null) ----

    private async Task<string> RenderScriptsAsync(bool switchOn)
    {
        // The host seeds FF_CALENDAR_ANNOTATIONS ON (QA-03a) and is shared by the collection: set the flag the page reads for the
        // assignment-details assets explicitly instead of inheriting whatever an earlier class left, and leave it OFF (the
        // convention of the other classes of the collection).
        await SetSwitchAsync(switchOn);
        try
        {
            return await RenderCoreAsync(switchOn);
        }
        finally
        {
            if (switchOn)
                await SetSwitchAsync(false);
        }
    }

    private async Task SetSwitchAsync(bool on)
    {
        using var scope = _host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IFeatureFlagService>()
            .SetFlagAsync(FeatureFlagSeed.Flags.CalendarAnnotations, on);
    }

    private async Task<string> RenderCoreAsync(bool switchOn)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentCulture = RazorPartialRenderer.DefaultCulture;
        CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;
        try
        {
            const string pagePath = "/Pages/Calendar/Team.cshtml";
            const string route = "/Calendar/Team";

            using var scope = _host.Services.CreateScope();
            IServiceProvider services = scope.ServiceProvider;
            if (switchOn)
            {
                var builder = new Mock<ICalendarModeConfigBuilder>();
                builder.Setup(b => b.ForTeamAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<int?>(), It.IsAny<bool>()))
                    .ReturnsAsync(new AnnotationConfig
                    {
                        ScopeKey = "team:5", CalendarKey = "team:5", Enabled = true, UserId = 21,
                        Mode = CalendarInteractionMode.Regular, QuickEntryAvailable = false, CanAssign = false
                    });
                services = new WithBuilder(services, builder.Object);
            }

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
            var found = engine.GetPage(executingFilePath: null, pagePath: pagePath);
            found.Page.Should().NotBeNull("the compiled page is found by the view engine");
            var page = (Page)found.Page;
            var view = engine.GetView(executingFilePath: null, viewPath: pagePath, isMainPage: true).EnsureSuccessful(originalLocations: null).View!;

            var model = ActivatorUtilities.CreateInstance<TeamModel>(services);
            model.Start = "2099-01-03";
            model.StartDate = Start;
            model.EndDate = Start.AddDays(6);
            model.PreviousStart = "2098-12-27";
            model.NextStart = "2099-01-10";
            model.ViewMode = "week";
            model.SelectedCompanyId = 5;

            var viewData = new ViewDataDictionary<TeamModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model };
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
            return scripts;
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
