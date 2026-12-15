namespace ShiftManager.Models;

/// <summary>
/// The name an organisation unit shows to a person (PT-12a). A desk (<see cref="Company"/>) has its own culture-aware resolver
/// (<see cref="Company.ResolveLocalizedName"/>: <c>NameHe</c> in Hebrew, else <c>DisplayName ?? Name</c>). A <see cref="Molecule"/>,
/// an <see cref="Area"/> and a <see cref="JobType"/> have only <c>Name</c> (the English slug) and <c>DisplayName</c> (the label
/// people read, Hebrew in the real data), so there is no per-culture branch: the label is <c>DisplayName</c> when it is not blank,
/// else <c>Name</c>.
///
/// <para>Use it wherever an organisation name is PRINTED or SORTED for a person. Never for an id, a slug in a URL, a typed
/// confirmation token or a stored key: those stay on <c>Name</c>.</para>
/// </summary>
public static class OrgNames
{
    /// <summary><paramref name="displayName"/> when it is not blank, else <paramref name="name"/>, else the empty string.</summary>
    public static string Display(string? name, string? displayName) =>
        !string.IsNullOrWhiteSpace(displayName) ? displayName : (name ?? string.Empty);

    /// <summary>
    /// A desk's label: <see cref="Company.ResolveLocalizedName"/> (NameHe in Hebrew, else <c>DisplayName ?? Name</c>), and when that
    /// comes out blank (a DisplayName that is an empty string is not null, so the resolver answers "") the desk's own
    /// <paramref name="name"/>. Empty only for a desk with no name at all (callers then use their own placeholder).
    /// </summary>
    public static string Desk(string? name, string? displayName, string? nameHe)
    {
        var label = Company.ResolveLocalizedName(name, displayName, nameHe);
        return string.IsNullOrWhiteSpace(label) ? (name ?? string.Empty) : label;
    }
}
