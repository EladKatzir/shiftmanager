using System.Globalization;
using Microsoft.Extensions.Localization;

namespace ShiftManager.Services;

/// <summary>
/// PT-26 (B3): the one place that turns the Action and the EntityType of an audit row into the words the audit pages show. It replaced eight inline
/// lookups (four on the Audit Log page, four on the owner's Audit Search page) and adds the automatic rows the capture writes:
/// <list type="bullet">
/// <item><c>Auto:{Entity}:{Operation}</c> reads "Automatic: Shift Type changed" (<c>AuditAuto_Label</c> with the entity's label and
/// <c>AuditAuto_{Operation}</c>; an entity or operation without a label shows its raw name).</item>
/// <item><c>Auto:Bulk</c> (the cap row of a save that changed more than the capture records one by one) is <c>AuditAuto_BulkLabel</c>.</item>
/// <item>Every other action is <c>AuditAction_{Action}</c>, and what has no label shows its raw name: never an empty cell, never a resource key.</item>
/// </list>
/// An entity type is matched case-insensitively: the automatic capture writes the catalog names <c>company</c>, <c>molecule</c> and <c>area</c> (lower
/// case) while ten hand-written audit sites write <c>Company</c>, <c>Molecule</c> and <c>Area</c>; both spellings show ONE label. A resource lookup is
/// case-sensitive, so the spelling is tried as written, in lower case, and with the first letter lower and upper.
/// </summary>
public static class AuditLabels
{
    private const string AutoPrefix = "Auto:";

    /// <summary>The words for an audit action; empty for a null or empty action.</summary>
    public static string ActionLabel(IStringLocalizer localizer, string? action)
    {
        if (string.IsNullOrEmpty(action))
            return string.Empty;

        if (action.StartsWith(AutoPrefix, StringComparison.Ordinal))
            return AutoActionLabel(localizer, action);

        return Lookup(localizer, "AuditAction_" + action) ?? action;
    }

    /// <summary>The words for an audit entity type, whatever the case it was written in; empty for a null or empty type.</summary>
    public static string EntityLabel(IStringLocalizer localizer, string? entityType)
    {
        if (string.IsNullOrEmpty(entityType))
            return string.Empty;

        foreach (var candidate in Spellings(entityType))
        {
            var label = Lookup(localizer, "AuditEntity_" + candidate);
            if (label != null)
                return label;
        }

        return entityType;
    }

    /// <summary>The word for an operation of the automatic capture (<c>Added</c>, <c>Modified</c>, <c>Deleted</c>); an operation without a label shows its raw name.</summary>
    public static string OperationLabel(IStringLocalizer localizer, string? operation)
    {
        if (string.IsNullOrEmpty(operation))
            return string.Empty;

        return Lookup(localizer, "AuditAuto_" + operation) ?? operation;
    }

    private static string AutoActionLabel(IStringLocalizer localizer, string action)
    {
        if (string.Equals(action, "Auto:Bulk", StringComparison.Ordinal))
            return Lookup(localizer, "AuditAuto_BulkLabel") ?? action;

        // Auto:{Entity}:{Operation}. Anything else that starts with "Auto:" (a typo, a future shape) is shown as written.
        var parts = action.Split(':', 3);
        if (parts.Length != 3 || parts[1].Length == 0 || parts[2].Length == 0)
            return action;

        var pattern = Lookup(localizer, "AuditAuto_Label");
        if (pattern == null)
            return action;

        var entity = EntityLabel(localizer, parts[1]);
        var operation = OperationLabel(localizer, parts[2]);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, pattern, entity, operation);
        }
        catch (FormatException)
        {
            // A broken pattern in a resource file must not break the page that lists the row.
            return action;
        }
    }

    /// <summary>The spellings of <paramref name="name"/> to look up, most specific first, without repeats.</summary>
    private static IEnumerable<string> Spellings(string name)
    {
        yield return name;

        var lower = name.ToLowerInvariant();
        if (lower != name)
            yield return lower;

        var lowerFirst = char.ToLowerInvariant(name[0]) + name[1..];
        if (lowerFirst != name && lowerFirst != lower)
            yield return lowerFirst;

        var upperFirst = char.ToUpperInvariant(name[0]) + name[1..];
        if (upperFirst != name)
            yield return upperFirst;
    }

    /// <summary>The text of <paramref name="key"/>, or null when there is none (a localizer that answers nothing counts as none).</summary>
    private static string? Lookup(IStringLocalizer localizer, string key)
    {
        var text = localizer[key];
        return text is null || text.ResourceNotFound ? null : text.Value;
    }
}
