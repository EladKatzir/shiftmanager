using System.Globalization;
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
using ShiftManager.Tests.IntegrationTests;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// Renders a Razor partial (<c>.cshtml</c>) to an HTML string with the app's REAL view engine, tag helpers and
/// service provider, so a render test can assert on markup without an HTTP request.
///
/// **One boot per test run.** Building the host runs every startup seeder, so this class is itself the shared xUnit
/// collection fixture: mark each render-test class with <c>[Collection(RazorPartialRenderer.CollectionName)]</c> and
/// take a <see cref="RazorPartialRenderer"/> constructor parameter. The host is the same shared-cache in-memory
/// SQLite app that <see cref="ServerBootSmokeTests.SmokeTestFactory"/> boots (never the real database file).
///
/// <code>
/// [Collection(RazorPartialRenderer.CollectionName)]
/// public sealed class MyPartialTests(RazorPartialRenderer renderer)
/// {
///     [Fact]
///     public async Task Renders()
///     {
///         var html = await renderer.RenderAsync("~/Pages/Shared/_Something.cshtml", new SomethingViewModel());
///         html.Should().Contain("expected-class");
///     }
/// }
/// </code>
///
/// The partial is rendered anonymously (no signed-in user) with no layout and no <c>_ViewStart</c>. The returned
/// HTML is exactly what Razor wrote: the default HTML encoder escapes non-ASCII characters, so decode with
/// <c>WebUtility.HtmlDecode</c> before asserting on Hebrew text.
///
/// A partial that holds a Razor Pages form or link tag helper (<c>asp-page-handler</c>, <c>asp-page</c>) needs the
/// route of the page it sits in: pass that page's path as <c>page</c> (see <see cref="RenderAsync{TModel}"/>).
/// </summary>
public sealed class RazorPartialRenderer : IDisposable
{
    /// <summary>Name of the xUnit collection that shares one instance of this class (one app boot) per test run.</summary>
    public const string CollectionName = "RazorPartialRenderer";

    /// <summary>Culture used when a test does not ask for one, so results do not depend on the machine's settings.</summary>
    public static CultureInfo DefaultCulture { get; } = CultureInfo.GetCultureInfo("en-US");

    private readonly ServerBootSmokeTests.SmokeTestFactory _factory = new();

    /// <summary>The booted app's root service provider, for a test that must arrange state the partial reads (create a
    /// scope; undo what you changed, the host is shared by every test of the collection).</summary>
    public IServiceProvider Services => _factory.Services;

    public RazorPartialRenderer()
    {
        // Touch Services now: the host (and its seeders) must be built once, here, not lazily inside a test body.
        _ = _factory.Services;
    }

    /// <summary>
    /// Renders the partial at <paramref name="viewPath"/> (app-relative, e.g. <c>~/Pages/Shared/_X.cshtml</c>) with
    /// <paramref name="model"/> as its <c>@model</c>.
    /// </summary>
    /// <param name="uiCulture">Culture the partial renders in (what <c>IStringLocalizer</c> resolves against); English by default.</param>
    /// <param name="page">
    /// The Razor Page the partial is rendered inside, as its route path (e.g. <c>/My/ApiKeys</c>). Set it when the
    /// partial has an <c>asp-page-handler</c> form or an <c>asp-page</c> link: the tag helpers resolve the target
    /// through the endpoint router from the request's ambient <c>page</c> route value, exactly as for a request to that
    /// page. Left null (the default) the partial is rendered without routing, as before, and such a tag helper throws.
    /// </param>
    /// <exception cref="InvalidOperationException">The view was not found; the message lists the searched locations.</exception>
    public async Task<string> RenderAsync<TModel>(string viewPath, TModel model, CultureInfo? uiCulture = null, string? page = null)
    {
        var culture = uiCulture ?? DefaultCulture;
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        try
        {
            using var scope = _factory.Services.CreateScope();
            var services = scope.ServiceProvider;

            var httpContext = new DefaultHttpContext { RequestServices = services };
            var routeData = new RouteData();
            if (page != null)
            {
                // What the Razor Pages router sets for a request to the page. The ambient "page" value is what
                // asp-page-handler falls back on; the endpoint makes IUrlHelperFactory pick the endpoint-routing helper
                // (without one it builds the legacy UrlHelper, which throws "Could not find an IRouter").
                routeData.Values["page"] = page;
                httpContext.SetEndpoint(new Endpoint(requestDelegate: null, EndpointMetadataCollection.Empty, displayName: page));
            }
            var actionContext = new ActionContext(httpContext, routeData, new ActionDescriptor());

            var view = services.GetRequiredService<IRazorViewEngine>()
                .GetView(executingFilePath: null, viewPath: viewPath, isMainPage: false)
                .EnsureSuccessful(originalLocations: null)
                .View!; // EnsureSuccessful throws unless the view was found, so View is non-null here

            var viewData = new ViewDataDictionary<TModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary())
            {
                Model = model,
            };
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

    /// <summary>
    /// Whether the app's real view engine finds the partial <paramref name="partialName"/> (a bare name such as
    /// <c>_ColorSwatch</c>, as <c>Html.PartialAsync("_ColorSwatch", ...)</c> passes it) when it is requested from a view that
    /// runs inside the Razor Page <paramref name="page"/> (its route path, e.g. <c>/Admin/Organization/DutyTypes/Index</c>).
    /// Razor Pages look in the page's own folder, then up the folder tree, then in the shared folders; this is how a test
    /// proves a page-local partial is reachable from the pages that call it (the pages themselves cannot be rendered
    /// without <c>_Layout</c>).
    /// </summary>
    public bool CanFindPartialFrom(string page, string partialName)
    {
        using var scope = _factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var httpContext = new DefaultHttpContext { RequestServices = services };
        var routeData = new RouteData();
        routeData.Values["page"] = page;
        var descriptor = new PageActionDescriptor
        {
            RelativePath = "/Pages" + page + ".cshtml",
            ViewEnginePath = page,
            RouteValues = new Dictionary<string, string?> { ["page"] = page },
        };
        var actionContext = new ActionContext(httpContext, routeData, descriptor);
        return services.GetRequiredService<IRazorViewEngine>().FindView(actionContext, partialName, isMainPage: false).Success;
    }

    public void Dispose() => _factory.Dispose();
}

/// <summary>Defines the single xUnit collection that shares one <see cref="RazorPartialRenderer"/> (one app boot) per run.</summary>
[CollectionDefinition(RazorPartialRenderer.CollectionName)]
public sealed class RazorPartialRendererSharedBoot : ICollectionFixture<RazorPartialRenderer>
{
}
