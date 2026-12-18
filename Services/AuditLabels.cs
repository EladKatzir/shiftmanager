using Microsoft.Extensions.Localization;

namespace ShiftManager.Services;

/// <summary>
/// PT-26 (B3): the one place that turns the Action and the EntityType of an audit row into the words the audit pages show. (STUB: the RED commit of the
/// batch; the real lookups follow in the next commit.)
/// </summary>
public static class AuditLabels
{
    /// <summary>The words for an audit action.</summary>
    public static string ActionLabel(IStringLocalizer localizer, string? action) => action ?? string.Empty;

    /// <summary>The words for an audit entity type.</summary>
    public static string EntityLabel(IStringLocalizer localizer, string? entityType) => entityType ?? string.Empty;
}
