using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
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
/// </summary>
public sealed class RazorPartialRenderer : IDisposable
{
    /// <summary>Name of the xUnit collection that shares one instance of this class (one app boot) per test run.</summary>
    public const string CollectionName = "RazorPartialRenderer";

    /// <summary>Culture used when a test does not ask for one, so results do not depend on the machine's settings.</summary>
    public static CultureInfo DefaultCulture { get; } = CultureInfo.GetCultureInfo("en-US");

    private readonly ServerBootSmokeTests.SmokeTestFactory _factory = new();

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
    /// <exception cref="InvalidOperationException">The view was not found; the message lists the searched locations.</exception>
    public async Task<string> RenderAsync<TModel>(string viewPath, TModel model, CultureInfo? uiCulture = null)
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
            var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());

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

    public void Dispose() => _factory.Dispose();
}

/// <summary>Defines the single xUnit collection that shares one <see cref="RazorPartialRenderer"/> (one app boot) per run.</summary>
[CollectionDefinition(RazorPartialRenderer.CollectionName)]
public sealed class RazorPartialRendererSharedBoot : ICollectionFixture<RazorPartialRenderer>
{
}
