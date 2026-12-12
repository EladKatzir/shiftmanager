using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using ShiftManager.ViewComponents;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// UI-02: renders <c>_CellAnnotation.cshtml</c> to a string — the ONE partial the full grid render and
/// <c>GET /Api/Calendar/Annotations/CellFragment</c> share, so a fragment can never drift from the grid. The partial needs
/// the request culture (the thread's, already set by the localization middleware) and the localizer; it reads nothing
/// from the request, so the view context is built from the application's own service provider.
/// </summary>
public interface ICellAnnotationHtmlRenderer
{
    /// <summary>The markup of one anchor's annotation layer, HTML-encoded, in the current UI culture.</summary>
    Task<string> RenderAsync(CellAnnotationPartialModel model);
}

/// <inheritdoc cref="ICellAnnotationHtmlRenderer"/>
public sealed class CellAnnotationHtmlRenderer : ICellAnnotationHtmlRenderer
{
    /// <summary>The partial's app-relative path (the grid's <c>Html.PartialAsync</c> calls use the same one).</summary>
    public const string PartialPath = "~/Pages/Shared/Components/ExcelCalendarTable/_CellAnnotation.cshtml";

    private readonly IRazorViewEngine _viewEngine;
    private readonly ITempDataProvider _tempDataProvider;
    private readonly IServiceProvider _services;

    public CellAnnotationHtmlRenderer(IRazorViewEngine viewEngine, ITempDataProvider tempDataProvider, IServiceProvider services)
    {
        _viewEngine = viewEngine;
        _tempDataProvider = tempDataProvider;
        _services = services;
    }

    /// <inheritdoc/>
    public async Task<string> RenderAsync(CellAnnotationPartialModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var httpContext = new DefaultHttpContext { RequestServices = _services };
        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
        var view = _viewEngine.GetView(executingFilePath: null, viewPath: PartialPath, isMainPage: false)
            .EnsureSuccessful(originalLocations: null)
            .View!; // EnsureSuccessful throws unless the view was found

        var viewData = new ViewDataDictionary<CellAnnotationPartialModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        {
            Model = model
        };
        var tempData = new TempDataDictionary(httpContext, _tempDataProvider);
        await using var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var viewContext = new ViewContext(actionContext, view, viewData, tempData, writer, new HtmlHelperOptions());
        await view.RenderAsync(viewContext);
        return writer.ToString();
    }
}
