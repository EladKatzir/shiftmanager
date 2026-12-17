using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Helpers;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Tests.UnitTests.Services.Justice;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B5, plan 10 sections 9.2 / 7.7 (the "+10 new" of the export guards): the CSV of each tab carries the SAME exact figures as the table
/// (R12) for the hand-computed golden data G2a, G3 (both bases), G4 (compare), G5 and G6 - written down from the plan, never adjusted to the
/// code. Numbers: invariant culture, "." decimals, plain "-" for negatives (no U+2212, no "+"), "%" as a bare number, an empty cell where the page
/// shows an em dash, Flag Over / Under / empty. Text cells are quoted (CsvSafe). The page model under test is the real one over real SQLite.
/// </summary>
public sealed class AnalyticsCsvGoldenTests : IDisposable
{
    private readonly AnalyticsPageKit _kit = new();

    public void Dispose() => _kit.Dispose();

    // ---- helpers -------------------------------------------------------------------------------------------------------

    private static string Line(string[] lines, string startsWith)
        => lines.Single(l => l.StartsWith(startsWith, StringComparison.Ordinal));

    private async Task<(FileContentResult File, string[] Lines)> CsvAsync(string query)
    {
        var result = await _kit.RealModel(query).OnGetExportCsvAsync(CancellationToken.None);
        var file = result.Should().BeOfType<FileContentResult>().Subject;
        return (file, AnalyticsPageKit.CsvLines(result));
    }

    /// <summary>Molecule 1 "Golden A" with the G3 data (desks S, L, Z, HQ, test) and December 2026; the viewer may drill every desk.</summary>
    private void G3()
    {
        _kit.World.Golden3();
        _kit.Allow([1], [10, 20, 30]);
    }

    private void G2a()
    {
        var w = _kit.World;
        w.Hierarchy(1, name: "Golden A");
        w.JobType(1, "Alhut");
        w.Desk(10, "S");
        w.ShiftType(100, "MORNING", 8, 16);
        foreach (var (id, name, shifts) in new[] { (1, "Dana", 10), (2, "Ron", 6), (3, "Avi", 4), (4, "Noa", 4) })
        {
            w.User(id, 10, name);
            for (var i = 0; i < shifts; i++) w.Shift(id, 100, new DateOnly(2026, 12, 1 + i), 10);
        }
        w.Save();
        _kit.Allow([1], [10]);
    }

    // ---- per-tab columns and exact values ---------------------------------------------------------------------------------

    [Fact]
    public async Task G2a_ShiftsPeople_HasTheContractedColumns_AndTheExactFigures()
    {
        using var _ = new CultureScope("en-US");
        G2a();

        var (_, lines) = await CsvAsync("tab=shifts&mol=1&jt=1");

        lines[0].Should().Be("Justice Report");
        lines.Should().Contain("Tab,Shifts").And.Contain("Rows,People").And.Contain("Period,2026-12-01,2026-12-31");
        Line(lines, "Name,Desk,").Should().Be("Name,Desk,Total,Done,Planned,Average,Difference,Percent,Flag,Morning,Afternoon,Middle,Night,Other,Key");
        var rows = lines.SkipWhile(l => !l.StartsWith("Name,Desk,", StringComparison.Ordinal)).Skip(1).Where(l => l.Length > 0).ToArray();
        rows.Should().Equal(
            "\"Dana\",\"S\",10,10,0,6.0,4.0,67,Over,10,0,0,0,0,",
            "\"Ron\",\"S\",6,6,0,6.0,0.0,0,,6,0,0,0,0,",
            "\"Avi\",\"S\",4,4,0,6.0,-2.0,-33,Under,4,0,0,0,0,",
            "\"Noa\",\"S\",4,4,0,6.0,-2.0,-33,Under,4,0,0,0,0,");
    }

