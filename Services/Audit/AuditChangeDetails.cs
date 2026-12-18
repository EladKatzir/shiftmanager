using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace ShiftManager.Services.Audit;

/// <summary>
/// PT-26 (B2): the <c>Details</c> text of an automatic audit row, <c>{"v":1,"op":"Modified","changed":[..],"before":{..},"after":{..}}</c>,
/// and the reader the audit viewer uses.
///
/// Writer rules: names in ordinal order (the same text on every run); a string longer than 200 characters is cut (never between the two
/// halves of a surrogate pair) and ends in an ellipsis; <c>byte[]</c> is <c>"&lt;binary&gt;"</c>; an enum is its name; DateOnly / TimeOnly
/// are ISO; a <see cref="DateTime"/> is written as stored, with a trailing <c>Z</c> only when its kind is Utc (the server runs on local
/// time and SQLite hands values back as Unspecified: converting them would shift every one); the whole text is at most 4000 characters,
/// past that the longest values are dropped first and <c>"truncated":true</c> is added. Hebrew stays literal; HTML characters,
/// quotes, backslashes, control characters and U+2028 / U+2029 are escaped, so the text is always valid JSON and safe in a page.
/// The writer never throws on a value.
///
/// Reader rule: <see cref="TryParse"/> returns null for anything that is not a version-1 object (an old hand-written row, plain text,
/// null); it never throws.
/// </summary>
public static class AuditChangeDetails
{
    /// <summary>What a redacted or changed-only property is written as, on both sides.</summary>
    public const string ChangedValue = "<changed>";

    /// <summary>The longest <c>Details</c> text the writer returns.</summary>
    public const int MaxDetailsLength = 4000;

    /// <summary>The longest string value kept whole.</summary>
    public const int MaxStringLength = 200;

    private const string Ellipsis = "…";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Hebrew (and every other BMP letter) literal; HTML-sensitive characters, quotes, backslash, control characters and the
    // line / paragraph separators stay escaped (they are never "allowed" whatever the ranges say).
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    private sealed record Entry(string Name, string Fragment);

    /// <summary>The Details of one Added / Modified / Deleted row. <paramref name="changed"/>, <paramref name="before"/> and
    /// <paramref name="after"/> are each written only when not null.</summary>
    public static string Build(
        string op,
        IReadOnlyCollection<string>? changed,
        IReadOnlyDictionary<string, object?>? before,
        IReadOnlyDictionary<string, object?>? after)
    {
        var changedNames = changed?.OrderBy(n => n, StringComparer.Ordinal).ToList();
        var beforeEntries = before == null ? null : Entries(before);
        var afterEntries = after == null ? null : Entries(after);

        var truncated = false;
        var json = Assemble(op, changedNames, beforeEntries, afterEntries, truncated);
        while (json.Length > MaxDetailsLength && DropLongestValue(beforeEntries, afterEntries))
        {
            truncated = true;
            json = Assemble(op, changedNames, beforeEntries, afterEntries, truncated);
        }

        // Only reachable with hundreds of property names: the names themselves are the last thing to go.
        while (json.Length > MaxDetailsLength && changedNames is { Count: > 0 })
        {
            changedNames.RemoveAt(changedNames.Count - 1);
            truncated = true;
            json = Assemble(op, changedNames, beforeEntries, afterEntries, truncated);
        }

        return json;
    }

