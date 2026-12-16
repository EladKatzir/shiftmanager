using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// The URL tokens of the Justice tabs (plan §4.1 / §5.1): <c>period=week|2weeks|month|custom</c>,
/// <c>cmp=prev|month|custom</c>, <c>basis=bysize|equalshare</c>, <c>rows=people|desks</c>,
/// <c>tab=shifts|chores|oncall</c>. Parsing is case-insensitive; an unknown value falls back to the default of its
/// family (never an exception, never an enum name or a number parsed by accident).
/// </summary>
public class FairnessTokensTests
{
    [Theory]
    [InlineData("week", FairnessPeriodKind.Week)]
    [InlineData("2weeks", FairnessPeriodKind.TwoWeeks)]    // not an enum name: why the map exists
    [InlineData("month", FairnessPeriodKind.Month)]
    [InlineData("custom", FairnessPeriodKind.Custom)]
    public void Period_ParsesAndWritesTheToken(string token, FairnessPeriodKind kind)
    {
        FairnessTokens.ParsePeriod(token).Should().Be(kind);
        FairnessTokens.Token(kind).Should().Be(token);
    }

    [Theory]
    [InlineData("prev", FairnessCompareKind.Previous)]    // not an enum name
    [InlineData("month", FairnessCompareKind.MonthEarlier)]
    [InlineData("custom", FairnessCompareKind.Custom)]
    public void Compare_ParsesAndWritesTheToken(string token, FairnessCompareKind kind)
    {
        FairnessTokens.ParseCompare(token).Should().Be(kind);
        FairnessTokens.Token(kind).Should().Be(token);
    }

    [Theory]
    [InlineData("bysize", "BySize", FairnessBasis.BySize)]
    [InlineData("equalshare", "EqualShare", FairnessBasis.EqualShare)]
    public void Basis_ParsesTheTokenAndTheOldEnumNames(string token, string legacy, FairnessBasis basis)
    {
        // Old /Admin/Analytics?basis=BySize|EqualShare links keep working.
        FairnessTokens.ParseBasis(token).Should().Be(basis);
        FairnessTokens.ParseBasis(legacy).Should().Be(basis);
        FairnessTokens.Token(basis).Should().Be(token);
    }

    [Fact]
    public void RowsAndTab_ParseAndWriteTheirTokens()
    {
        FairnessTokens.ParseRows("people").Should().Be(FairnessRowsMode.People);
        FairnessTokens.ParseRows("desks").Should().Be(FairnessRowsMode.Desks);
        FairnessTokens.Token(FairnessRowsMode.Desks).Should().Be("desks");
        FairnessTokens.Token(FairnessRowsMode.People).Should().Be("people");

        FairnessTokens.ParseTab("shifts").Should().Be(FairnessTab.Shifts);
        FairnessTokens.ParseTab("chores").Should().Be(FairnessTab.Chores);
        FairnessTokens.ParseTab("oncall").Should().Be(FairnessTab.OnCall);
        FairnessTokens.Token(FairnessTab.Shifts).Should().Be("shifts");
        FairnessTokens.Token(FairnessTab.Chores).Should().Be("chores");
        FairnessTokens.Token(FairnessTab.OnCall).Should().Be("oncall");
    }

    [Fact]
    public void UnknownOrEmpty_GivesTheDefaultOfEveryFamily()
    {
        // period / cmp: "absent" (null) lets FairnessPeriods apply its own rules; basis / rows / tab have a real default.
        foreach (var junk in new string?[] { null, "", " ", "7", "x", "Weeks", "0", "1", "-1", "2" })
        {
            FairnessTokens.ParsePeriod(junk).Should().BeNull($"period '{junk}'");
            FairnessTokens.ParseCompare(junk).Should().BeNull($"cmp '{junk}'");
            FairnessTokens.ParseBasis(junk).Should().Be(FairnessBasis.BySize, $"basis '{junk}'");
            FairnessTokens.ParseRows(junk).Should().Be(FairnessRowsMode.People, $"rows '{junk}'");
            FairnessTokens.ParseTab(junk).Should().Be(FairnessTab.Shifts, $"tab '{junk}'");
        }
        // "1" must NOT sneak in as the numeric value of EqualShare / Chores / Desks.
        FairnessTokens.ParseBasis("1").Should().Be(FairnessBasis.BySize);
        FairnessTokens.ParseRows("1").Should().Be(FairnessRowsMode.People);
        FairnessTokens.ParseTab("2").Should().Be(FairnessTab.Shifts);
    }

    [Fact]
    public void Parsing_IsCaseInsensitive()
    {
        FairnessTokens.ParsePeriod("WEEK").Should().Be(FairnessPeriodKind.Week);
        FairnessTokens.ParsePeriod("2Weeks").Should().Be(FairnessPeriodKind.TwoWeeks);
        FairnessTokens.ParseCompare("PREV").Should().Be(FairnessCompareKind.Previous);
        FairnessTokens.ParseCompare("Month").Should().Be(FairnessCompareKind.MonthEarlier);
        FairnessTokens.ParseBasis("BYSIZE").Should().Be(FairnessBasis.BySize);
        FairnessTokens.ParseBasis("equalSHARE").Should().Be(FairnessBasis.EqualShare);
        FairnessTokens.ParseRows("Desks").Should().Be(FairnessRowsMode.Desks);
        FairnessTokens.ParseTab("OnCall").Should().Be(FairnessTab.OnCall);
        FairnessTokens.ParseTab("ONCALL").Should().Be(FairnessTab.OnCall);
    }
}
