using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Frontend;

/// <summary>
/// FX-FINAL (final client review, "minified error-states.js: CONFIG is not defined", P0-09 concern 2). The scripts are served
/// minified (WebOptimizer + NUglify, Program.cs). NUglify renames a local name at its declaration but does NOT visit the
/// initializer of a destructuring default, so
/// <c>const { duration = CONFIG.toastDuration } = options;</c> was served as <c>duration:u=CONFIG.toastDuration</c> while
/// <c>const CONFIG</c> became <c>const e</c>: every call without an explicit value threw "CONFIG is not defined" (error-states.js
/// showToast, partial-data.js createSectionError with <c>getMessage</c>, error-boundary.js wrapElement with <c>element</c>).
/// The Node unit tests load the unminified source and could not see it.
/// <para>The rule this pins for every script in <c>wwwroot/js</c>: a destructuring default is a literal or uses browser globals
/// only; a value that needs a script-local name is read from the object in the function body instead.</para>
/// </summary>
public sealed class MinifierSafeDestructuringTests
{
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        "true", "false", "null", "undefined", "NaN", "Infinity", "this", "new", "typeof", "void",
        "window", "document", "navigator", "location", "console", "Math", "Date", "JSON", "Number", "String", "Boolean", "Array",
        "Object", "Promise", "Symbol", "Map", "Set", "Error", "Intl", "parseInt", "parseFloat", "isNaN", "setTimeout",
        "localStorage", "sessionStorage"
    };

    [Fact]
    public void NoScriptInWwwrootJs_HasADestructuringDefault_ThatNamesAScriptLocalIdentifier()
    {
        var root = CssTestHelpers.LocateRepoRoot();
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "wwwroot", "js"), "*.js", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".min.js", StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var hit in Find(File.ReadAllText(file)))
                offenders.Add($"{Path.GetFileName(file)}: {hit}");
        }

        string.Join("\n", offenders).Should().BeEmpty("NUglify leaves the names inside a destructuring default un-renamed, so the served script throws "
            + "'<name> is not defined'; read the value from the object in the function body instead");
    }

    [Fact]
    public void TheRule_Flags_TheShapesThatBrokeTheServedScripts_AndAllowsTheSafeOnes()
    {
        Find("const { duration = CONFIG.toastDuration, a } = options;").Should().ContainSingle().Which.Should().Contain("CONFIG");
        Find("const {\n  title = getMessage('x'),\n  message = getMessage('y'),\n  onRetry\n} = options;").Should().HaveCount(2);
        Find("function wrap(element, options = {}) { const { componentName = element.id || 'W' } = options; }")
            .Should().ContainSingle().Which.Should().Contain("element");
        Find("function f({ a = CONFIG.x }) {}").Should().ContainSingle();

        Find("const { level = 'info', showClose = true, n = 5, list = [], o = {}, t = window.x, d = Date.now() } = options;").Should().BeEmpty();
        Find("const { a = 'CONFIG.x' } = options; // const { b = CONFIG.y } = z;").Should().BeEmpty("strings and comments are not code");
        Find("const x = { a: CONFIG.x }; const y = { b = 1 } = z;").Should().BeEmpty("an object literal is not a pattern");
    }

    /// <summary>The destructuring defaults of <paramref name="source"/> whose initializer names something that is not a literal or a browser global.</summary>
    internal static IEnumerable<string> Find(string source)
    {
        var code = Strip(source);
        foreach (Match m in Regex.Matches(code, @"(?:\b(?:const|let|var)\s*|\bfunction\b[^(){}]*\(\s*(?:[^(){}]*,\s*)?|\(\s*(?:[^(){}]*,\s*)?)\{"))
        {
            var open = m.Index + m.Length - 1;
            var close = Matching(code, open);
            if (close < 0)
                continue;
            var after = code[(close + 1)..].TrimStart();
            var isDeclaration = Regex.IsMatch(m.Value, @"^(?:const|let|var)\b");
            var isFunctionParameter = m.Value.StartsWith("function", StringComparison.Ordinal);
            var isPattern = isDeclaration
                ? after.StartsWith('=') && !after.StartsWith("==", StringComparison.Ordinal) && !after.StartsWith("=>", StringComparison.Ordinal)          // const { a = 1 } = options;
                : isFunctionParameter
                    ? after.StartsWith(')') || after.StartsWith(',')                                       // function f({ a = 1 }) {}
                    : after.StartsWith(')') && after[1..].TrimStart().StartsWith("=>", StringComparison.Ordinal); // ({ a = 1 }) => {}
            if (!isPattern)
                continue;
            foreach (var entry in SplitTopLevel(code[(open + 1)..close]))
            {
                var eq = TopLevelEquals(entry);
                if (eq < 0)
                    continue;
                var init = entry[(eq + 1)..];
                if (init.Contains("=>") || init.Contains("function"))
                    continue;
                foreach (Match id in Regex.Matches(init, @"(?<![\w$.])[A-Za-z_$][\w$]*"))
                {
                    if (!Allowed.Contains(id.Value))
                        yield return $"`{entry.Trim()}` names `{id.Value}`";
                }
            }
        }
    }

    /// <summary>Source without comments, and with the inside of every string / template / regex literal blanked (same length).</summary>
    private static string Strip(string s)
    {
        var chars = s.ToCharArray();
        var prev = '\0';           // the last significant character (a closed literal counts as a value: '"')
        var prevWord = string.Empty;
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (c == '/' && i + 1 < chars.Length && chars[i + 1] == '/')
            {
                while (i < chars.Length && chars[i] != '\n') chars[i++] = ' ';
                i--;
            }
            else if (c == '/' && i + 1 < chars.Length && chars[i + 1] == '*')
            {
                var end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? chars.Length : end + 2;
                for (; i < end; i++) if (chars[i] != '\n') chars[i] = ' ';
                i--;
            }
            else if (c is '"' or '\'' or '`')
            {
                var q = c;
                i++;
                while (i < chars.Length && chars[i] != q)
                {
                    if (chars[i] == '\\' && i + 1 < chars.Length) chars[i++] = ' ';
                    if (chars[i] != '\n') chars[i] = ' ';
                    i++;
                }
                prev = '"';
                prevWord = string.Empty;
            }
            else if (c == '/' && (prev == '\0' || "(,=:[!&|?{};+-*%<>~^".Contains(prev) || prevWord is "return" or "typeof" or "case" or "in" or "of" or "throw" or "else"))
            {
                // a regular expression literal: blank it so a quote inside it does not open a string
                var inClass = false;
                i++;
                while (i < chars.Length && (chars[i] != '/' || inClass))
                {
                    if (chars[i] == '\\' && i + 1 < chars.Length) chars[i++] = ' ';
                    else if (chars[i] == '[') inClass = true;
                    else if (chars[i] == ']') inClass = false;
                    if (chars[i] != '\n') chars[i] = ' ';
                    i++;
                }
                prev = '"';
                prevWord = string.Empty;
            }
            else if (!char.IsWhiteSpace(c))
            {
                if (char.IsLetterOrDigit(c) || c is '_' or '$')
                {
                    var start = i;
                    while (i + 1 < chars.Length && (char.IsLetterOrDigit(chars[i + 1]) || chars[i + 1] is '_' or '$')) i++;
                    prevWord = new string(chars, start, i - start + 1);
                    prev = 'a';
                }
                else
                {
                    prev = c;
                    prevWord = string.Empty;
                }
            }
        }
        return new string(chars);
    }

    private static int Matching(string code, int open)
    {
        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            if (code[i] is '{' or '[' or '(') depth++;
            else if (code[i] is '}' or ']' or ')')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static IEnumerable<string> SplitTopLevel(string body)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] is '{' or '[' or '(') depth++;
            else if (body[i] is '}' or ']' or ')') depth--;
            else if (body[i] == ',' && depth == 0)
            {
                yield return body[start..i];
                start = i + 1;
            }
        }
        yield return body[start..];
    }

    private static int TopLevelEquals(string entry)
    {
        var depth = 0;
        for (var i = 0; i < entry.Length; i++)
        {
            if (entry[i] is '{' or '[' or '(') depth++;
            else if (entry[i] is '}' or ']' or ')') depth--;
            else if (entry[i] == '=' && depth == 0 && (i + 1 >= entry.Length || entry[i + 1] is not ('=' or '>')) && (i == 0 || entry[i - 1] is not ('=' or '!' or '<' or '>')))
                return i;
        }
        return -1;
    }
}
