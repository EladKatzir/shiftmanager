using System.Net;
using System.Text.RegularExpressions;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// A tiny HTML reader for the Justice render tests (batch B2). The test project has no HTML parser package, and the markup
/// under test is the well-formed output of two Razor partials, so a small tolerant tokenizer is enough: elements, attributes
/// (entity-decoded), text (entity-decoded), void elements, comments. Selectors: comma lists of compounds (<c>tag</c>,
/// <c>.class</c>, <c>[attr]</c>, <c>[attr=value]</c>) joined by a descendant space or a <c>&gt;</c> child combinator.
/// </summary>
internal sealed class MarkupNode
{
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    public string Tag { get; }
    public string Text { get; }
    public Dictionary<string, string> Attrs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<MarkupNode> Children { get; } = new();
    public MarkupNode? Parent { get; private set; }

    public MarkupNode(string tag, string text = "")
    {
        Tag = tag;
        Text = text;
    }

    internal void Add(MarkupNode child)
    {
        child.Parent = this;
        Children.Add(child);
    }

    public bool IsText => Tag == "#text";
    public bool Has(string attr) => Attrs.ContainsKey(attr);
    public string? Attr(string name) => Attrs.TryGetValue(name, out var v) ? v : null;
    public bool HasClass(string cls) => (Attr("class") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(cls);

    /// <summary>The decoded text of this node and everything below it, whitespace collapsed and trimmed (hidden parts included).</summary>
    public string InnerText()
    {
        var sb = new System.Text.StringBuilder();
        Collect(this, sb);
        return Spaces.Replace(sb.ToString(), " ").Trim();
    }

    private static void Collect(MarkupNode node, System.Text.StringBuilder sb)
    {
        if (node.IsText) { sb.Append(node.Text); return; }
        foreach (var child in node.Children) Collect(child, sb);
    }

    public IEnumerable<MarkupNode> Descendants()
    {
        foreach (var child in Children)
        {
            if (child.IsText) continue;
            yield return child;
            foreach (var deeper in child.Descendants()) yield return deeper;
        }
    }

    public IReadOnlyList<MarkupNode> Select(string selector)
    {
        var parts = selector.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).Select(Parse).ToList();
        return Descendants().Where(n => parts.Any(p => Matches(n, p, p.Count - 1, this))).ToList();
    }

    public MarkupNode? First(string selector)
    {
        var found = Select(selector);
        return found.Count == 0 ? null : found[0];
    }

    public MarkupNode Single(string selector)
    {
        var all = Select(selector);
        if (all.Count != 1) throw new InvalidOperationException($"'{selector}' matched {all.Count} nodes, expected 1");
        return all[0];
    }

    public bool Exists(string selector) => Select(selector).Count > 0;

    /// <summary>True when this node or an ancestor (stopping at <paramref name="stopAt"/>) matches the selector.</summary>
    public bool IsInside(string selector)
    {
        var parts = selector.Split(',').Select(p => p.Trim()).Select(Parse).ToList();
        for (var n = this; n != null && !n.IsText; n = n.Parent)
            if (parts.Any(p => Matches(n, p, p.Count - 1, null))) return true;
        return false;
    }

    // ---- selectors ---------------------------------------------------------------------------------------------

    private sealed record Step(string Combinator, string? Tag, List<string> Classes, List<(string Name, string? Value)> Attrs);

    private static List<Step> Parse(string selector)
    {
        var tokens = Regex.Matches(selector.Replace(">", " > "), @"\S+").Select(m => m.Value).ToList();
        var steps = new List<Step>();
        var combinator = " ";
        foreach (var token in tokens)
        {
            if (token == ">") { combinator = ">"; continue; }
            string? tag = null;
            var classes = new List<string>();
            var attrs = new List<(string, string?)>();
            var rest = token;
            var m = Regex.Match(rest, @"^[a-zA-Z][a-zA-Z0-9]*");
            if (m.Success) { tag = m.Value.ToLowerInvariant(); rest = rest[m.Length..]; }
            while (rest.Length > 0)
            {
                if ((m = Regex.Match(rest, @"^\.([\w-]+)")).Success) classes.Add(m.Groups[1].Value);
                else if ((m = Regex.Match(rest, "^\\[([\\w-]+)(?:=(?:\"([^\"]*)\"|'([^']*)'|([^\\]]*)))?\\]")).Success)
                    attrs.Add((m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Success ? m.Groups[4].Value : null));
                else throw new ArgumentException("selector not supported: " + selector);
                rest = rest[m.Length..];
            }
            steps.Add(new Step(combinator, tag, classes, attrs));
            combinator = " ";
        }
        return steps;
    }

    private static bool Matches(MarkupNode node, List<Step> steps, int index, MarkupNode? root)
    {
        var step = steps[index];
        if (step.Tag != null && step.Tag != node.Tag) return false;
        if (!step.Classes.All(node.HasClass)) return false;
        foreach (var (name, value) in step.Attrs)
        {
            if (!node.Has(name)) return false;
            if (value != null && node.Attr(name) != value) return false;
        }
        if (index == 0) return true;
        var parent = node.Parent;
        if (step.Combinator == ">")
            return parent != null && !parent.IsText && Matches(parent, steps, index - 1, root);
        for (; parent != null; parent = parent.Parent)
            if (Matches(parent, steps, index - 1, root)) return true;
        return false;
    }
}

internal static class Markup
{
    private static readonly HashSet<string> Voids = new(StringComparer.OrdinalIgnoreCase)
        { "input", "br", "hr", "img", "meta", "link", "col", "area", "base", "source", "wbr" };

    private static readonly Regex Token = new(
        @"<!--.*?-->|<(?<close>/)?(?<tag>[a-zA-Z][a-zA-Z0-9-]*)(?<attrs>(?:[^>""']|""[^""]*""|'[^']*')*)>|(?<text>[^<]+)",
        RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex Attribute = new(
        "(?<name>[^\\s=/>]+)(?:\\s*=\\s*(?:\"(?<dq>[^\"]*)\"|'(?<sq>[^']*)'|(?<uq>[^\\s>]+)))?", RegexOptions.Compiled);

    /// <summary>Parses markup into a root node whose children are the top-level nodes.</summary>
    public static MarkupNode Parse(string html)
    {
        var root = new MarkupNode("#root");
        var current = root;
        foreach (Match m in Token.Matches(html))
        {
            if (m.Value.StartsWith("<!--", StringComparison.Ordinal)) continue;
            if (m.Groups["text"].Success)
            {
                current.Add(new MarkupNode("#text", WebUtility.HtmlDecode(m.Groups["text"].Value)));
                continue;
            }

            var tag = m.Groups["tag"].Value.ToLowerInvariant();
            if (m.Groups["close"].Success)
            {
                for (var n = current; n != null && n != root; n = n.Parent)
                    if (n.Tag == tag) { current = n.Parent ?? root; break; }
                continue;
            }

            var element = new MarkupNode(tag);
            var attrText = m.Groups["attrs"].Value;
            foreach (Match a in Attribute.Matches(attrText.TrimEnd('/')))
            {
                var value = a.Groups["dq"].Success ? a.Groups["dq"].Value
                          : a.Groups["sq"].Success ? a.Groups["sq"].Value
                          : a.Groups["uq"].Success ? a.Groups["uq"].Value : "";
                element.Attrs[a.Groups["name"].Value] = WebUtility.HtmlDecode(value);
            }
            current.Add(element);
            if (!Voids.Contains(tag) && !attrText.TrimEnd().EndsWith('/')) current = element;
        }
        return root;
    }
}
