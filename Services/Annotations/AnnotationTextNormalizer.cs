using System.Text;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// The single normalization of annotation text (05 §4) and the server-side preview (FND-03). Text is stored literally
/// after normalization — never parsed into events (spec §1).
/// </summary>
public static class AnnotationTextNormalizer
{
    /// <summary>Free Text limit after normalization (PDR-08, decided).</summary>
    public const int FreeTextMaxLength = 1000;

    /// <summary>Cell Note limit after normalization (PDR-08, decided).</summary>
    public const int CellNoteMaxLength = 2000;

    /// <summary>The longest preview a range read returns.</summary>
    public const int PreviewMaxLength = 200;

    /// <summary>
    /// CRLF and CR → LF; C0 control characters (U+0000–U+001F) removed except LF and TAB; then trimmed. Null → "".
    /// Line ends are unified before controls are removed, so a CR is never lost as a control, and trimming runs last,
    /// so a control at either end cannot shield whitespace from the trim. Length limits apply to the result.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var unified = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var builder = new StringBuilder(unified.Length);
        foreach (var c in unified)
        {
            if (c < ' ' && c != '\n' && c != '\t')
                continue;
            builder.Append(c);
        }
        return builder.ToString().Trim();
    }

    /// <summary>
    /// The preview of normalized text: the whole text when it is at most <see cref="PreviewMaxLength"/> characters,
    /// otherwise cut on the last word boundary within that length (a hard cut when one word fills it, never inside a
    /// surrogate pair). <c>HasMore</c> when cut, or when the text has more than two lines (the UI shows two).
    /// </summary>
    public static (string Preview, bool HasMore) BuildPreview(string normalized)
    {
        ArgumentNullException.ThrowIfNull(normalized);
        var moreThanTwoLines = CountLineBreaks(normalized) >= 2;
        if (normalized.Length <= PreviewMaxLength)
            return (normalized, moreThanTwoLines);

        int cut;
        if (char.IsWhiteSpace(normalized[PreviewMaxLength]))
        {
            cut = PreviewMaxLength;
        }
        else
        {
            cut = -1;
            for (var i = PreviewMaxLength - 1; i > 0; i--)
            {
                if (char.IsWhiteSpace(normalized[i]))
                {
                    cut = i;
                    break;
                }
            }
            if (cut <= 0)
                cut = char.IsHighSurrogate(normalized[PreviewMaxLength - 1]) ? PreviewMaxLength - 1 : PreviewMaxLength;
        }
        var preview = normalized[..cut].TrimEnd();
        return (preview, true);
    }

    private static int CountLineBreaks(string text)
    {
        var count = 0;
        foreach (var c in text)
        {
            if (c == '\n' && ++count >= 2)
                break;
        }
        return count;
    }
}