    [Fact]
    public async Task G3_ShiftsDesks_BySize_HasTheContractedColumns_AndTheExactFigures()
    {
        using var _ = new CultureScope("en-US");
        G3();

        var (_, lines) = await CsvAsync("tab=shifts&mol=1&jt=1&rows=desks");

        lines.Should().Contain("Rows,Desks").And.Contain("Basis,By size");
        Line(lines, "Desk,Eligible,").Should().Be("Desk,Eligible,Total,Done,Planned,Per person,Basis,Fair share,Difference,Percent,Flag,Morning,Afternoon,Middle,Night,Other,Locked,Key");
        Line(lines, "\"S\",").Should().Be("\"S\",7,35,30,5,5.0,By size,28.0,7.0,25,Over,20,0,0,15,0,No,\"S\"");
        Line(lines, "\"L\",").Should().Be("\"L\",20,73,60,13,3.7,By size,80.0,-7.0,-9,,50,0,0,23,0,No,\"L\"");
        var z = Line(lines, "\"Z\",").Split(',');
        z[1].Should().Be("0", "Z has people but none who do shifts");
        z[7].Should().BeEmpty("a desk nobody can staff has no fair share");
        z[8].Should().BeEmpty();
        z[9].Should().BeEmpty();
        lines.Should().NotContain(l => l.Contains("HQ", StringComparison.Ordinal) || l.Contains("Test desk", StringComparison.Ordinal));
    }

    [Fact]
    public async Task G3_ShiftsDesks_EqualShare_EveryDeskExpectsFiftyFour()
    {
        using var _ = new CultureScope("en-US");
        G3();

        var (_, lines) = await CsvAsync("tab=shifts&mol=1&jt=1&rows=desks&basis=equalshare");

        lines.Should().Contain("Basis,Equal share");
        Line(lines, "\"S\",").Should().Be("\"S\",7,35,30,5,5.0,Equal share,54.0,-19.0,-35,Under,20,0,0,15,0,No,\"S\"");
        Line(lines, "\"L\",").Should().Be("\"L\",20,73,60,13,3.7,Equal share,54.0,19.0,35,Over,50,0,0,23,0,No,\"L\"");
    }

    [Fact]
    public async Task G5_Chores_GroupAndPersonLevels_CarryRawHoursPerPersonAndTheNotCountedPerson()
    {
        using var _ = new CultureScope("en-US");
        _kit.World.Golden5(secondJobType: true);
        _kit.Allow([1], [10]);

        var (_, groups) = await CsvAsync("tab=chores&area=1");
        var (_, people) = await CsvAsync("tab=chores&area=1&cjt=1&cmol=1&cdesk=10");

        Line(groups, "Name,Kind,").Should().Be("Name,Kind,People,Hours,Done hours,Planned hours,Chores,Per person hours,Basis,Expected hours,Difference hours,Percent,Flag,Counted,Key");
        var alhut = Line(groups, "\"Alhut\",").Split(',');
        (alhut[1], alhut[2], alhut[3], alhut[4], alhut[5], alhut[6], alhut[7], alhut[8]).Should().Be(("Job type", "4", "32.0", "32.0", "0.0", "4", "8.0", "By size"),
            "E's chore is not in the group: 4 doers, 32.0 h, 4 chores (G5)");
        lines(people).Should().Contain("\"A\",Person,1,16.0,16.0,0.0,2,,,8.0,8.0,100,Over,Yes,");
        lines(people).Should().Contain("\"D\",Person,1,0.0,0.0,0.0,0,,,8.0,-8.0,-100,Under,Yes,");
        lines(people).Should().Contain("\"E\",Person,0,8.0,8.0,0.0,1,,,,,,,No,", "E holds a chore but is not a chore-doer: hours shown, expected / difference / percent empty, Counted = No");

        static string[] lines(string[] value) => value;
    }

    [Fact]
    public async Task G6_OnCall_OneRowPerVisiblePerson_IncludingTheSwitchedOffOnes()
    {
        using var _ = new CultureScope("en-US");
        using var world = new OnCallPoolTestWorld();
        SeedG6(world);
        _kit.Allow([OnCallPoolTestWorld.MoleculeA], [OnCallPoolTestWorld.DeskA1]);

        var result = await _kit.RealModelOn(world.Db, $"tab=oncall&area={OnCallPoolTestWorld.AreaId}").OnGetExportCsvAsync(CancellationToken.None);
        var lines = AnalyticsPageKit.CsvLines(result);

        Line(lines, "Duty type,Name,").Should().Be("Duty type,Name,Desk,People,Days,Done,Planned,Per person,Expected,Difference,Percent,Flag,In pool,Locked,Key");
        lines.Should().Contain("\"Hakam\",\"P10\",\"Desk A1\",1,2,1,1,,1.0,1.0,100,,Yes,No,");
        lines.Should().Contain("\"Hakam\",\"P8\",\"Desk A1\",1,0,0,0,,1.0,-1.0,-100,,Yes,No,");
        lines.Should().Contain("\"Hakam\",\"P4\",\"Desk A1\",1,1,1,0,,,,,,No,No,", "a switched-off person is listed with In pool = No and nothing expected of them");
        lines.Should().NotContain(l => l.Contains("\"P1\"", StringComparison.Ordinal) || l.Contains("\"P6\"", StringComparison.Ordinal) || l.Contains("\"P7\"", StringComparison.Ordinal),
            "people who are not in the pool and have no counted duty are not exported");
    }

