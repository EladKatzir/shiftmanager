using System.Globalization;
using System.Text.RegularExpressions;

namespace ShiftManager.Tests.Helpers;

/// <summary>One declaration of a rule (<c>color: var(--x) !important</c>). The property is lower-cased, the value trimmed, without the priority.</summary>
public sealed record CssDeclaration(string Property, string Value, bool Important);

/// <summary>
/// One rule of a stylesheet: ONE selector (a comma list is split into one entry per selector), the at-rule preludes it sits in
/// (<c>@media print</c>, empty at the top level) and its declarations.
/// </summary>
public sealed record CssRule(string Selector, string AtContext, IReadOnlyList<CssDeclaration> Declarations)
{
    public bool InPrint => AtContext.Contains("print", StringComparison.Ordinal);

    public bool InScreen => AtContext.Contains("screen", StringComparison.Ordinal);

    /// <summary>The value of the LAST declaration of <paramref name="property"/>, or null.</summary>
    public string? Get(string property) => Declarations.LastOrDefault(d => d.Property == property)?.Value;

    public bool Has(string property) => Declarations.Any(d => d.Property == property);

    public CssDeclaration? Declaration(string property) => Declarations.LastOrDefault(d => d.Property == property);
}

/// <summary>
/// A small, deliberate CSS reader for the guard tests: comments stripped, nested at-rules (<c>@media</c>, <c>@supports</c>) walked,
/// <c>@keyframes</c> / <c>@font-face</c> skipped, one <see cref="CssRule"/> per selector. It is NOT a general parser: it handles what
/// this repository's stylesheets contain (no CSS nesting, no escaped braces in strings).
/// </summary>
public static class CssRuleReader
{
    private static readonly Regex Comment = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex StyleBlock = new(@"<style\b[^>]*>(?<css>.*?)</style>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string StripComments(string css) => Comment.Replace(css, string.Empty);

    public static List<CssRule> Parse(string css)
    {
        var rules = new List<CssRule>();
        Walk(StripComments(css), string.Empty, rules);
        return rules;
    }

    /// <summary>The rules of every <c>&lt;style&gt;</c> block of a Razor page (<c>@@</c> unescaped, Razor expressions left in place).</summary>
    public static List<CssRule> ParseStyleBlocks(string cshtml)
    {
        var rules = new List<CssRule>();
        foreach (Match m in StyleBlock.Matches(cshtml))
        {
            Walk(StripComments(m.Groups["css"].Value.Replace("@@", "@")), string.Empty, rules);
        }
        return rules;
    }

    private static void Walk(string text, string atContext, List<CssRule> into)
    {
        var i = 0;
        while (i < text.Length)
        {
            var open = text.IndexOf('{', i);
            if (open < 0) break;
            var prelude = text.Substring(i, open - i);
            var lastSemicolon = prelude.LastIndexOf(';');
            if (lastSemicolon >= 0) prelude = prelude[(lastSemicolon + 1)..]; // @import "x"; @charset ...;  before the next rule
            prelude = Regex.Replace(prelude.Trim(), @"\s+", " ");

            var depth = 1;
            var close = open + 1;
            for (; close < text.Length && depth > 0; close++)
            {
                if (text[close] == '{') depth++;
                else if (text[close] == '}') depth--;
            }
            var body = text.Substring(open + 1, Math.Max(0, close - open - 2));
            i = close;

            if (prelude.StartsWith('@'))
            {
                if (prelude.StartsWith("@media", StringComparison.OrdinalIgnoreCase)
                    || prelude.StartsWith("@supports", StringComparison.OrdinalIgnoreCase)
                    || prelude.StartsWith("@layer", StringComparison.OrdinalIgnoreCase)
                    || prelude.StartsWith("@container", StringComparison.OrdinalIgnoreCase))
                {
                    Walk(body, (atContext + " " + prelude).Trim(), into);
                }
                continue; // @keyframes, @font-face, ...
            }

            var declarations = ParseDeclarations(body);
            foreach (var selector in SplitTopLevel(prelude, ','))
            {
                var s = selector.Trim();
                if (s.Length > 0) into.Add(new CssRule(s, atContext, declarations));
            }
        }
    }

    public static List<CssDeclaration> ParseDeclarations(string body)
    {
        var result = new List<CssDeclaration>();
        foreach (var part in SplitTopLevel(body, ';'))
        {
            var colon = part.IndexOf(':');
            if (colon <= 0) continue;
            var property = part[..colon].Trim().ToLowerInvariant();
            var value = part[(colon + 1)..].Trim();
            var important = false;
            var bang = Regex.Match(value, @"\s*!\s*important\s*$", RegexOptions.IgnoreCase);
            if (bang.Success)
            {
                important = true;
                value = value[..bang.Index].Trim();
            }
            result.Add(new CssDeclaration(property, Regex.Replace(value, @"\s+", " "), important));
        }
        return result;
    }

    /// <summary>Splits on <paramref name="separator"/> outside parentheses, brackets and quotes.</summary>
    public static List<string> SplitTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        var depth = 0;
        char quote = '\0';
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '"' or '\'') { quote = c; continue; }
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']') depth--;
            else if (c == separator && depth == 0)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }
        parts.Add(text[start..]);
        return parts;
    }

    /// <summary>The specificity (ids, classes + attributes + pseudo-classes, types + pseudo-elements) of ONE selector.</summary>
    public static (int Ids, int Classes, int Types) Specificity(string selector)
    {
        int ids = 0, classes = 0, types = 0;
        var i = 0;
        var s = selector.Trim();
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '#') { ids++; i = SkipIdent(s, i + 1); }
            else if (c == '.') { classes++; i = SkipIdent(s, i + 1); }
            else if (c == '[')
            {
                classes++;
                var end = s.IndexOf(']', i);
                i = end < 0 ? s.Length : end + 1;
            }
            else if (c == ':')
            {
                if (i + 1 < s.Length && s[i + 1] == ':')
                {
                    types++;
                    i = SkipIdent(s, i + 2);
                    continue;
                }
                var nameStart = i + 1;
                var nameEnd = SkipIdent(s, nameStart);
                var name = s[nameStart..nameEnd].ToLowerInvariant();
                i = nameEnd;
                if (i < s.Length && s[i] == '(')
                {
                    var close = MatchParen(s, i);
                    var inner = s.Substring(i + 1, close - i - 1);
                    i = close + 1;
                    if (name is "not" or "is" or "has" or "matches")
                    {
                        var best = (Ids: 0, Classes: 0, Types: 0);
                        foreach (var arg in SplitTopLevel(inner, ','))
                        {
                            var sp = Specificity(Regex.Replace(arg.Trim(), @"^[>+~]\s*", string.Empty));
                            if (Compare(sp, best) > 0) best = sp;
                        }
                        ids += best.Ids; classes += best.Classes; types += best.Types;
                    }
                    else if (name == "where") { /* specificity 0 */ }
                    else classes++; // :nth-child(...), :lang(...), :dir(...)
                }
                else classes++;
            }
            else if (char.IsLetter(c) || c == '_' || c == '-')
            {
                types++;
                i = SkipIdent(s, i);
            }
            else i++; // *, combinators, whitespace
        }
        return (ids, classes, types);
    }

    public static int Compare((int Ids, int Classes, int Types) a, (int Ids, int Classes, int Types) b)
    {
        if (a.Ids != b.Ids) return a.Ids.CompareTo(b.Ids);
        if (a.Classes != b.Classes) return a.Classes.CompareTo(b.Classes);
        return a.Types.CompareTo(b.Types);
    }

    private static int SkipIdent(string s, int i)
    {
        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '-' or '_')) i++;
        return i;
    }

    private static int MatchParen(string s, int open)
    {
        var depth = 0;
        for (var i = open; i < s.Length; i++)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')' && --depth == 0) return i;
        }
        return s.Length - 1;
    }
}

