using System.Text.Json;
using FluentAssertions;
using ShiftManager.Services;
using ShiftManager.Services.Audit;

namespace ShiftManager.Tests.UnitTests.Services.Audit;

/// <summary>
/// PT-26 / B2: the <c>Details</c> writer and reader of the automatic audit rows (<c>{"v":1,...}</c>).
/// The writer never throws and its output is always valid JSON, whatever a user typed into a recorded property.
/// </summary>
public sealed class AuditChangeDetailsTests
{
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string One(object? value) =>
        AuditChangeDetails.Build("Added", null, null, new Dictionary<string, object?> { ["P"] = value });

    private static JsonElement AfterP(object? value) => Parse(One(value)).GetProperty("after").GetProperty("P");

    [Fact]
    public void ModifiedShape_IsVersionOneOrdinalOrdered()
    {
        var json = AuditChangeDetails.Build("Modified",
            new[] { "b", "B", "a" },
            new Dictionary<string, object?> { ["b"] = 1, ["B"] = 2, ["a"] = 3 },
            new Dictionary<string, object?> { ["b"] = 4, ["B"] = 5, ["a"] = 6 });

        json.Should().Be("{\"v\":1,\"op\":\"Modified\",\"changed\":[\"B\",\"a\",\"b\"],\"before\":{\"B\":2,\"a\":3,\"b\":1},\"after\":{\"B\":5,\"a\":6,\"b\":4}}",
            "ordinal order: upper case before lower case, the same on every run");
    }

    [Fact]
    public void NullValue_IsWrittenAsJsonNull_AndTheChangedMarkerAsItsOwnString()
    {
        var json = AuditChangeDetails.Build("Modified", new[] { "Content", "Note" },
            new Dictionary<string, object?> { ["Content"] = AuditChangeDetails.ChangedValue, ["Note"] = null },
            new Dictionary<string, object?> { ["Content"] = AuditChangeDetails.ChangedValue, ["Note"] = "swap ok" });

        json.Should().Be("{\"v\":1,\"op\":\"Modified\",\"changed\":[\"Content\",\"Note\"],\"before\":{\"Content\":\"<changed>\",\"Note\":null},\"after\":{\"Content\":\"<changed>\",\"Note\":\"swap ok\"}}"
            .Replace("<", "\\u003C").Replace(">", "\\u003E"),
            "the HTML characters stay escaped; a reader gets the text back");
        Parse(json).GetProperty("after").GetProperty("Content").GetString().Should().Be("<changed>");
    }

    [Fact]
    public void LongString_IsCutAtTwoHundredCharsWithAnEllipsis()
    {
        var value = AfterP(new string('x', 250)).GetString()!;

        value.Should().Be(new string('x', 200) + "…");
    }

    [Fact]
    public void StringOfExactlyTwoHundredChars_IsKept()
    {
        AfterP(new string('x', 200)).GetString().Should().Be(new string('x', 200));
    }

    [Fact]
    public void CutThatWouldSplitASurrogatePair_KeepsValidUtf16()
    {
        // 199 'x' then an emoji (2 UTF-16 units: index 199 and 200) then more text: a cut at 200 would orphan the high surrogate.
        var input = new string('x', 199) + "\U0001F600" + "tail";

        var cut = AfterP(input).GetString()!;

        cut.Should().Be(new string('x', 199) + "…");
        cut.Any(char.IsSurrogate).Should().BeFalse();
        var act = () => System.Text.Encoding.UTF8.GetBytes(cut);
        act.Should().NotThrow();
    }