    private static void SeedG6(OnCallPoolTestWorld world)
    {
        var early = OnCallPoolTestWorld.Utc(2026, 11, 25);
        var p = Enumerable.Range(1, 12).ToDictionary(i => "P" + i, i => world.User("P" + i));
        world.Duty(p["P2"], new DateOnly(2026, 12, 10), early);
        world.Duty(p["P3"], new DateOnly(2026, 12, 20), early);
        world.Duty(p["P4"], new DateOnly(2026, 12, 3), early);
        world.Pool(p["P4"], 0, OnCallPoolMode.Off, OnCallPoolTestWorld.Utc(2026, 12, 5));
        world.Pool(p["P5"], 0, OnCallPoolMode.Off, OnCallPoolTestWorld.Utc(2026, 12, 5));
        world.Duty(p["P5"], new DateOnly(2026, 12, 12), OnCallPoolTestWorld.Utc(2026, 12, 8));
        world.Duty(p["P6"], new DateOnly(2026, 12, 14), early, canceled: true);
        world.StagedDraft(p["P7"], new DateOnly(2026, 12, 18));
        world.Pool(p["P8"], 0, OnCallPoolMode.On, early);
        world.Duty(p["P9"], JusticeB3World.Today, early);
        world.Duty(p["P10"], JusticeB3World.Today, early);
        world.Duty(p["P10"], new DateOnly(2026, 12, 28), early);
        world.Pool(p["P11"], 0, OnCallPoolMode.Off, OnCallPoolTestWorld.Utc(2026, 12, 5));
        world.Duty(p["P11"], new DateOnly(2026, 12, 20), OnCallPoolTestWorld.Utc(2026, 12, 3));
        world.Pool(p["P12"], 0, OnCallPoolMode.Off, OnCallPoolTestWorld.Utc(2026, 12, 5));
        world.Duty(p["P12"], new DateOnly(2026, 12, 2), OnCallPoolTestWorld.Utc(2026, 12, 8));
    }

    // ---- compare ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Compare_AddsThenAndChangeRightAfterPlanned_WithTheG4Values_AndTheHeaderLine()
    {
        using var _ = new CultureScope("en-US");
        G3();
        _kit.World.GoldenThen();

        var (_, lines) = await CsvAsync("tab=shifts&mol=1&jt=1&rows=desks&cmp=prev");

        lines.Should().Contain("Compare,2026-11-01,2026-11-30");
        Line(lines, "Desk,Eligible,").Should().Be("Desk,Eligible,Total,Done,Planned,Then,Change,Then per person,Per person,Basis,Fair share,Difference,Percent,Flag,Morning,Afternoon,Middle,Night,Other,Locked,Key");
        Line(lines, "\"S\",").Should().Be("\"S\",7,35,30,5,28,7,4.0,5.0,By size,28.0,7.0,25,Over,20,0,0,15,0,No,\"S\"");
        Line(lines, "\"L\",").Should().Be("\"L\",20,73,60,13,80,-7,4.0,3.7,By size,80.0,-7.0,-9,,50,0,0,23,0,No,\"L\"");
    }

    [Fact]
    public async Task WithoutCompare_NoThenOrChangeColumnAndNoCompareLine_Exist()
    {
        using var _ = new CultureScope("en-US");
        G3();

        var (_, lines) = await CsvAsync("tab=shifts&mol=1&jt=1&rows=desks");

        lines.Should().NotContain(l => l.StartsWith("Compare,", StringComparison.Ordinal));
        Line(lines, "Desk,Eligible,").Split(',').Should().NotContain("Then").And.NotContain("Change");
    }