/// <summary>Colour arithmetic for the contrast tests: <c>var()</c> resolution, <c>color-mix(in srgb, ...)</c> and the design tokens of a theme.</summary>
public static class CssColor
{
    /// <summary>
    /// Resolves a <c>#RRGGBB</c>, <c>var(--x[, fallback])</c> or <c>color-mix(in srgb, A p%, B [q%])</c> value to <c>#RRGGBB</c>.
    /// The mix is the per-channel sRGB interpolation a browser does, rounded half up to 8 bits.
    /// </summary>
    public static string Resolve(string value, IReadOnlyDictionary<string, string> variables)
    {
        var v = value.Trim();
        if (Regex.IsMatch(v, "^#[0-9a-fA-F]{6}$")) return v.ToUpperInvariant();
        if (Regex.IsMatch(v, "^#[0-9a-fA-F]{3}$")) return "#" + string.Concat(v.Skip(1).Select(ch => new string(ch, 2))).ToUpperInvariant();

        if (v.StartsWith("var(", StringComparison.OrdinalIgnoreCase) && v.EndsWith(')'))
        {
            var parts = CssRuleReader.SplitTopLevel(v[4..^1], ',');
            var name = parts[0].Trim();
            if (variables.TryGetValue(name, out var found)) return Resolve(found, variables);
            if (parts.Count > 1) return Resolve(string.Join(",", parts.Skip(1)), variables);
            throw new InvalidOperationException($"unresolved variable {name} in '{value}'");
        }

        if (v.StartsWith("color-mix(", StringComparison.OrdinalIgnoreCase) && v.EndsWith(')'))
        {
            var args = CssRuleReader.SplitTopLevel(v["color-mix(".Length..^1], ',');
            if (args.Count != 3 || !Regex.IsMatch(args[0].Trim(), @"^in\s+srgb$", RegexOptions.IgnoreCase))
                throw new InvalidOperationException($"only color-mix(in srgb, A, B) is supported: '{value}'");
            var (colorA, pctA) = SplitPercent(args[1]);
            var (colorB, pctB) = SplitPercent(args[2]);
            if (pctA is null && pctB is null) { pctA = 50; pctB = 50; }
            else if (pctA is null) pctA = 100 - pctB;
            else if (pctB is null) pctB = 100 - pctA;
            var a = Channels(Resolve(colorA, variables));
            var b = Channels(Resolve(colorB, variables));
            var total = pctA!.Value + pctB!.Value;
            var wa = pctA.Value / total;
            var wb = pctB.Value / total;
            var mixed = new int[3];
            for (var k = 0; k < 3; k++) mixed[k] = (int)Math.Floor(a[k] * wa + b[k] * wb + 0.5);
            return $"#{mixed[0]:X2}{mixed[1]:X2}{mixed[2]:X2}";
        }

        throw new InvalidOperationException($"unsupported colour '{value}'");
    }

