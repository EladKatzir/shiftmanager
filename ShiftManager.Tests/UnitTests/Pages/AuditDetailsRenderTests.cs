using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Services.Audit;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-26 (B3): the Details of an audit row, RENDERED by the real <c>Pages/Shared/_AuditDetails.cshtml</c> (the partial both audit pages use). A
/// version-1 Details text (what the automatic capture writes) becomes a Field / Before / After table, or, for the summary row of a bulk operation, a
/// list of counts. Everything else (an old hand-written row, plain text, another version, JSON that is not an object) is shown exactly as before, in
/// the <c>&lt;pre&gt;</c> block, and nothing throws. Every value is HTML-encoded. The real writer (<see cref="AuditChangeDetails"/>) builds the
/// texts, so the view reads what the capture really writes.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class AuditDetailsRenderTests
{
    private const string Partial = "~/Pages/Shared/_AuditDetails.cshtml";
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo Hebrew = CultureInfo.GetCultureInfo("he-IL");

    private readonly RazorPartialRenderer _renderer;

    public AuditDetailsRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private Task<string> RawAsync(string? details, CultureInfo? culture = null)
        => _renderer.RenderAsync<string?>(Partial, details, culture ?? English);

    /// <summary>Each body row as its cells joined with " | " (field, before, after), tags removed and entities decoded.</summary>
    private static List<string> BodyRows(string html)
    {
        var body = Regex.Match(html, "<tbody>(?<b>.*?)</tbody>", RegexOptions.Singleline).Groups["b"].Value;
        return Regex.Matches(body, "<tr[^>]*>(?<r>.*?)</tr>", RegexOptions.Singleline)
            .Select(m => string.Join(" | ", Regex.Matches(m.Groups["r"].Value, "<t[hd][^>]*>(?<c>.*?)</t[hd]>", RegexOptions.Singleline)
                .Select(c => WebUtility.HtmlDecode(Regex.Replace(c.Groups["c"].Value, "<[^>]+>", string.Empty)).Trim())))
            .ToList();
    }

    private static List<string> HeaderCells(string html)
    {
        var head = Regex.Match(html, "<thead>(?<h>.*?)</thead>", RegexOptions.Singleline).Groups["h"].Value;
        return Regex.Matches(head, "<th[^>]*>(?<c>.*?)</th>", RegexOptions.Singleline)
            .Select(c => WebUtility.HtmlDecode(Regex.Replace(c.Groups["c"].Value, "<[^>]+>", string.Empty)).Trim())
            .ToList();
    }

    private static Dictionary<string, object?> Values(params (string Name, object? Value)[] pairs) => pairs.ToDictionary(p => p.Name, p => p.Value);

    [Fact]
    public async Task AModifiedRow_IsAFieldBeforeAfterTable_OfTheChangedFieldsOnly()
    {
        var details = AuditChangeDetails.Build("Modified", new List<string> { "RowColor" },
            Values(("RowColor", "#112233"), ("Key", "CUSTOM_A")), Values(("RowColor", "#445566"), ("Key", "CUSTOM_A")));

        var html = await RawAsync(details);

        html.Should().Contain("<table class=\"audit-change-table\">").And.NotContain("<pre");
        HeaderCells(html).Should().Equal("Field", "Before", "After");
        BodyRows(html).Should().Equal("RowColor | #112233 | #445566");
        html.Should().NotContain("CUSTOM_A", "an unchanged field is not part of the change");
        html.Should().Contain("<bdi>#112233</bdi>", "a value is isolated, so a hex colour or an English word does not reorder inside a Hebrew page");
    }

    [Fact]
    public async Task AnAddedRow_ShowsTheNewValues_AndADashForTheMissingBeforeSide()
    {
        var details = AuditChangeDetails.Build("Added", null, null, Values(("Name", "Night"), ("Count", 3)));

        var html = await RawAsync(details);

        // the fields are in ordinal order, and a side that does not exist is a dash
        BodyRows(html).Should().Equal("Count | — | 3", "Name | — | Night");
    }

    [Fact]
    public async Task ADeletedRow_ShowsTheOldValues_AndADashForTheMissingAfterSide()
    {
        var details = AuditChangeDetails.Build("Deleted", null, Values(("Name", "Night")), null);

        var html = await RawAsync(details);

        BodyRows(html).Should().Equal("Name | Night | —");
    }

    [Fact]
    public async Task ARedactedValue_SaysItWasNotRecorded_AndNeverShowsTheMarker()
    {
        var details = AuditChangeDetails.Build("Modified", new List<string> { "Secret" },
            Values(("Secret", AuditChangeDetails.ChangedValue)), Values(("Secret", AuditChangeDetails.ChangedValue)));

        var html = await RawAsync(details);

        BodyRows(html).Should().Equal("Secret | (changed, value not recorded) | (changed, value not recorded)");
        html.Should().NotContain("&lt;changed&gt;").And.NotContain("<changed>");
    }

    [Fact]
    public async Task ATruncatedRow_SaysSomeValuesWereShortened_AndAFullRowDoesNot()
    {
        var truncated = "{\"v\":1,\"op\":\"Modified\",\"changed\":[\"A\"],\"before\":{\"A\":\"x\"},\"after\":{\"A\":\"y\"},\"truncated\":true}";
        var whole = "{\"v\":1,\"op\":\"Modified\",\"changed\":[\"A\"],\"before\":{\"A\":\"x\"},\"after\":{\"A\":\"y\"}}";

        var withNote = await RawAsync(truncated);
        var without = await RawAsync(whole);

        withNote.Should().Contain("class=\"audit-change-truncated\"").And.Contain("Some values were shortened.");
        BodyRows(withNote).Should().Equal("A | x | y");
        without.Should().NotContain("audit-change-truncated").And.NotContain("shortened");
    }

    [Fact]
    public async Task ABulkSummary_ListsTheCountsOfEachEntity_WithItsLabel()
    {
        var details = AuditChangeDetails.BuildBulk(new Dictionary<string, IReadOnlyDictionary<string, int>>
        {
            ["ShiftAssignment"] = new Dictionary<string, int> { ["Added"] = 3, ["Deleted"] = 1 },
            ["Chore"] = new Dictionary<string, int> { ["Added"] = 2 },
        });

        var html = await RawAsync(details);

        html.Should().Contain("<ul class=\"audit-bulk-counts\">").And.NotContain("<table").And.NotContain("<pre");
        var items = Regex.Matches(html, "<li[^>]*>(?<t>.*?)</li>", RegexOptions.Singleline)
            .Select(m => WebUtility.HtmlDecode(Regex.Replace(m.Groups["t"].Value, "<[^>]+>", string.Empty)).Trim()).ToList();
        items.Should().Equal("Chore (added 2)", "Shift Assignment (added 3, removed 1)");
    }

    [Fact]
    public async Task TheBulkList_IsolatesTheEntityName_SoARawEnglishNameDoesNotReorderInsideAHebrewLine()
    {
        // An entity type without a label shows its raw (English) name; inside a right-to-left line its neighbours' punctuation must not jump.
        var details = AuditChangeDetails.BuildBulk(new Dictionary<string, IReadOnlyDictionary<string, int>>
        {
            ["Zebra"] = new Dictionary<string, int> { ["Added"] = 2 },
            ["ShiftAssignment"] = new Dictionary<string, int> { ["Deleted"] = 1 },
        });

        var hebrew = WebUtility.HtmlDecode(await RawAsync(details, Hebrew));
        var english = WebUtility.HtmlDecode(await RawAsync(details, English));

        hebrew.Should().Contain("<li><bdi>Zebra</bdi> (הוספה 2)</li>").And.Contain("<li><bdi>שיבוץ משמרת</bdi> (הסרה 1)</li>");
        english.Should().Contain("<li><bdi>Zebra</bdi> (added 2)</li>").And.Contain("<li><bdi>Shift Assignment</bdi> (removed 1)</li>");
    }

    [Theory]
    [InlineData("{\"v\":1,\"op\":\"Bulk\"}")]
    [InlineData("{\"v\":1,\"op\":\"Bulk\",\"counts\":{}}")]
    [InlineData("{\"v\":1,\"op\":\"Bulk\",\"counts\":{\"ShiftAssignment\":{}}}")]
    public async Task ABulkSummaryWithoutCounts_SaysNoSingleChangeWasRecorded_NotTheRawJson(string details)
    {
        // The summary of a commit that changed only what the capture does not track (and the rows written before the count wording was fixed).
        var html = await RawAsync(details);

        html.Should().Contain("<p class=\"audit-bulk-empty\">No individual changes were recorded for this operation.</p>");
        html.Should().NotContain("<pre").And.NotContain("<table").And.NotContain("<ul").And.NotContain("\"v\"").And.NotContain("&quot;");
    }

    [Fact]
    public async Task ABulkSummaryWithoutCounts_InHebrew_IsOneHebrewLine()
    {
        var html = await RawAsync("{\"v\":1,\"op\":\"Bulk\",\"counts\":{}}", Hebrew);

        WebUtility.HtmlDecode(html).Should().Contain("<p class=\"audit-bulk-empty\">לא נרשמו שינויים בודדים עבור פעולה זו.</p>");
    }

    [Fact]
    public async Task AVersionOneRowWithoutBeforeOrAfter_IsShownAsItIsStored()
    {
        const string details = "{\"v\":1,\"op\":\"Modified\",\"changed\":[\"A\"]}";

        var html = await RawAsync(details);

        html.Should().Contain("<pre class=\"details-pre\">").And.NotContain("<table");
        WebUtility.HtmlDecode(html).Should().Contain(details);
    }

    [Fact]
    public async Task AnotherVersion_IsShownAsItIsStored_NotInterpreted()
    {
        const string details = "{\"v\":2,\"op\":\"Modified\",\"before\":{\"A\":\"x\"},\"after\":{\"A\":\"y\"}}";

        var html = await RawAsync(details);

        html.Should().Contain("<pre class=\"details-pre\">").And.NotContain("<table");
        WebUtility.HtmlDecode(html).Should().Contain(details);
    }

    [Fact]
    public async Task PlainText_IsShownInThePreBlock_Encoded()
    {
        const string details = "Imported 5 rows <b>x</b> & more";

        var html = await RawAsync(details);

        html.Should().Contain("<pre class=\"details-pre\">").And.NotContain("<table");
        html.Should().Contain("Imported 5 rows &lt;b&gt;x&lt;/b&gt; &amp; more").And.NotContain("<b>x</b>");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task NoDetails_WritesNothing(string? details)
    {
        var html = await RawAsync(details);

        html.Trim().Should().BeEmpty();
    }

    [Theory]
    [InlineData("42")]
    [InlineData("[1,2]")]
    [InlineData("\"x\"")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("{\"op\":\"Modified\"}")]
    [InlineData("{broken json")]
    public async Task JsonThatIsNotAVersionOneObject_IsShownAsItIsStored_AndNothingThrows(string details)
    {
        var html = await RawAsync(details);

        html.Should().Contain("<pre class=\"details-pre\">").And.NotContain("<table").And.NotContain("<ul");
        WebUtility.HtmlDecode(html).Should().Contain(details);
    }

    [Fact]
    public async Task EveryValueIsHtmlEncoded()
    {
        var details = AuditChangeDetails.Build("Modified", new List<string> { "Note" },
            Values(("Note", "<script>alert(1)</script>")), Values(("Note", "\"quoted\" & <b>bold</b>")));

        var html = await RawAsync(details);

        html.Should().NotContain("<script>").And.NotContain("<b>bold</b>");
        html.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt;");
        BodyRows(html).Should().Equal("Note | <script>alert(1)</script> | \"quoted\" & <b>bold</b>");
    }

    [Fact]
    public async Task InHebrew_TheHeadingsTheLabelsAndTheBulkCountsAreHebrew()
    {
        var table = await RawAsync(AuditChangeDetails.Build("Modified", new List<string> { "RowColor", "Secret" },
            Values(("RowColor", "#112233"), ("Secret", AuditChangeDetails.ChangedValue)),
            Values(("RowColor", "#445566"), ("Secret", AuditChangeDetails.ChangedValue))), Hebrew);
        var bulk = await RawAsync(AuditChangeDetails.BuildBulk(new Dictionary<string, IReadOnlyDictionary<string, int>>
        {
            ["ShiftAssignment"] = new Dictionary<string, int> { ["Added"] = 3, ["Deleted"] = 1 },
        }), Hebrew);
        var truncated = await RawAsync("{\"v\":1,\"op\":\"Modified\",\"changed\":[\"A\"],\"before\":{\"A\":\"x\"},\"after\":{\"A\":\"y\"},\"truncated\":true}", Hebrew);

        HeaderCells(table).Should().Equal("שדה", "לפני", "אחרי");
        BodyRows(table).Should().Equal("RowColor | #112233 | #445566", "Secret | (שונה, הערך לא נשמר) | (שונה, הערך לא נשמר)");
        WebUtility.HtmlDecode(bulk).Should().Contain("<bdi>שיבוץ משמרת</bdi> (הוספה 3, הסרה 1)");
        WebUtility.HtmlDecode(truncated).Should().Contain("חלק מהערכים קוצרו.");
    }

    [Fact]
    public async Task ANullOrMissingSide_IsADash_NeverTheWordNull()
    {
        // before: null (a property that had no value), after: a value; a changed name that one side lacks altogether is a dash too.
        var details = "{\"v\":1,\"op\":\"Modified\",\"changed\":[\"Note\",\"Other\"],\"before\":{\"Note\":null},\"after\":{\"Note\":\"hi\",\"Other\":5}}";

        var html = await RawAsync(details);

        BodyRows(html).Should().Equal("Note | — | hi", "Other | — | 5");
        html.Should().NotContain(">null<");
    }
}
