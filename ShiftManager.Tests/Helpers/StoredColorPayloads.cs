namespace ShiftManager.Tests.Helpers;

/// <summary>
/// The stored-color values P0-01b's tests feed to every writer and every render sink: anything that is not a strict
/// <c>#RRGGBB</c> must never reach an inline <c>style</c> / <c>data-color</c> attribute, and a writer must not store it.
/// Shared so the render tests and the writer tests cannot drift apart.
/// </summary>
public static class StoredColorPayloads
{
    /// <summary>A token inside most payloads: it must appear nowhere in rendered markup.</summary>
    public const string Marker = "zz-injected-zz";

    /// <summary>
    /// Sad paths from the P0-01b brief: a smuggled declaration (<c>;</c>), a closing brace, <c>url(</c>, quotes, Hebrew,
    /// 3-digit hex, a valid hex followed by a smuggled declaration, and not-strict-hex lookalikes.
    /// </summary>
    public static readonly string[] Invalid =
    {
        "red; outline: 4px dashed #ff0000",                  // BV-04, verbatim
        "red; outline:4px dashed " + Marker,
        "x; y " + Marker,
        "} body { display: none } " + Marker,
        "}",
        "url(",
        "url(https://example.invalid/" + Marker + ".png)",
        "\"quoted\" 'single' " + Marker,
        "\" onmouseover=\"alert(1)\" " + Marker,
        "#112233; outline: 4px dashed " + Marker,            // valid hex followed by a smuggled declaration
        "#112233 " + Marker,
        "אדום; צבע " + Marker,                              // Hebrew
        "#fff",                                              // 3-digit hex is rejected, as ColorUtilities does
        "#12345",
        "#1234567",
        "#12345" + Marker,
        "#GGGGGG",
        "#ＡＢＣＤＥＦ",     // full-width letters are not [0-9A-Fa-f]
        "red",
        "rgb(1,2,3)",
    };

    public static TheoryData<string> InvalidData()
    {
        var data = new TheoryData<string>();
        foreach (var p in Invalid) data.Add(p);
        return data;
    }
}
