using System.Globalization;
using FluentAssertions;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// FND-01: the semantic identity of an annotation — <see cref="CalendarRef"/> (which calendar, and which level of it)
/// and <see cref="CellAnchor"/> (which cell). The <c>ScopeKey</c> grammar is strict: it is the storage identity
/// (UNIQUE (ScopeKey, AnchorKind, Date, TargetId), 05 §4), so one calendar must have exactly one spelling.
/// </summary>
public sealed class CalendarIdentityTests
{
    // ---- round trip ----------------------------------------------------------------------------------------------

    public static TheoryData<string, AnnotationCalendarKind, int?, int?, int?, int?, int?> ValidKeys => new()
    {
        { "shifts:1:1", AnnotationCalendarKind.Shifts, 1, 1, null, null, null },
        { "shifts:1:1:tab1", AnnotationCalendarKind.Shifts, 1, 1, null, null, 1 },
        { "shifts:6:tech", AnnotationCalendarKind.Shifts, 6, null, null, null, null },
        { "shifts:6:tech:tab5", AnnotationCalendarKind.Shifts, 6, null, null, null, 5 },
        { "shifts:12:345:tab6789", AnnotationCalendarKind.Shifts, 12, 345, null, null, 6789 },
        { "shifts:2147483647:2147483647:tab2147483647", AnnotationCalendarKind.Shifts, int.MaxValue, int.MaxValue, null, null, int.MaxValue },
        { "chores:1", AnnotationCalendarKind.Chores, 1, null, null, null, null },
        { "onduty:3", AnnotationCalendarKind.OnDuty, null, null, 3, null, null },
        { "overview:40", AnnotationCalendarKind.Overview, null, null, null, 40, null },
    };

    [Theory]
    [MemberData(nameof(ValidKeys))]
    public void TryParse_AcceptsEveryKind_AndRoundTrips(string key, AnnotationCalendarKind kind, int? moleculeId,
        int? jobTypeId, int? areaId, int? deskCompanyId, int? tabId)
    {
        CalendarRef.TryParse(key, out var calendar).Should().BeTrue();

        calendar!.Kind.Should().Be(kind);
        calendar.MoleculeId.Should().Be(moleculeId);
        calendar.JobTypeId.Should().Be(jobTypeId);
        calendar.AreaId.Should().Be(areaId);
        calendar.DeskCompanyId.Should().Be(deskCompanyId);
        calendar.TabId.Should().Be(tabId);
        calendar.ScopeKey.Should().Be(key);
        calendar.ToString().Should().Be(key);
    }

    [Fact]
    public void Factories_SpellTheCanonicalKeys()
    {
        CalendarRef.Shifts(1, 1).ScopeKey.Should().Be("shifts:1:1");
        CalendarRef.Shifts(1, 1, 2).ScopeKey.Should().Be("shifts:1:1:tab2");
        CalendarRef.Shifts(6, null).ScopeKey.Should().Be("shifts:6:tech");
        CalendarRef.Shifts(6, null, 5).ScopeKey.Should().Be("shifts:6:tech:tab5");
        CalendarRef.Chores(1).ScopeKey.Should().Be("chores:1");
        CalendarRef.OnDuty(3).ScopeKey.Should().Be("onduty:3");
        CalendarRef.Overview(40).ScopeKey.Should().Be("overview:40");
    }

    [Fact]
    public void ParsedAndFactoryMadeRefs_AreEqual()
    {
        CalendarRef.TryParse("shifts:1:1:tab1", out var parsed).Should().BeTrue();

        parsed.Should().Be(CalendarRef.Shifts(1, 1, 1));
        parsed.Should().NotBe(CalendarRef.Shifts(1, 1));
        CalendarRef.Shifts(1, 1).Should().NotBe(CalendarRef.Shifts(1, 3), "a shared shift row is a different cell per calendar");
        CalendarRef.Chores(1).Should().NotBe(CalendarRef.Shifts(1, 1));
    }

    [Theory]
    [InlineData(1, 1, null)]
    [InlineData(6, null, null)]
    public void FactoryRefs_RoundTripThroughTheirScopeKey(int moleculeId, int? jobTypeId, int? tabId)
    {
        var made = CalendarRef.Shifts(moleculeId, jobTypeId, tabId);

        CalendarRef.TryParse(made.ScopeKey, out var parsed).Should().BeTrue();
        parsed.Should().Be(made);
    }

