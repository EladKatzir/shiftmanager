using System.Text;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// Finds which <c>window.AppLocalizer</c> keys a JavaScript source file reads, by tokenizing the CODE — comments are
/// skipped, and string / template / regex literals are tokens rather than searchable text, so a key that is only
/// mentioned in a comment (<c>site.js</c> has such a line) or inside a string is never reported.
///
/// Recognized reads (everything else is deliberately ignored):
/// <list type="bullet">
/// <item><c>AppLocalizer.X</c>, <c>AppLocalizer?.X</c>, <c>AppLocalizer['X']</c>, <c>AppLocalizer?.['X']</c> — also inside
/// <c>${...}</c> of template literals;</item>
/// <item>the same forms on a local alias: <c>var L = window.AppLocalizer || {};</c> then <c>L.X</c>;</item>
/// <item>a string-literal FIRST ARGUMENT to a caller-supplied key-reader helper: <c>loc('X', 'fallback')</c>;</item>
/// <item>a string value of a caller-supplied key-holding property (<c>nameKey: 'X'</c>) — the shape used to hand keys
/// to those helpers through data. Only applied to files that mention <c>AppLocalizer</c> at all.</item>
/// </list>
/// Dynamic reads (<c>AppLocalizer[someVariable]</c>) cannot be resolved to a key; their lines are reported separately
/// so the caller can require the enclosing file's helper to be registered.
///
/// This is a scanner for this repo's hand-written browser JS, not a JavaScript parser: a <c>/</c> is treated as a
/// regex start only where an operand cannot precede it, and identifiers are ASCII-ish.
/// </summary>
internal static class JsLocalizerKeyScanner
{
    private const string DictionaryName = "AppLocalizer";

    internal sealed record KeyUse(string Key, int Line, string Via);

    internal sealed record ScanResult(IReadOnlyList<KeyUse> Keys, IReadOnlyList<int> DynamicReadLines);

    private enum Kind { Ident, Str, Punct, Other }

    private readonly record struct Token(Kind Kind, string Text, int Pos);

    /// <param name="source">The JavaScript source text.</param>
    /// <param name="keyReaderFunctions">Names of this file's helpers that look their first argument up in AppLocalizer.</param>
    /// <param name="keyProperties">Object-property names whose string value is a key (e.g. <c>nameKey</c>, <c>labelKey</c>).</param>
    internal static ScanResult Scan(
        string source,
        IReadOnlyCollection<string> keyReaderFunctions,
        IReadOnlyCollection<string> keyProperties)
    {
        var tokens = Tokenize(source);
        var keys = new List<KeyUse>();
        var dynamicReads = new List<int>();

        if (!tokens.Any(t => t.Kind == Kind.Ident && t.Text == DictionaryName))
        {
            return new ScanResult(keys, dynamicReads);
        }

        // Names that stand for the dictionary: AppLocalizer itself plus `NAME = [window.]AppLocalizer [|| {}]`.
        var dictionaryNames = new HashSet<string>(StringComparer.Ordinal) { DictionaryName };
        for (var i = 0; i + 2 < tokens.Count; i++)
        {
            if (tokens[i].Kind == Kind.Ident && IsPunct(tokens, i + 1, "=") && TryReadAliasTarget(tokens, i + 2))
            {
                dictionaryNames.Add(tokens[i].Text);
            }
        }

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind != Kind.Ident)
            {
                continue;
            }

            var afterDot = i > 0 && IsPunct(tokens, i - 1, ".");
            var stringArgument = IsPunct(tokens, i + 1, "(") && i + 2 < tokens.Count && tokens[i + 2].Kind == Kind.Str
                ? tokens[i + 2]
                : (Token?)null;

            if (dictionaryNames.Contains(token.Text) && (token.Text == DictionaryName || !afterDot))
            {
                ReadMember(tokens, i + 1, source, token.Text, keys, dynamicReads);
            }

            if (!afterDot && stringArgument is { } argument && keyReaderFunctions.Contains(token.Text))
            {
                keys.Add(new KeyUse(argument.Text, LineOf(source, argument.Pos), token.Text + "('…')"));
            }