    // ---- plan 9.2 where the first version of the file differed (review round 1, M3) -------------------------------------------------------------

    [Fact]
    public async Task HeaderBlock_CarriesTheLevelsAverageLine_ForShiftsAndChoresToo_NotOnlyOnCall()
    {
        using var _ = new CultureScope("en-US");
        G2a();
        var (_, people) = await CsvAsync("tab=shifts&mol=1&jt=1");
        people.Should().Contain("Average,6.0", "G2a: 24 shifts over 4 people");

        using var desks = new AnalyticsPageKit();
        desks.World.Golden3();
        desks.Allow([1], [10, 20, 30]);
        var deskLines = AnalyticsPageKit.CsvLines(await desks.RealModel("tab=shifts&mol=1&jt=1&rows=desks").OnGetExportCsvAsync(CancellationToken.None));
        deskLines.Should().Contain("Average,4.0", "G3: 108 shifts over 27 eligible people (the level's per-person average, the fair share of one person)");

        using var chores = new AnalyticsPageKit();
        chores.World.Golden5(secondJobType: true);
        chores.Allow([1], [10]);
        var groups = AnalyticsPageKit.CsvLines(await chores.RealModel("tab=chores&area=1").OnGetExportCsvAsync(CancellationToken.None));
        var personLevel = AnalyticsPageKit.CsvLines(await chores.RealModel("tab=chores&area=1&cjt=1&cmol=1&cdesk=10").OnGetExportCsvAsync(CancellationToken.None));
        groups.Should().Contain(l => l.StartsWith("Average,", StringComparison.Ordinal), "the group level has its per-person average in the header block");
        personLevel.Should().Contain("Average,8.0", "G5: 32 hours over 4 chore-doers");
        personLevel.TakeWhile(l => l.Length > 0).Should().Contain(l => l.StartsWith("Average,", StringComparison.Ordinal), "it sits in the header block, above the blank line");
    }

    [Fact]
    public async Task Chores_CompareColumns_AreNamedThenChangeAndThenPerPerson()
    {
        using var _ = new CultureScope("en-US");
        _kit.World.Golden5(secondJobType: true);
        _kit.Allow([1], [10]);

        var (_, groups) = await CsvAsync("tab=chores&area=1&cmp=prev");
        var (_, people) = await CsvAsync("tab=chores&area=1&cjt=1&cmol=1&cdesk=10&cmp=prev");

        Line(groups, "Name,Kind,").Should().Be("Name,Kind,People,Hours,Done hours,Planned hours,Then,Change,Then per person,Chores,Per person hours,Basis,Expected hours,Difference hours,Percent,Flag,Counted,Key");
        Line(people, "Name,Kind,").Should().Be("Name,Kind,People,Hours,Done hours,Planned hours,Then,Change,Chores,Per person hours,Basis,Expected hours,Difference hours,Percent,Flag,Counted,Key",
            "a person row has no per-person figure, so no Then per person either");
    }