    // ---- levels --------------------------------------------------------------------------------------------------

    [Fact]
    public void ATabScope_HasTheCalendarLevelAsItsCalendarKey()
    {
        CalendarRef.TryParse("shifts:1:1:tab2", out var tab).Should().BeTrue();

        tab!.CalendarKey.Should().Be("shifts:1:1");
        tab.CalendarLevel.Should().Be(CalendarRef.Shifts(1, 1));
        tab.CalendarLevel.TabId.Should().BeNull();
        tab.CalendarLevel.ScopeKey.Should().Be("shifts:1:1");

        CalendarRef.TryParse("shifts:6:tech:tab5", out var techTab).Should().BeTrue();
        techTab!.CalendarKey.Should().Be("shifts:6:tech");
    }

    [Theory]
    [InlineData("shifts:1:1")]
    [InlineData("shifts:6:tech")]
    [InlineData("chores:1")]
    [InlineData("onduty:1")]
    [InlineData("overview:1")]
    public void ACalendarLevelScope_IsItsOwnCalendarLevel(string key)
    {
        CalendarRef.TryParse(key, out var calendar).Should().BeTrue();

        calendar!.CalendarKey.Should().Be(key);
        calendar.CalendarLevel.Should().Be(calendar);
    }

    // ---- strict grammar ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts:1")]                 // no job-type part
    [InlineData("shifts:0:1")]               // ids start at 1
    [InlineData("shifts:1:0")]
    [InlineData("shifts:1:1:tab0")]
    [InlineData("chores:-1")]
    [InlineData("chores:0")]
    [InlineData("onduty:0")]
    [InlineData("overview:0")]
    [InlineData("overview:1:2")]             // a desk has no second part
    [InlineData("chores:1:1")]
    [InlineData("chores:1:tab1")]            // only Shifts has tabs
    [InlineData("onduty:1:tab1")]
    [InlineData("shifts:01:1")]              // one spelling per calendar: no leading zero
    [InlineData("shifts:1:01")]
    [InlineData("shifts:1:1:tab01")]
    [InlineData("shifts:1:1:tab")]
    [InlineData("shifts:1:1:tab1:tab2")]
    [InlineData("shifts:1:1:")]
    [InlineData("shifts:1:Tech")]            // case-sensitive
    [InlineData("SHIFTS:1:1")]
    [InlineData("Chores:1")]
    [InlineData("shifts:1:1:TAB1")]
    [InlineData("shifts:1:techx")]
    [InlineData("shifts:1:+1")]
    [InlineData("chores:+1")]
    [InlineData("shifts:1:1.0")]
    [InlineData("shifts:2147483648:1")]      // int overflow
    [InlineData("chores:99999999999999999999")]
    [InlineData("shifts:1:1:tab2147483648")]
    [InlineData("team:1")]                   // the mode-only key is not an annotation calendar
    [InlineData("shifts")]
    [InlineData("")]
    public void TryParse_RejectsMalformedKeys(string key)
    {
        CalendarRef.TryParse(key, out var calendar).Should().BeFalse();
        calendar.Should().BeNull();
    }