            if (keyProperties.Contains(token.Text)
                && IsPunct(tokens, i + 1, ":") && i + 2 < tokens.Count && tokens[i + 2].Kind == Kind.Str)
            {
                keys.Add(new KeyUse(tokens[i + 2].Text, LineOf(source, tokens[i + 2].Pos), token.Text + ": '…'"));
            }
        }

        return new ScanResult(keys, dynamicReads);
    }

    // `AppLocalizer`, optionally `window.`-prefixed, ending the expression or followed by `|| {}`.
    private static bool TryReadAliasTarget(List<Token> t, int i)
    {
        if (i + 1 < t.Count && t[i].Kind == Kind.Ident && t[i].Text == "window" && IsPunct(t, i + 1, "."))
        {
            i += 2;
        }
        if (i >= t.Count || t[i].Kind != Kind.Ident || t[i].Text != DictionaryName)
        {
            return false;
        }
        var next = i + 1;
        if (next >= t.Count || IsPunct(t, next, ";"))
        {
            return true;
        }
        return IsPunct(t, next, "||") && IsPunct(t, next + 1, "{") && IsPunct(t, next + 2, "}");
    }

    // Reads what follows a dictionary reference: `.X`, `?.X`, `['X']`, `?.['X']`, or a dynamic `[expr]`.
    private static void ReadMember(List<Token> t, int i, string source, string via, List<KeyUse> keys, List<int> dynamicReads)
    {
        if (i >= t.Count) return;

        if ((IsPunct(t, i, ".") || IsPunct(t, i, "?.")) && i + 1 < t.Count && t[i + 1].Kind == Kind.Ident)
        {
            keys.Add(new KeyUse(t[i + 1].Text, LineOf(source, t[i + 1].Pos), via + ".X"));
            return;
        }

        if (IsPunct(t, i, "?.")) i++;
        if (!IsPunct(t, i, "[") || i + 1 >= t.Count) return;

        if (t[i + 1].Kind == Kind.Str && IsPunct(t, i + 2, "]"))
        {
            keys.Add(new KeyUse(t[i + 1].Text, LineOf(source, t[i + 1].Pos), via + "['X']"));
        }
        else
        {
            dynamicReads.Add(LineOf(source, t[i].Pos));
        }
    }

    private static bool IsPunct(List<Token> t, int i, string text) =>
        i >= 0 && i < t.Count && t[i].Kind == Kind.Punct && t[i].Text == text;

    private static int LineOf(string source, int pos)
    {
        var line = 1;
        for (var i = 0; i < pos && i < source.Length; i++)
        {
            if (source[i] == '\n') line++;
        }
        return line;
    }

    // ---- Tokenizer --------------------------------------------------------------------------

    private static List<Token> Tokenize(string s)
    {
        var tokens = new List<Token>();
        var i = 0;
        ScanCode(s, ref i, tokens, inTemplateExpression: false);
        return tokens;
    }

    // Scans code until the end of input or — for a template `${ ... }` — the matching closing brace.
    private static void ScanCode(string s, ref int i, List<Token> tokens, bool inTemplateExpression)
    {
        var depth = 0;
        while (i < s.Length)
        {
            var c = s[i];
            var start = i;

            if (char.IsWhiteSpace(c)) { i++; continue; }

            if (c == '/' && At(s, i + 1) == '/')
            {
                while (i < s.Length && s[i] != '\n') i++;
                continue;
            }
            if (c == '/' && At(s, i + 1) == '*')
            {
                var end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? s.Length : end + 2;
                continue;
            }
            if (c == '/' && RegexLiteralCanStart(tokens) && TrySkipRegexLiteral(s, ref i))
            {
                tokens.Add(new Token(Kind.Other, "/regex/", start));
                continue;
            }

            if (c == '\'' || c == '"')
            {
                tokens.Add(new Token(Kind.Str, ReadString(s, ref i), start));
                continue;
            }
            if (c == '`')
            {
                i++;
                ScanTemplate(s, ref i, tokens);
                tokens.Add(new Token(Kind.Other, "`template`", start));
                continue;
            }

            if (char.IsLetter(c) || c == '_' || c == '$')
            {
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '$')) i++;
                tokens.Add(new Token(Kind.Ident, s.Substring(start, i - start), start));
                continue;
            }
            if (char.IsDigit(c))
            {
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '.' || s[i] == '_')) i++;
                tokens.Add(new Token(Kind.Other, "0", start));
                continue;
            }

            if (c == '}' && inTemplateExpression && depth == 0)
            {
                i++;
                return;
            }
            if (c == '{') depth++;
            if (c == '}') depth--;

            if (c == '|' && At(s, i + 1) == '|') { i += 2; tokens.Add(new Token(Kind.Punct, "||", start)); continue; }
            if (c == '&' && At(s, i + 1) == '&') { i += 2; tokens.Add(new Token(Kind.Punct, "&&", start)); continue; }
            if (c == '?' && At(s, i + 1) == '.' && !char.IsDigit(At(s, i + 2))) { i += 2; tokens.Add(new Token(Kind.Punct, "?.", start)); continue; }

            i++;
            tokens.Add(new Token(Kind.Punct, c.ToString(), start));
        }
    }

    // Template literal body: literal text, with `${ code }` scanned as code (which may itself contain templates).
    private static void ScanTemplate(string s, ref int i, List<Token> tokens)
    {
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '\\') { i += 2; continue; }
            if (c == '`') { i++; return; }
            if (c == '$' && At(s, i + 1) == '{')
            {
                i += 2;
                ScanCode(s, ref i, tokens, inTemplateExpression: true);
                continue;
            }
            i++;
        }
    }

    private static string ReadString(string s, ref int i)
    {
        var quote = s[i++];
        var sb = new StringBuilder();
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '\\' && i + 1 < s.Length) { sb.Append(s[i + 1]); i += 2; continue; }
            i++;
            if (c == quote || c == '\n') break;
            sb.Append(c);
        }
        return sb.ToString();
    }

    // A `/` starts a regex literal only where an operand cannot precede it (after `(`, `,`, `=`, `return`, ...).
    private static bool RegexLiteralCanStart(List<Token> tokens)
    {
        if (tokens.Count == 0) return true;
        var previous = tokens[^1];
        return previous.Kind switch
        {
            Kind.Punct => previous.Text is not (")" or "]" or "}"),
            Kind.Ident => previous.Text is "return" or "typeof" or "case" or "in" or "of" or "delete"
                or "void" or "throw" or "new" or "else" or "do" or "instanceof",
            _ => false,
        };
    }

    private static bool TrySkipRegexLiteral(string s, ref int i)
    {
        var j = i + 1;
        var inClass = false;
        while (j < s.Length)
        {
            var c = s[j];
            if (c == '\n' || c == '\r') return false;
            if (c == '\\') { j += 2; continue; }
            if (c == '[') inClass = true;
            else if (c == ']') inClass = false;
            else if (c == '/' && !inClass)
            {
                j++;
                while (j < s.Length && char.IsLetter(s[j])) j++;
                i = j;
                return true;
            }
            j++;
        }
        return false;
    }

    private static char At(string s, int i) => i < s.Length ? s[i] : '\0';
}
