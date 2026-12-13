using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Data.SeedData;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// QA-03a: <c>FeatureFlagSeed</c> now seeds FF_CALENDAR_ANNOTATIONS ENABLED (the single release cutover), so a test host
/// booted on a fresh database has the redesign ON. The tests that pin the "switch off = today's bytes" contract through the
/// REAL <c>IAnnotationFeature</c> (no fake) therefore turn the stored flag off first, through the same
/// <see cref="IFeatureFlagService.SetFlagAsync"/> the Owner Feature Flags page uses (it also drops the 1-minute cache).
/// </summary>
internal static class RealAnnotationSwitch
{
    /// <summary>Boots the host if needed, then stores FF_CALENDAR_ANNOTATIONS as OFF the way the Owner page does.</summary>
    public static async Task TurnOffAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var flags = scope.ServiceProvider.GetRequiredService<IFeatureFlagService>();
        await flags.SetFlagAsync(FeatureFlagSeed.Flags.CalendarAnnotations, isEnabled: false);
    }
}
