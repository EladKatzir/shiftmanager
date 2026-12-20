using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Helpers;

/// <summary>
/// What the Owner pages print for a grant: a readable name, a plain-language description, and whether anything in the app checks it.
/// About half the shipped grants (including the ones that matter most, such as ManageJoinRequests and EditCompanyUsers) had no
/// name or description in the resource files, so the pages printed the raw resource key ("Grant_ManageJoinRequests").
/// A missing name now falls back to the key split into words; a grant nothing checks says so instead of staying silent.
/// </summary>
public static class GrantText
{
    private static readonly Regex Words = new("(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", RegexOptions.Compiled);

    public static string NameOf(GrantType grant, IStringLocalizer<SharedResources> localizer)
    {
        var text = localizer[grant.NameKey];
        return text.ResourceNotFound ? Words.Replace(grant.Key, " ") : text.Value;
    }

    /// <summary>
    /// The description. A grant nothing checks always gets the plain statement that it does nothing yet, even when an old description
    /// exists in the resource files ("Assign users to Hanava tech shifts" printed next to "Nothing checks this" contradicts itself).
    /// </summary>
    public static string? DescriptionOf(GrantType grant, IStringLocalizer<SharedResources> localizer)
    {
        if (!GrantUsage.IsChecked(grant.Key)) return localizer["Grants_NotChecked_Hint"].Value;
        var text = localizer[grant.DescriptionKey];
        return text.ResourceNotFound ? null : text.Value;
    }

    /// <summary>The category heading as words ("User management"), never the enum spelling.</summary>
    public static string CategoryLabel(GrantCategory category, IStringLocalizer<SharedResources> localizer)
    {
        var text = localizer["GrantCategory_" + category];
        return text.ResourceNotFound ? Words.Replace(category.ToString(), " ") : text.Value;
    }
}
