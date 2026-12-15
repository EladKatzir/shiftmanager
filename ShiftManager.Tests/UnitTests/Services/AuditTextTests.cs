using System.Globalization;
using FluentAssertions;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-22 (O9a): one way to write a reference to a person, a shift type, a shift instance or a desk into an audit
/// description: <c>"{name} ({id})"</c>, or <c>"#{id} (deleted)"</c> when the thing no longer exists. Pure functions of what the
/// call site already loaded; never a query, never culture-dependent.
/// </summary>
public sealed class AuditTextTests
{
    [Fact]
    public void Person_IsNameThenId()
    {
        AuditText.Person(618, "טליה קניאל").Should().Be("טליה קניאל (618)");
        AuditText.Person(1, "Bob").Should().Be("Bob (1)");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void Person_WithoutAName_IsMarkedDeleted(string? name)
    {
        AuditText.Person(618, name).Should().Be("#618 (deleted)");
    }

    [Fact]
    public void Person_TrimsTheName_AndFlattensLineBreaks()
    {
        AuditText.Person(5, "  Bob  ").Should().Be("Bob (5)");
        AuditText.Person(5, "Bob\r\nSmith").Should().Be("Bob Smith (5)", "a line break in a display name must not break the one-line description");
        AuditText.Person(5, "Bob\tSmith").Should().Be("Bob Smith (5)");
    }

    [Fact]
    public void ShiftType_IsNameThenId()
    {
        AuditText.ShiftType(9, "אחמש בוקר").Should().Be("אחמש בוקר (9)");
        AuditText.ShiftType(9, null).Should().Be("#9 (deleted)");
        AuditText.ShiftType(9, " ").Should().Be("#9 (deleted)");
    }

    [Fact]
    public void Desk_IsNameThenId()
    {
        AuditText.Desk(3, "דסק צפון").Should().Be("דסק צפון (3)");
        AuditText.Desk(3, null).Should().Be("#3 (deleted)");
    }

    [Fact]
    public void Molecule_ChoreType_RoleTemplate_AndGrantType_AreNameThenId_OrMarkedDeleted()
    {
        AuditText.Molecule(4, "North").Should().Be("North (4)");
        AuditText.Molecule(4, "").Should().Be("#4 (deleted)");
        AuditText.ChoreType(7, "Kitchen").Should().Be("Kitchen (7)");
        AuditText.ChoreType(7, null).Should().Be("#7 (deleted)");
        AuditText.RoleTemplate(5, "BRDirector").Should().Be("BRDirector (5)");
        AuditText.RoleTemplate(5, null).Should().Be("#5 (deleted)");
        AuditText.GrantType(12, "EditChoreTypes").Should().Be("EditChoreTypes (12)");
        AuditText.GrantType(12, " ").Should().Be("#12 (deleted)");
    }

    [Fact]
    public void Instance_IsShiftNameDateThenId()
    {
        AuditText.Instance(121, "אחמש בוקר", new DateOnly(2026, 12, 15)).Should().Be("אחמש בוקר 2026-12-15 (121)");
    }

    [Fact]
    public void Instance_WithoutADate_LeavesTheDateOut()
    {
        AuditText.Instance(121, "אחמש בוקר", null).Should().Be("אחמש בוקר (121)");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Instance_WithoutAShiftName_IsMarkedDeleted(string? name)
    {
        AuditText.Instance(121, name, new DateOnly(2026, 12, 15)).Should().Be("#121 (deleted)");
        AuditText.Instance(121, name, null).Should().Be("#121 (deleted)");
    }

    [Fact]
    public void TheDate_IsAlwaysGregorianIsoWhateverTheCurrentCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            // th-TH formats years in the Buddhist calendar (2569); the audit text must not follow the thread's culture.
            CultureInfo culture;
            try { culture = new CultureInfo("th-TH"); }
            catch (CultureNotFoundException) { culture = new CultureInfo("he-IL"); }
            CultureInfo.CurrentCulture = culture;

            AuditText.Instance(7, "Shift", new DateOnly(2026, 1, 5)).Should().Be("Shift 2026-01-05 (7)");
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
