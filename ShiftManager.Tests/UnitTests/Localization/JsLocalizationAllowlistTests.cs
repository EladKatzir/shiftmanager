using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Localization;

/// <summary>
/// Guards the JS localization bridge. <c>window.AppLocalizer</c> only contains the keys listed in
/// <c>Pages/Shared/_LocalizationScript.cshtml</c>; a key the JS reads that is NOT listed there is silently
/// <c>undefined</c> and the code falls back to its English literal, so Hebrew users see English
/// (04 §9.3 RD-09). The resx drift tests cannot see this, because they never look at JS.
///
/// What counts as a read (see <see cref="JsLocalizerKeyScanner"/>, which parses code and ignores comments):
/// direct reads (<c>AppLocalizer.X</c>, <c>AppLocalizer?.X</c>, <c>AppLocalizer['X']</c>), reads through a local
/// alias (<c>var L = window.AppLocalizer || {}; L.X</c>), literal calls of a file's key-reader helper
/// (<c>loc('X', 'fallback')</c>), and <c>nameKey: 'X'</c>-style properties that feed those helpers
/// (<see cref="KeyProperties"/>).
///
/// If this fails after you add JS: add the key to <c>SharedResources.resx</c>, <c>SharedResources.he-IL.resx</c>
/// AND the allowlist in <c>_LocalizationScript.cshtml</c>.
/// </summary>
public sealed class JsLocalizationAllowlistTests
{
    /// <summary>
    /// Per JS file: helper functions whose first argument is a key looked up in <c>AppLocalizer</c>
    /// (<c>function loc(key, fallback) { ... AppLocalizer[key] ... }</c>). A literal first argument at a call
    /// site is a key read. When you add such a helper, register it here — the test below fails for any file
    /// that reads <c>AppLocalizer[someVariable]</c> without being registered.
    /// </summary>
    private static readonly Dictionary<string, string[]> KeyReaderFunctionsByFile =
        new(StringComparer.Ordinal)
        {
            ["calendar-bottom-sheet.js"] = new[] { "loc", "mkBtn" },
            ["calendar-freetext-editor.js"] = new[] { "t" },
            ["calendar-quick-entry.js"] = new[] { "getLocalizedLabel", "qeFormatLabel" },
            ["eligibility-chip.js"] = new[] { "loc" },
            ["feedback-modal.js"] = new[] { "loc" },
            ["justice-panel.js"] = new[] { "loc" },
            ["language-edit-mode.js"] = new[] { "L" },
            ["localization-attributes.js"] = new[] { "L" },
            ["searchable-select.js"] = new[] { "loc" },
            ["theme-picker.js"] = new[] { "L" },
        };

    /// <summary>
    /// Object properties whose string value is a key handed to one of those helpers
    /// (<c>{ nameKey: 'ThemePicker_PresetNavy' }</c> then <c>L(preset.nameKey)</c>). Add a property name here when you
    /// introduce a new one; other <c>...Key</c> properties (<c>draftChoreKey</c>, ...) are data, not localization keys.
    /// </summary>
    private static readonly string[] KeyProperties = { "labelKey", "nameKey" };

    private static readonly Regex AllowlistEntry = new(
        @"^\s*""(?<name>[A-Za-z0-9_]+)""\s*:\s*@Html\.Raw\(System\.Text\.Json\.JsonSerializer\.Serialize\(Localizer\[""(?<key>[A-Za-z0-9_]+)""\]\.Value\)\)",
        RegexOptions.Multiline | RegexOptions.Compiled);

    private static readonly Regex AnyAllowlistLine = new(
        @"^\s*""[A-Za-z0-9_]+""\s*:", RegexOptions.Multiline | RegexOptions.Compiled);

    // Spot checks pinned to real call sites, so a scanner regression cannot make the enforcement tests vacuous.
    private static readonly string[] KeysTheScannerMustFind =
    {
        "Realtime_Disconnected",            // calendar-realtime.js             window.AppLocalizer?.X
        "TodayCalendar",                    // site.js                          array literal beside template literals
        "CalendarTab_Group_ThisTab",        // calendar-tab-prioritization.js   alias: var L = window.AppLocalizer || {}
        "Search",                           // searchable-select.js             loc('Search', 'Search')
        "ThemePicker_PresetNavy",           // theme-picker.js                  nameKey: '...' feeding L(p.nameKey)
        "Aria_CloseDialog",                 // calendar-quick-entry.js          window.AppLocalizer['X']
    };

    private static readonly string[] OnlyLoc = { "loc" };

    // ---- The enforcement tests --------------------------------------------------------------