    /// <summary>The Details of a summary row: <c>{"v":1,"op":"Bulk","counts":{"ShiftAssignment":{"Added":3,"Deleted":1}}}</c>, both levels
    /// in ordinal order.</summary>
    public static string BuildBulk(IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> counts)
    {
        var sb = new StringBuilder("{\"v\":1,\"op\":\"Bulk\",\"counts\":{");
        var firstType = true;
        foreach (var type in counts.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!firstType) sb.Append(',');
            firstType = false;
            sb.Append(Str(type.Key)).Append(":{");
            var firstOp = true;
            foreach (var op in type.Value.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (!firstOp) sb.Append(',');
                firstOp = false;
                sb.Append(Str(op.Key)).Append(':').Append(op.Value.ToString(Inv));
            }
            sb.Append('}');
        }
        return sb.Append("}}").ToString();
    }

    /// <summary>Reads a version-1 Details text. Null for null, empty, plain text, another version or anything else; never throws.</summary>
    public static AuditChangeModel? TryParse(string? details)
    {
        if (string.IsNullOrWhiteSpace(details))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(details);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            if (!root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != 1)
                return null;
            if (!root.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String)
                return null;

            var changed = new List<string>();
            if (root.TryGetProperty("changed", out var changedEl) && changedEl.ValueKind == JsonValueKind.Array)
                foreach (var item in changedEl.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String)
                        changed.Add(item.GetString() ?? string.Empty);

            var counts = new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal);
            if (root.TryGetProperty("counts", out var countsEl) && countsEl.ValueKind == JsonValueKind.Object)
                foreach (var type in countsEl.EnumerateObject())
                {
                    if (type.Value.ValueKind != JsonValueKind.Object)
                        continue;
                    var inner = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var o in type.Value.EnumerateObject())
                        if (o.Value.ValueKind == JsonValueKind.Number && o.Value.TryGetInt32(out var n))
                            inner[o.Name] = n;
                    counts[type.Name] = inner;
                }

            var truncated = root.TryGetProperty("truncated", out var t) && t.ValueKind == JsonValueKind.True;
            return new AuditChangeModel(op.GetString() ?? string.Empty, changed, Values(root, "before"), Values(root, "after"), counts, truncated);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyDictionary<string, JsonElement> Values(JsonElement root, string name)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Object)
            foreach (var p in el.EnumerateObject())
                result[p.Name] = p.Value.Clone();
        return result;
    }

    private static List<Entry> Entries(IReadOnlyDictionary<string, object?> values)
        => values.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new Entry(kv.Key, Fragment(kv.Value))).ToList();

    private static string Assemble(string op, List<string>? changed, List<Entry>? before, List<Entry>? after, bool truncated)
    {
        var sb = new StringBuilder("{\"v\":1,\"op\":").Append(Str(op));
        if (changed != null)
        {
            sb.Append(",\"changed\":[");
            for (var i = 0; i < changed.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Str(changed[i]));
            }
            sb.Append(']');
        }
        AppendObject(sb, "before", before);
        AppendObject(sb, "after", after);
        if (truncated)
            sb.Append(",\"truncated\":true");
        return sb.Append('}').ToString();
    }

    private static void AppendObject(StringBuilder sb, string name, List<Entry>? entries)
    {
        if (entries == null)
            return;
        sb.Append(",\"").Append(name).Append("\":{");
        for (var i = 0; i < entries.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(Str(entries[i].Name)).Append(':').Append(entries[i].Fragment);
        }
        sb.Append('}');
    }

    /// <summary>Removes the single longest value (ties: the later name, the "after" side first). False when none is left.</summary>
    private static bool DropLongestValue(List<Entry>? before, List<Entry>? after)
    {
        List<Entry>? holder = null;
        var index = -1;
        var best = (Length: -1, Name: string.Empty);
        void Scan(List<Entry>? list)
        {
            if (list == null) return;
            for (var i = 0; i < list.Count; i++)
            {
                var len = list[i].Fragment.Length;
                if (len > best.Length || (len == best.Length && string.CompareOrdinal(list[i].Name, best.Name) >= 0))
                {
                    best = (len, list[i].Name);
                    holder = list;
                    index = i;
                }
            }
        }
        Scan(before);
        Scan(after);
        if (holder == null)
            return false;
        holder.RemoveAt(index);
        return true;
    }

    private static string Str(string value) => JsonSerializer.Serialize(value, Options);

    private static string Fragment(object? value)
    {
        try
        {
            return value switch
            {
                null => "null",
                string s => Str(Cut(s)),
                bool b => b ? "true" : "false",
                byte[] => Str("<binary>"),
                Enum e => Str(e.ToString()),
                DateOnly d => Str(d.ToString("yyyy-MM-dd", Inv)),
                TimeOnly t => Str(t.ToString("HH:mm:ss.FFFFFFF", Inv)),
                DateTime dt => Str(FormatDateTime(dt)),
                DateTimeOffset dto => Str(dto.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", Inv)),
                int or long or short or byte or sbyte or ushort or uint or ulong => Convert.ToString(value, Inv) ?? "0",
                decimal m => m.ToString(Inv),
                double x => double.IsFinite(x) ? x.ToString("R", Inv) : Str(x.ToString(Inv)),
                float f => float.IsFinite(f) ? f.ToString("R", Inv) : Str(f.ToString(Inv)),
                Guid g => Str(g.ToString()),
                _ => Str(Cut(Convert.ToString(value, Inv) ?? string.Empty)),
            };
        }
        catch (Exception)
        {
            // A value that cannot be formatted must not break the row: it is named by its type only, never by content.
            return Str("<" + value?.GetType().Name + ">");
        }
    }

    private static string FormatDateTime(DateTime dt)
    {
        var text = dt.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", Inv);
        return dt.Kind == DateTimeKind.Utc ? text + "Z" : text;
    }

    private static string Cut(string s)
    {
        if (s.Length <= MaxStringLength)
            return s;
        var end = MaxStringLength;
        if (char.IsHighSurrogate(s[end - 1]) && char.IsLowSurrogate(s[end]))
            end--;
        return s[..end] + Ellipsis;
    }
}

/// <summary>A parsed version-1 <c>Details</c> text.</summary>
public sealed record AuditChangeModel(
    string Op,
    IReadOnlyList<string> Changed,
    IReadOnlyDictionary<string, JsonElement> Before,
    IReadOnlyDictionary<string, JsonElement> After,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> Counts,
    bool Truncated);