    private static (string Color, double? Percent) SplitPercent(string arg)
    {
        var m = Regex.Match(arg.Trim(), @"^(?<c>.*?)\s+(?<p>[0-9.]+)%$|^(?<p2>[0-9.]+)%\s+(?<c2>.*)$", RegexOptions.Singleline);
        if (!m.Success) return (arg.Trim(), null);
        return m.Groups["c"].Success
            ? (m.Groups["c"].Value.Trim(), double.Parse(m.Groups["p"].Value, CultureInfo.InvariantCulture))
            : (m.Groups["c2"].Value.Trim(), double.Parse(m.Groups["p2"].Value, CultureInfo.InvariantCulture));
    }

    private static int[] Channels(string hex) => new[]
    {
        Convert.ToInt32(hex.Substring(1, 2), 16), Convert.ToInt32(hex.Substring(3, 2), 16), Convert.ToInt32(hex.Substring(5, 2), 16),
    };

    /// <summary>
    /// The custom properties of a theme from <c>tokens.css</c>: the light theme is the plain <c>:root</c> rules, the dark theme is the
    /// light theme overridden by <c>:root[data-theme="dark"]</c> (the later declaration wins).
    /// </summary>
    public static Dictionary<string, string> Tokens(bool dark)
    {
        var rules = CssRuleReader.Parse(CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css"));
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
        void Apply(Func<CssRule, bool> pick)
        {
            foreach (var rule in rules.Where(pick))
                foreach (var d in rule.Declarations.Where(d => d.Property.StartsWith("--", StringComparison.Ordinal)))
                    tokens[d.Property] = d.Value;
        }
        Apply(r => r.Selector == ":root" && r.AtContext.Length == 0);
        if (dark) Apply(r => r.Selector == ":root[data-theme=\"dark\"]" && r.AtContext.Length == 0);
        return tokens;
    }
}
