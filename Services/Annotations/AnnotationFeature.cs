using ShiftManager.Data.SeedData;

namespace ShiftManager.Services.Annotations;

/// <inheritdoc cref="IAnnotationFeature"/>
public sealed class AnnotationFeature : IAnnotationFeature
{
    private readonly IFeatureFlagService _featureFlags;

    public AnnotationFeature(IFeatureFlagService featureFlags)
    {
        _featureFlags = featureFlags;
    }

    /// <inheritdoc/>
    public Task<bool> IsEnabledAsync() =>
        // No user and no company: FeatureFlagService then resolves the global row and skips the user and
        // company override tiers, so a stale override can never split the desks. No extra caching here.
        _featureFlags.IsEnabledAsync(FeatureFlagSeed.Flags.CalendarAnnotations, userId: null, companyId: null);
}
