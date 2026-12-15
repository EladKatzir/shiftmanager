using System.Globalization;
using System.Xml.Linq;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// The REAL resource strings, read from <c>Resources/SharedResources.resx</c> and <c>SharedResources.he-IL.resx</c>, for
/// tests that must prove a key exists and says the right thing in each language (a Moq localizer that echoes the key
/// proves neither). The language is the thread's <see cref="CultureInfo.CurrentUICulture"/>, as for the real localizer;
/// format arguments use <see cref="CultureInfo.CurrentCulture"/>, as <c>ResourceManagerStringLocalizer</c> does.
/// A key missing from both files is reported with <c>ResourceNotFound</c> (the value is the key), like the real one.
/// </summary>
public sealed class ResxStringLocalizer : IStringLocalizer<SharedResources>
{
    private static readonly Lazy<Dictionary<string, string>> En = new(() => Load("SharedResources.resx"));
    private static readonly Lazy<Dictionary<string, string>> He = new(() => Load("SharedResources.he-IL.resx"));

    private static Dictionary<string, string> Load(string file)
    {
        var path = Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", file);
        return XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "", StringComparer.Ordinal);
    }

    /// <summary>The raw value of <paramref name="key"/> in <paramref name="culture"/> (he-IL, else English); null when in neither.</summary>
    public static string? Raw(string key, string culture)
    {
        if (culture.StartsWith("he", StringComparison.OrdinalIgnoreCase) && He.Value.TryGetValue(key, out var he)) return he;
        return En.Value.TryGetValue(key, out var en) ? en : null;
    }

    public LocalizedString this[string name]
    {
        get
        {
            var raw = Raw(name, CultureInfo.CurrentUICulture.Name);
            return raw is null ? new LocalizedString(name, name, resourceNotFound: true) : new LocalizedString(name, raw);
        }
    }

    public LocalizedString this[string name, params object[] arguments]
    {
        get
        {
            var raw = Raw(name, CultureInfo.CurrentUICulture.Name);
            return raw is null
                ? new LocalizedString(name, name, resourceNotFound: true)
                : new LocalizedString(name, string.Format(CultureInfo.CurrentCulture, raw, arguments));
        }
    }

    public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures)
        => En.Value.Keys.Select(k => this[k]);

    /// <summary>The REAL shift-type name resolver (override chain, then the resx, then NameHe/NameEn) over <paramref name="db"/>.</summary>
    public static CompanyLocalizationService RealResolver(AppDbContext db)
        => new(db, new MemoryCache(new MemoryCacheOptions()), NullLogger<CompanyLocalizationService>.Instance,
            Mock.Of<IAuditLogService>(), new ResxStringLocalizer());
}

/// <summary>Sets <see cref="CultureInfo.CurrentUICulture"/> (and the culture) for a block and puts them back.</summary>
public sealed class UiCulture : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

    private UiCulture(string name)
    {
        var culture = CultureInfo.GetCultureInfo(name);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    public static UiCulture Set(string name) => new(name);

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        CultureInfo.CurrentUICulture = _uiCulture;
    }
}

/// <summary>
/// A stand-in for the name resolver that follows the chain's last two steps (NameHe in he-IL, else NameEn, else the computed
/// name) and RECORDS the desk and language each call was made for. For tests whose subject is the call, not the wording.
/// </summary>
public sealed class ShiftNameResolverDouble
{
    public sealed record Call(string Key, int CompanyId, string Culture);

    public Mock<ICompanyLocalizationService> Mock { get; } = new();
    public List<Call> Calls { get; } = new();
    public ICompanyLocalizationService Object => Mock.Object;

    public ShiftNameResolverDouble()
    {
        Mock.Setup(c => c.ResolveShiftTypeNameAsync(It.IsAny<ShiftManager.Models.ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftManager.Models.ShiftType st, int companyId, string culture) =>
            {
                Calls.Add(new Call(st.Key, companyId, culture));
                if (culture == "he-IL" && !string.IsNullOrWhiteSpace(st.NameHe)) return st.NameHe;
                return !string.IsNullOrWhiteSpace(st.NameEn) ? st.NameEn : st.Name;
            });
    }
}
