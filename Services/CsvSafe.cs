namespace ShiftManager.Services;

/// <summary>
/// PT-24 (N12): the one place a CSV text field is made safe, shared by every export (the audit pages and the Justice analytics
/// export).
/// <para>A field is always wrapped in double quotes with embedded quotes doubled (so <c>Smith, "Bob"</c> stays one cell), and a
/// value that starts with a formula character (<c>= + - @</c>, tab, carriage return) gets a leading single quote so Excel and
/// Sheets read it as text and never as a formula (OWASP CSV injection). The guard is applied to the field as it will be
/// written, i.e. after any text has been substituted into it.</para>
/// </summary>
public static class CsvSafe
{
    /// <summary>The field as one quoted CSV cell. <c>null</c> is an empty cell.</summary>
    public static string Field(string? raw)
    {
        var text = raw ?? string.Empty;
        if (text.Length > 0 && IsFormulaStart(text[0]))
            text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    private static bool IsFormulaStart(char c) => c is '=' or '+' or '-' or '@' or '\t' or '\r';
}
