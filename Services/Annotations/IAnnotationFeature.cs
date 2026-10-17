namespace ShiftManager.Services.Annotations;

/// <summary>
/// The single global emergency switch of the calendar annotations redesign (Free Text, Cell Notes and the
/// per-calendar modes). Every switch-gated server code path asks this interface; none reads the flag by name.
/// The client-side counterpart is <c>AnnotationConfig.Enabled</c>.
/// <para>
/// The switch is read from the GLOBAL feature-flag row only. A company or user override row for the same flag is
/// ignored on purpose: the redesign is released to every desk in one cutover, and a per-desk override would split
/// the desks.
/// </para>
/// <para>
/// Propagation: the process that saves the flag sees the new value at once (the feature-flag service invalidates
/// its own cache). Another worker process sees it when its cached value expires — one minute for
/// <see cref="IFeatureFlagService.IsEnabledAsync"/>; the release notes budget up to five minutes. Production is
/// expected to run one in-process worker (to be confirmed in QA-03).
/// </para>
/// </summary>
public interface IAnnotationFeature
{
    /// <summary>
    /// True when the calendar annotations redesign is switched on for the whole deployment; false when it is off
    /// or when the flag row does not exist yet.
    /// </summary>
    Task<bool> IsEnabledAsync();
}