    [Fact]
    public void EveryKeyTheJsReads_IsInTheAllowlist()
    {
        var allowlist = ReadAllowlist().Select(e => e.Name).ToHashSet(StringComparer.Ordinal);

        var missing = ScanAllJsFiles()
            .Where(u => !allowlist.Contains(u.Key))
            .Select(u => $"{u.File}:{u.Line}  {u.Key}  ({u.Via})")
            .Distinct()
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        missing.Should().BeEmpty(
            "window.AppLocalizer holds only the keys in _LocalizationScript.cshtml, so a JS read of any other key "
            + "silently falls back to English. Add each key to the allowlist and to both resx files. Missing:\n"
            + string.Join("\n", missing));
    }

    [Fact]
    public void EveryKeyTheJsReads_ExistsInBothResxFiles()
    {
        var en = LoadResxKeys("SharedResources.resx");
        var he = LoadResxKeys("SharedResources.he-IL.resx");
        var used = ScanAllJsFiles().Select(u => u.Key).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();

        used.Where(k => !en.Contains(k)).Should().BeEmpty("every JS key needs an English value in SharedResources.resx");
        used.Where(k => !he.Contains(k)).Should().BeEmpty("every JS key needs a Hebrew value in SharedResources.he-IL.resx");
    }

    [Fact]
    public void EveryAllowlistEntry_IsWellFormed_AndBackedByBothResxFiles()
    {
        var source = ReadAllowlistSource();
        var entries = ReadAllowlist();
        var en = LoadResxKeys("SharedResources.resx");
        var he = LoadResxKeys("SharedResources.he-IL.resx");

        AnyAllowlistLine.Matches(source).Count.Should().Be(entries.Count,
            "every `\"Name\": ...` line in the allowlist must match the expected `@Html.Raw(...Serialize(Localizer[\"Name\"].Value))` shape");
        entries.Where(e => e.Name != e.Key).Select(e => $"\"{e.Name}\" reads Localizer[\"{e.Key}\"]")
            .Should().BeEmpty("the JS property name must equal the resource key it serializes");
        entries.GroupBy(e => e.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key)
            .Should().BeEmpty("a duplicated allowlist name silently overwrites itself");
        entries.Where(e => !en.Contains(e.Key)).Select(e => e.Key).Should().BeEmpty("allowlisted keys must exist in the English resx");
        entries.Where(e => !he.Contains(e.Key)).Select(e => e.Key).Should().BeEmpty("allowlisted keys must exist in the Hebrew resx");
    }

    [Fact]
    public void EveryJsFileThatReadsAKeyFromAVariable_IsARegisteredKeyReader()
    {
        var filesWithDynamicReads = new HashSet<string>(StringComparer.Ordinal);
        var unregistered = new List<string>();
        foreach (var path in EnumerateJsFiles())
        {
            var file = Path.GetFileName(path);
            var scan = JsLocalizerKeyScanner.Scan(File.ReadAllText(path), ReadersFor(file), KeyProperties);
            if (scan.DynamicReadLines.Count == 0) continue;

            filesWithDynamicReads.Add(file);
            if (!KeyReaderFunctionsByFile.ContainsKey(file))
            {
                unregistered.Add($"{file}:{scan.DynamicReadLines[0]}");
            }
        }

        unregistered.Should().BeEmpty(
            "these files read AppLocalizer[<variable>] through a helper — register the helper in "
            + nameof(KeyReaderFunctionsByFile) + " so its literal call sites are checked against the allowlist");
        KeyReaderFunctionsByFile.Keys.Where(f => !filesWithDynamicReads.Contains(f)).Should().BeEmpty(
            "a registered key-reader file that no longer reads AppLocalizer[<variable>] is stale — remove it from "
            + nameof(KeyReaderFunctionsByFile));
    }

    [Fact]
    public void TheScanner_FindsTheKeysItIsKnownToNeed()
    {
        var found = ScanAllJsFiles().Select(u => u.Key).ToHashSet(StringComparer.Ordinal);

        found.Should().Contain(KeysTheScannerMustFind);
        found.Count.Should().BeGreaterThan(250, "the real codebase reads well over 250 distinct keys");
    }

    // ---- Scanner self-tests -----------------------------------------------------------------

    [Fact]
    public void Scanner_IgnoresCommentsAndStringContents()
    {
        const string js = """
            // window.AppLocalizer.LineComment is documentation, not a read
            /* AppLocalizer.BlockComment
               AppLocalizer['AlsoBlock'] */
            var doc = 'AppLocalizer.InSingleQuotes';
            var doc2 = "AppLocalizer.InDoubleQuotes";
            var re = /AppLocalizer\.InRegex/g;
            var real = window.AppLocalizer.RealKey || 'fallback';
            """;

        Keys(js).Should().Equal("RealKey");
    }