    [Theory]
    [InlineData(" shifts:1:1")]
    [InlineData("shifts:1:1 ")]
    [InlineData("shifts:1:1\n")]             // .NET '$' would match before a trailing newline
    [InlineData("shifts:1:1\r\n")]
    [InlineData("shifts: 1:1")]
    [InlineData("shifts:1 :1")]
    [InlineData("chores:\t1")]
    [InlineData("overview:1 ")]         // no-break space
    [InlineData("‏chores:1")]           // right-to-left mark
    [InlineData("   ")]
    public void TryParse_RejectsWhitespace(string key)
    {
        CalendarRef.TryParse(key, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("shifts:א:ב")]               // Hebrew letters used as numerals
    [InlineData("chores:א")]
    [InlineData("shifts:1:1:tabא")]
    [InlineData("shifts:١:1")]          // Arabic-Indic digit one — a Unicode digit that .NET's \d matches
    [InlineData("chores:۱")]            // Extended Arabic-Indic one
    [InlineData("overview:１")]          // fullwidth one
    [InlineData("shifts:1:१")]          // Devanagari one
    [InlineData("onduty:١٢")]
    public void TryParse_RejectsNonAsciiDigits(string key)
    {
        CalendarRef.TryParse(key, out _).Should().BeFalse();
    }

    [Fact]
    public void TryParse_RejectsNull()
    {
        CalendarRef.TryParse(null, out var calendar).Should().BeFalse();
        calendar.Should().BeNull();
    }

    [Fact]
    public void Factories_RefuseIdsThatHaveNoScopeKey()
    {
        FluentActions.Invoking(() => CalendarRef.Shifts(0, 1)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => CalendarRef.Shifts(1, 0)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => CalendarRef.Shifts(1, 1, 0)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => CalendarRef.Shifts(1, null, -2)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => CalendarRef.Chores(0)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => CalendarRef.OnDuty(-1)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => CalendarRef.Overview(0)).Should().Throw<ArgumentOutOfRangeException>();
    }

    // ---- anchors -------------------------------------------------------------------------------------------------

    [Fact]
    public void AnchorKey_IsScopeKeyKindDateAndTarget()
    {
        var date = new DateOnly(2026, 12, 13);

        new CellAnchor(CalendarRef.Shifts(1, 1), AnnotationAnchorKind.ShiftSlot, date, 56).AnchorKey
            .Should().Be("shifts:1:1|3|2026-12-13|56");
        new CellAnchor(CalendarRef.Shifts(1, 1, 1), AnnotationAnchorKind.ShiftSlot, date, 56).AnchorKey
            .Should().Be("shifts:1:1:tab1|3|2026-12-13|56");
        new CellAnchor(CalendarRef.Chores(1), AnnotationAnchorKind.PersonDay, date, 20).AnchorKey
            .Should().Be("chores:1|2|2026-12-13|20");
        new CellAnchor(CalendarRef.OnDuty(1), AnnotationAnchorKind.DutySlot, date, 0).AnchorKey
            .Should().Be("onduty:1|4|2026-12-13|0");
        new CellAnchor(CalendarRef.Overview(1), AnnotationAnchorKind.DateHeader, new DateOnly(2000, 1, 1), 0).AnchorKey
            .Should().Be("overview:1|1|2000-01-01|0");
    }

    [Fact]
    public void TheSameCellOnAnotherCalendarOrLevel_HasAnotherAnchorKey()
    {
        var date = new DateOnly(2026, 12, 13);
        var onAlhut = new CellAnchor(CalendarRef.Shifts(1, 1), AnnotationAnchorKind.ShiftSlot, date, 56);
        var onText = new CellAnchor(CalendarRef.Shifts(1, 3), AnnotationAnchorKind.ShiftSlot, date, 56);
        var onTab = new CellAnchor(CalendarRef.Shifts(1, 1, 1), AnnotationAnchorKind.ShiftSlot, date, 56);

        onAlhut.AnchorKey.Should().NotBe(onText.AnchorKey);
        onAlhut.AnchorKey.Should().NotBe(onTab.AnchorKey);
        onAlhut.Should().NotBe(onText);
        onAlhut.Should().Be(new CellAnchor(CalendarRef.Shifts(1, 1), AnnotationAnchorKind.ShiftSlot, date, 56));
    }

    [Theory]
    [InlineData("th-TH")]   // Buddhist calendar: the current culture would write the year 2569
    [InlineData("ar-SA")]   // Um Al-Qura calendar and Arabic digits
    [InlineData("he-IL")]
    public void Keys_IgnoreTheCurrentCulture(string cultureName)
    {
        var saved = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultureName);

            new CellAnchor(CalendarRef.Shifts(12, 345, 6789), AnnotationAnchorKind.PersonDay, new DateOnly(2026, 12, 13), 1234)
                .AnchorKey.Should().Be("shifts:12:345:tab6789|2|2026-12-13|1234");
            CalendarRef.TryParse("overview:1234", out var desk).Should().BeTrue();
            desk!.ScopeKey.Should().Be("overview:1234");
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = saved;
        }
    }
}
