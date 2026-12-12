namespace ShiftManager.Services.Annotations;

/// <summary>
/// UI-03a (05 §9): the value of <c>&lt;meta name="sm-build"&gt;</c>, written by <c>_Layout.cshtml</c> only while the
/// annotation switch is on. calendar-annotations.js compares it with the page an in-place refresh fetched: a different
/// value means the server was redeployed while the tab stayed open, and the tab offers a reload.
/// It is the module version id of the app assembly: it changes with every build and carries nothing else (no version
/// number, no path, no machine name).
/// </summary>
public static class AnnotationBuildStamp
{
    /// <summary>32 lowercase hex digits; constant for the lifetime of the process.</summary>
    public static string Value { get; } = typeof(AnnotationBuildStamp).Assembly.ManifestModule.ModuleVersionId.ToString("N");
}