    [Fact]
    public void Scanner_ReadsEveryDirectForm()
    {
        const string js = """
            var a = window.AppLocalizer.Plain;
            var b = window.AppLocalizer?.Optional;
            var c = window.AppLocalizer['Bracket'];
            var d = (window.AppLocalizer && window.AppLocalizer.Guarded) || 'x';
            var e = window.AppLocalizer?.['OptionalBracket'];
            """;

        Keys(js).Should().Equal("Plain", "Optional", "Bracket", "Guarded", "OptionalBracket");
    }

    [Fact]
    public void Scanner_ReadsThroughTemplateLiteralExpressions()
    {
        const string js = "var h = `<h3>${window.AppLocalizer?.InTemplate || 'x'}</h3> ${list.map(s => `${window.AppLocalizer?.Nested}`)}`;";

        Keys(js).Should().Equal("InTemplate", "Nested");
    }

    [Fact]
    public void Scanner_FollowsLocalAliases_ButNotUnrelatedNames()
    {
        const string js = """
            function label() {
                var L = window.AppLocalizer || {};
                return L.ViaAlias || other.NotAKey;
            }
            var v = window.AppLocalizer && window.AppLocalizer.Direct;
            var unrelated = v.length;
            """;

        // `v` is assigned from an `&&` expression, not the dictionary itself, so `v.length` is not a key.
        Keys(js).Should().Equal("ViaAlias", "Direct");
    }

    [Fact]
    public void Scanner_ReadsLiteralArgumentsOfRegisteredReaders_Only()
    {
        const string js = """
            function loc(key, fallback) { return window.AppLocalizer[key] || fallback; }
            var x = loc('ViaReader', 'English');
            var y = loc(variable, 'English');
            var z = notReader('NotAKey');
            var w = obj.loc('AlsoNotAKey');
            var t = { nameKey: 'ViaProperty', draftChoreKey: '', sortKey: 'NotAKey', color: '#fff' };
            """;

        var scan = JsLocalizerKeyScanner.Scan(js, OnlyLoc, KeyProperties);

        scan.Keys.Select(k => k.Key).Should().Equal("ViaReader", "ViaProperty");
        scan.DynamicReadLines.Should().Equal(1);
    }

    [Fact]
    public void Scanner_ReportsOneBasedLineNumbers()
    {
        var scan = JsLocalizerKeyScanner.Scan(
            "\n\n  var a = window.AppLocalizer.OnThirdLine;\n", Array.Empty<string>(), Array.Empty<string>());

        scan.Keys.Should().ContainSingle().Which.Line.Should().Be(3);
    }

    // ---- Helpers ----------------------------------------------------------------------------

    private static List<string> Keys(string js) =>
        JsLocalizerKeyScanner.Scan(js, Array.Empty<string>(), Array.Empty<string>()).Keys.Select(k => k.Key).ToList();

    private static string[] ReadersFor(string file) =>
        KeyReaderFunctionsByFile.TryGetValue(file, out var readers) ? readers : Array.Empty<string>();

    private sealed record FileKeyUse(string File, int Line, string Key, string Via);

    private static List<FileKeyUse> ScanAllJsFiles()
    {
        var uses = new List<FileKeyUse>();
        foreach (var path in EnumerateJsFiles())
        {
            var file = Path.GetFileName(path);
            var relative = Path.GetRelativePath(JsRoot(), path).Replace('\\', '/');
            var scan = JsLocalizerKeyScanner.Scan(File.ReadAllText(path), ReadersFor(file), KeyProperties);
            uses.AddRange(scan.Keys.Select(k => new FileKeyUse(relative, k.Line, k.Key, k.Via)));
        }
        return uses;
    }

    private static string JsRoot() => Path.Combine(CssTestHelpers.LocateRepoRoot(), "wwwroot", "js");

    private static IEnumerable<string> EnumerateJsFiles() =>
        Directory.EnumerateFiles(JsRoot(), "*.js", SearchOption.AllDirectories)
            .Where(p => !p.EndsWith(".min.js", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.Ordinal);

    private static string ReadAllowlistSource() =>
        CssTestHelpers.ReadRepoFile("Pages", "Shared", "_LocalizationScript.cshtml");

    private static List<(string Name, string Key)> ReadAllowlist() =>
        AllowlistEntry.Matches(ReadAllowlistSource())
            .Select(m => (m.Groups["name"].Value, m.Groups["key"].Value))
            .ToList();

    private static HashSet<string> LoadResxKeys(string fileName)
    {
        var path = Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", fileName);
        return XDocument.Load(path).Root!.Elements("data")
            .Select(d => d.Attribute("name")?.Value)
            .Where(n => n != null)
            .Select(n => n!)
            .ToHashSet(StringComparer.Ordinal);
    }
}
