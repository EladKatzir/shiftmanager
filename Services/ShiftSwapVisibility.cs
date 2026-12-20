using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Data.SeedData;

namespace ShiftManager.Services;

/// <summary>
/// The one answer to "are shift swap requests hidden right now?". They are hidden for every user while the global
/// <see cref="FeatureFlagSeed.Flags.HideShiftSwapRequests"/> flag is ON (it is seeded ON); the Owner switches it OFF to bring the feature back.
/// Company and user override rows are ignored on purpose: the whole site shows or hides the feature together.
/// </summary>
public static class ShiftSwapVisibility
{
    public static Task<bool> IsHiddenAsync(IFeatureFlagService featureFlags)
    {
        ArgumentNullException.ThrowIfNull(featureFlags);
        return featureFlags.IsEnabledAsync(FeatureFlagSeed.Flags.HideShiftSwapRequests);
    }
}

/// <summary>
/// Page-level gate for a page that exists only for shift swaps: while swaps are hidden, every handler on the page (GET and POST) answers
/// 404, so the address is as good as gone and a saved link or a hand-made POST cannot reach the feature.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class HiddenWhenShiftSwapsHiddenAttribute : Attribute, IAsyncPageFilter
{
    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var featureFlags = context.HttpContext.RequestServices.GetRequiredService<IFeatureFlagService>();
        if (await ShiftSwapVisibility.IsHiddenAsync(featureFlags))
        {
            context.Result = new NotFoundResult();
            return;
        }

        await next();
    }
}
