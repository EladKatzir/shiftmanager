using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using ShiftManager.Services;
using ShiftManager.Services.Navigation;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// Renders the REAL <c>_NavSidebar.cshtml</c> (and its <c>_NavItem</c> partials) for a chosen navigation service, so a test can
/// compare the sidebar's markup with a pinned hash. <see cref="RazorPartialRenderer"/> renders anonymously through the app's
/// own service provider, which would give an empty sidebar (the real grant handler authorizes the request's user); here the
/// partial's <c>@inject INavigationService</c> is answered by the service the test built (real <see cref="NavRegistry"/>,
/// real <see cref="NavigationService"/> filter, mocked authorization and flags - the same arrangement as
/// <c>NavigationServiceTests</c>), and everything else (view engine, localizer, tag helpers) comes from the booted app.
///
/// <para>The rendering code mirrors <see cref="RazorPartialRenderer.RenderAsync{TModel}"/>; it lives here because that
/// helper has no hook for a service override or a signed-in user.</para>
/// </summary>
public static class NavSidebarRenderKit
{
    public const string SidebarView = "~/Pages/Shared/_NavSidebar.cshtml";

    /// <summary>
    /// The three personas of the pin tests: an employee (no grant authorizes, every flag off), a manager (a realistic
    /// non-owner grant set, flags on) and the owner (every policy authorizes, flags on).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (bool AuthorizeAll, bool FlagsOn, string[] Grants)> Personas =
        new Dictionary<string, (bool, bool, string[])>
        {
            ["employee"] = (false, false, Array.Empty<string>()),
            ["manager"] = (false, true, new[]
            {
                "Grant:ManagerHomeAccess", "Grant:ViewChores", "Grant:ViewDuties", "Grant:EditChoreTypes", "Grant:ManageOnDuty",
                "Grant:ViewSettings", "Grant:ViewJusticeTable", "Grant:ManageShiftGroupings", "Grant:ManageCalendarTabs",
                "Grant:ViewHierarchy", "Grant:ManageJobTypes", "Grant:EditCompany", "Grant:ManageAnnouncements",
            }),
            ["owner"] = (true, true, Array.Empty<string>()),
        };

    /// <summary>Builds the real navigation service for a persona. THE one place that constructs it.</summary>
    public static INavigationService BuildNav(string persona, int userId = 1, IReadOnlyCollection<string>? hidden = null)
    {
        var (authorizeAll, flagsOn, grants) = Personas[persona];
        var grantSet = new HashSet<string>(grants, StringComparer.Ordinal);

        var authz = new Mock<IAuthorizationService>();
        authz.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object?>(), It.IsAny<string>()))
            .ReturnsAsync((ClaimsPrincipal _, object? __, string policy) =>
                authorizeAll || grantSet.Contains(policy) ? AuthorizationResult.Success() : AuthorizationResult.Failed());

        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabled(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).Returns(flagsOn);

        var current = new Mock<ICurrentUserService>();
        current.SetupGet(c => c.IsAuthenticated).Returns(true);
        current.SetupGet(c => c.UserId).Returns(userId);
        current.SetupGet(c => c.CompanyId).Returns(1);

        var rules = new Mock<ISidebarRuleService>(MockBehavior.Strict);
        rules.Setup(r => r.GetHiddenKeysForUserAsync(It.IsAny<int>()))
            .ReturnsAsync(new HashSet<string>(hidden ?? Array.Empty<string>(), StringComparer.Ordinal));

        return new NavigationService(authz.Object, flags.Object, current.Object, rules.Object);
    }

    public static ClaimsPrincipal SignedIn(int userId = 1) =>
        new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString(CultureInfo.InvariantCulture)) }, "TestAuth"));

    /// <summary>Renders <c>_NavSidebar.cshtml</c> for <paramref name="nav"/> in <paramref name="culture"/> (default en-US).</summary>
    public static Task<string> RenderSidebarAsync(RazorPartialRenderer renderer, INavigationService nav, CultureInfo? culture = null) =>
        RenderViewAsync(renderer, SidebarView, nav, culture);

    /// <summary>
    /// Renders any partial that injects <see cref="INavigationService"/> (the sidebar, PT-21's palette data block) for the service the
    /// test built, signed in as <see cref="SignedIn"/> (or <paramref name="user"/>), in <paramref name="culture"/> (default en-US).
    /// </summary>
    public static async Task<string> RenderViewAsync(
        RazorPartialRenderer renderer, string viewPath, INavigationService nav, CultureInfo? culture = null, ClaimsPrincipal? user = null)
    {
        culture ??= RazorPartialRenderer.DefaultCulture;
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        try
        {
            using var scope = renderer.Services.CreateScope();
            var services = new NavOverridingProvider(scope.ServiceProvider, nav);
            var httpContext = new DefaultHttpContext { RequestServices = services, User = user ?? SignedIn() };
            var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());

            var view = services.GetRequiredService<IRazorViewEngine>()
                .GetView(executingFilePath: null, viewPath: viewPath, isMainPage: false)
                .EnsureSuccessful(originalLocations: null)
                .View!;

            var viewData = new ViewDataDictionary<object>(new EmptyModelMetadataProvider(), new ModelStateDictionary());
            var tempData = new TempDataDictionary(httpContext, services.GetRequiredService<ITempDataProvider>());

            await using var writer = new StringWriter(CultureInfo.InvariantCulture);
            var viewContext = new ViewContext(actionContext, view, viewData, tempData, writer, new HtmlHelperOptions());
            await view.RenderAsync(viewContext);
            return writer.ToString();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    /// <summary>The app's request services, except <see cref="INavigationService"/>, which is the one the test built.</summary>
    private sealed class NavOverridingProvider(IServiceProvider inner, INavigationService nav) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(INavigationService) ? nav : inner.GetService(serviceType);
    }
}