    [Fact]
    public async Task OnCall_CompareColumns_AddThenPerPerson_FilledOnALockedMoleculeRow_AndEmptyOnAPersonRow()
    {
        using var _ = new CultureScope("en-US");
        using var world = new OnCallPoolTestWorld();
        var anna = world.User("Anna Visible");
        var ben = world.User("Ben Hidden", OnCallPoolTestWorld.DeskB1);
        var cara = world.User("Cara Hidden", OnCallPoolTestWorld.DeskB1);
        foreach (var person in new[] { anna, ben, cara }) world.Duty(person, new DateOnly(2026, 12, 2), OnCallPoolTestWorld.Utc(2026, 11, 20));
        world.Db.Users.Add(new AppUser { Id = AnalyticsPageKit.ViewerId, CompanyId = OnCallPoolTestWorld.DeskC1, Email = "viewer@test.local", DisplayName = "Viewer", IsActive = true });
        world.Db.SaveChanges();
        _kit.Allow([OnCallPoolTestWorld.MoleculeA], [OnCallPoolTestWorld.DeskA1, OnCallPoolTestWorld.DeskA2]);

        var lines = AnalyticsPageKit.CsvLines(await _kit.RealModelOn(world.Db, $"tab=oncall&area={OnCallPoolTestWorld.AreaId}&cmp=prev").OnGetExportCsvAsync(CancellationToken.None));

        var header = Line(lines, "Duty type,Name,");
        header.Should().Be("Duty type,Name,Desk,People,Days,Done,Planned,Then,Change,Then per person,Per person,Expected,Difference,Percent,Flag,In pool,Locked,Key");
        var columns = header.Split(',');
        var thenPerPerson = Array.IndexOf(columns, "Then per person");
        var annaRow = lines.Single(l => l.Contains("Anna Visible", StringComparison.Ordinal)).Split(',');
        var lockedRow = lines.Single(l => l.Contains("Mol B", StringComparison.Ordinal)).Split(',');
        annaRow.Should().HaveCount(columns.Length);
        lockedRow.Should().HaveCount(columns.Length);
        annaRow[thenPerPerson].Should().BeEmpty("a person row has no per-person figure");
        lockedRow[thenPerPerson].Should().NotBeEmpty("the locked molecule row is a group row: its people (2) had no duty in the compared month, 0.0 each");
    }

    // ---- file name, BOM ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheFileName_CarriesTheTabTheRowsModeThePeriodTheBasisAndTheCompareMarker()
    {
        G3();
        _kit.World.GoldenThen();

        var (desksCompare, _) = await CsvAsync("tab=shifts&mol=1&jt=1&rows=desks&basis=equalshare&cmp=prev");
        var (people, _) = await CsvAsync("tab=shifts&mol=1&jt=1&basis=equalshare");

        desksCompare.FileDownloadName.Should().Be("Justice_Shifts_Desks_20261201_20261231_EqualShare_vs_20261101_20261130.csv");
        people.FileDownloadName.Should().Be("Justice_Shifts_20261201_20261231.csv", "a person table has no basis in its name");
    }

    [Fact]
    public async Task TheFile_StartsWithAUtf8Bom_ForHebrewExcel()
    {
        G3();

        var (file, _) = await CsvAsync("tab=shifts&mol=1&jt=1");

        file.FileContents.Take(3).Should().Equal(0xEF, 0xBB, 0xBF);
        file.ContentType.Should().StartWith("text/csv");
    }

    // ---- culture ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task UnderAFrenchCulture_TheDesksCsvKeepsDotDecimalsAsciiMinusAndQuotesANameWithAComma()
    {
        using var _ = new CultureScope("fr-FR");
        G3();
        var s = _kit.World.Seed.Companies.Single(c => c.Id == 10);
        s.Name = "S, North";
        s.DisplayName = "S, North";
        _kit.World.Save();

        var (_, equal) = await CsvAsync("tab=shifts&mol=1&jt=1&rows=desks&basis=equalshare");
        var (_, bySize) = await CsvAsync("tab=shifts&mol=1&jt=1&rows=desks");

        Line(equal, "\"S, North\",").Should().Be("\"S, North\",7,35,30,5,5.0,Equal share,54.0,-19.0,-35,Under,20,0,0,15,0,No,\"S, North\"", "one cell for the whole name, '.' decimals, '-' for the negative");
        Line(bySize, "\"S, North\",").Should().Contain(",5.0,By size,28.0,7.0,25,Over,");
        string.Concat(equal).Should().NotContain("−").And.NotContain("-0.0");
    }

    [Fact]
    public async Task UnderAFrenchCulture_TheChoresCsvKeepsDotDecimals_AndQuotesAPersonNameWithAComma()
    {
        using var _ = new CultureScope("fr-FR");
        _kit.World.Golden5(secondJobType: true);
        _kit.World.Seed.Users.Single(u => u.Id == 501).DisplayName = "Cohen, Dana";
        _kit.World.Save();
        _kit.Allow([1], [10]);

        var (_, people) = await CsvAsync("tab=chores&area=1&cjt=1&cmol=1&cdesk=10");

        people.Should().Contain("\"Cohen, Dana\",Person,1,16.0,16.0,0.0,2,,,8.0,8.0,100,Over,Yes,");
        string.Concat(people).Should().NotContain("16,0").And.NotContain("−");
    }
}