    [Fact]
    public void WholeDetailsOverFourThousandChars_DropsTheLongestValuesFirst_AndSaysSo()
    {
        var before = new Dictionary<string, object?>();
        var after = new Dictionary<string, object?>();
        var changed = new List<string>();
        for (var i = 0; i < 40; i++)
        {
            var name = $"P{i:D2}";
            changed.Add(name);
            before[name] = new string((char)('a' + i % 26), 10 + i * 4);   // lengths 10..166, all under the per-string cut
            after[name] = new string((char)('A' + i % 26), 10 + i * 4);
        }

        var json = AuditChangeDetails.Build("Modified", changed, before, after);

        json.Length.Should().BeLessThanOrEqualTo(AuditChangeDetails.MaxDetailsLength);
        var root = Parse(json);
        root.GetProperty("truncated").GetBoolean().Should().BeTrue();
        root.GetProperty("changed").GetArrayLength().Should().Be(40, "the names of what changed are never dropped");
        var keptAfter = root.GetProperty("after").EnumerateObject().Select(p => p.Name).ToList();
        keptAfter.Should().Contain("P00", "the shortest values survive");
        keptAfter.Should().NotContain("P39", "the longest value goes first");
    }

    [Fact]
    public void ShortDetails_HaveNoTruncatedKey()
    {
        Parse(One("x")).TryGetProperty("truncated", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("enum", "Tuesday")]
    [InlineData("dateonly", "2026-12-18")]
    [InlineData("timeonly", "08:30:00")]
    [InlineData("utc", "2026-12-18T08:30:00Z")]
    [InlineData("binary", "<binary>")]
    public void ValueFormats(string kind, string expected)
    {
        object value = kind switch
        {
            "enum" => DayOfWeek.Tuesday,
            "dateonly" => new DateOnly(2026, 12, 18),
            "timeonly" => new TimeOnly(8, 30),
            "utc" => new DateTime(2026, 12, 18, 8, 30, 0, DateTimeKind.Utc),
            _ => new byte[] { 1, 2, 3 },
        };

        AfterP(value).GetString().Should().Be(expected);
    }

    [Fact]
    public void DateTimeOfKindUnspecified_IsWrittenAsStored_NotConvertedToUtc()
    {
        // The server runs on local (Israel) time and SQLite hands DateTime values back as Unspecified: a UTC conversion would shift every one.
        var stored = new DateTime(2026, 12, 18, 8, 30, 0, DateTimeKind.Unspecified);

        AfterP(stored).GetString().Should().Be("2026-12-18T08:30:00");
    }

    [Fact]
    public void DateTimeWithFraction_KeepsTheFraction()
    {
        AfterP(new DateTime(2026, 12, 18, 8, 30, 0, 500, DateTimeKind.Utc)).GetString().Should().Be("2026-12-18T08:30:00.5Z");
    }

    [Fact]
    public void NumbersAndBooleans_AreJsonLiterals()
    {
        var json = AuditChangeDetails.Build("Added", null, null, new Dictionary<string, object?>
        {
            ["Count"] = 7, ["Flag"] = true, ["Big"] = 12345678901L, ["Ratio"] = 1.5d, ["Nullable"] = (int?)null,
        });

        var after = Parse(json).GetProperty("after");
        after.GetProperty("Count").GetInt32().Should().Be(7);
        after.GetProperty("Flag").GetBoolean().Should().BeTrue();
        after.GetProperty("Big").GetInt64().Should().Be(12345678901L);
        after.GetProperty("Ratio").GetDouble().Should().Be(1.5d);
        after.GetProperty("Nullable").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void QuotesBackslashesAndScriptTags_RoundTripAsValidJson_AndAreNeverRawInTheText()
    {
        const string nasty = "he said \"hi\" \\ path </script><b>&'";

        var json = One(nasty);

        Parse(json).GetProperty("after").GetProperty("P").GetString().Should().Be(nasty);
        json.Should().NotContain("</script>").And.NotContain("<b>");
    }

    [Fact]
    public void HebrewStaysLiteral_ButHtmlCharactersStayEscaped()
    {
        var json = One("משמרת <בוקר>");

        json.Should().Contain("משמרת");
        json.Should().Contain("\\u003C").And.NotContain("<");
        Parse(json).GetProperty("after").GetProperty("P").GetString().Should().Be("משמרת <בוקר>");
    }

    [Fact]
    public void LineAndParagraphSeparators_AreEscaped()
    {
        var json = One("a\u2028b\u2029c");

        json.Should().NotContain("\u2028").And.NotContain("\u2029");
        json.Should().Contain("\\u2028").And.Contain("\\u2029");
        Parse(json).GetProperty("after").GetProperty("P").GetString().Should().Be("a\u2028b\u2029c");
    }

    [Fact]
    public void ControlCharacters_AreEscaped_AndRoundTrip()
    {
        var json = One("line1\nline2\ttab\u0001");

        json.Should().NotContain("\n").And.NotContain("\t");
        Parse(json).GetProperty("after").GetProperty("P").GetString().Should().Be("line1\nline2\ttab\u0001");
    }

    [Fact]
    public void BulkShape_HasSummedCountsInOrdinalOrder()
    {
        var counts = new SortedDictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal)
        {
            ["ShiftAssignment"] = new Dictionary<string, int> { ["Deleted"] = 1, ["Added"] = 3 },
            ["Chore"] = new Dictionary<string, int> { ["Modified"] = 2 },
        };

        var json = AuditChangeDetails.BuildBulk(counts);

        json.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{\"Chore\":{\"Modified\":2},\"ShiftAssignment\":{\"Added\":3,\"Deleted\":1}}}");
    }

    [Fact]
    public void Reader_RoundTripsAModifiedRow()
    {
        var json = AuditChangeDetails.Build("Modified", new[] { "RowColor" },
            new Dictionary<string, object?> { ["RowColor"] = "#112233" },
            new Dictionary<string, object?> { ["RowColor"] = "#445566" });

        var model = AuditChangeDetails.TryParse(json);

        model.Should().NotBeNull();
        model!.Op.Should().Be("Modified");
        model.Changed.Should().Equal("RowColor");
        model.Before["RowColor"].GetString().Should().Be("#112233");
        model.After["RowColor"].GetString().Should().Be("#445566");
        model.Truncated.Should().BeFalse();
    }

    [Fact]
    public void Reader_RoundTripsABulkRow()
    {
        var json = AuditChangeDetails.BuildBulk(new Dictionary<string, IReadOnlyDictionary<string, int>>
        {
            ["ShiftAssignment"] = new Dictionary<string, int> { ["Added"] = 3 },
        });

        var model = AuditChangeDetails.TryParse(json);

        model!.Op.Should().Be("Bulk");
        model.Counts["ShiftAssignment"]["Added"].Should().Be(3);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("plain text")]
    [InlineData("42")]
    [InlineData("[1,2]")]
    [InlineData("\"x\"")]
    [InlineData("{\"op\":\"Modified\"}")]
    [InlineData("{\"v\":2,\"op\":\"Modified\"}")]
    [InlineData("{not json")]
    public void Reader_NeverThrows_AndReturnsNullForLegacyOrForeignText(string? details)
    {
        var act = () => AuditChangeDetails.TryParse(details);

        act.Should().NotThrow();
        AuditChangeDetails.TryParse(details).Should().BeNull();
    }

    [Fact]
    public void Reader_AcceptsAVersionOneObjectWithoutBeforeOrAfter()
    {
        var model = AuditChangeDetails.TryParse("{\"v\":1,\"op\":\"Added\"}");

        model.Should().NotBeNull();
        model!.Before.Should().BeEmpty();
        model.After.Should().BeEmpty();
    }

    [Fact]
    public void UnnamedLabel_IsHashAndIdAndNeverSaysDeleted()
    {
        AuditText.Unnamed(31).Should().Be("#31");
        AuditText.Entity(31, null).Should().Be("#31 (deleted)", "the existing form is untouched: it really means 'we could not load a name'");
    }
}
