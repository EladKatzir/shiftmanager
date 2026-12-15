using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Helpers;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin;
using ShiftManager.Resources;
using ShiftManager.Services;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-14 fix round 1. Two guards of the Analytics export and its labels:
///
/// <para><b>M-2 (CSV formula guard).</b> A desk or molecule name is user-entered text and lands in the export's <c>Name</c> and
/// <c>Key</c> cells. A cell that starts with <c>= + - @</c>, a tab or a carriage return is executed as a formula by a spreadsheet, so
/// <see cref="AnalyticsModel.CsvText"/> prefixes such a value with a quote (OWASP CSV injection), doubles embedded quotes and wraps
/// the cell. The helper was moved verbatim in PT-12a and then also covers <c>Key</c>; nothing pinned it.</para>
///
/// <para><b>M-5 (desk label fallback).</b> <see cref="Company.ResolveLocalizedName"/> answers <c>DisplayName ?? Name</c>, so a desk whose
/// <c>DisplayName</c> is an empty string (not null) resolves to "". The Analytics rows and options fell to a placeholder
/// ("Company #id", "#id") instead of the desk's <c>Name</c>; a blank <c>DisplayName</c> now falls back to <c>Name</c>, the placeholder
/// is only for a desk with no name at all.</para>
///
/// The real <see cref="AnalyticsModel"/> over real SQLite and the real <see cref="JusticeService"/>.
/// </summary>
public sealed class AnalyticsExportGuardsTests : IDisposable
{
    private const string FormulaName = "=HYPERLINK(\"http://example.test\")";
    private const int UserId = 7;
    private const int MoleculeId = 1;
    private const int FormulaDeskId = 1;
    private const int BlankDisplayNameDeskId = 2;   // Name "Beta", DisplayName "" (empty string), no NameHe

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;

    public AnalyticsExportGuardsTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        _db.Areas.Add(new Area { Id = 1, ProjectId = 0, Name = "190", DisplayName = "190" });
        _db.Molecules.Add(new Molecule { Id = MoleculeId, AreaId = 1, Name = "Oren", DisplayName = "Oren" });
        _db.Companies.AddRange(
            new Company { Id = FormulaDeskId, MoleculeId = MoleculeId, Name = FormulaName },
            new Company { Id = BlankDisplayNameDeskId, MoleculeId = MoleculeId, Name = "Beta", DisplayName = "" });
        _db.Users.AddRange(
            new AppUser { Id = 101, Email = "a@formula.test", DisplayName = "Talia", CompanyId = FormulaDeskId, IsActive = true, Role = UserRole.Employee },
            new AppUser { Id = 102, Email = "b@beta.test", DisplayName = "Noa", CompanyId = BlankDisplayNameDeskId, IsActive = true, Role = UserRole.Employee });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private AnalyticsModel BuildModel(JusticeLevel level = JusticeLevel.CompaniesInMolecule, int? scopeId = MoleculeId)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.GetAccessibleCompanyIdsForGrantAsync(UserId, "ViewJusticeTable")).ReturnsAsync(new List<int> { FormulaDeskId, BlankDisplayNameDeskId });
        grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(UserId, "ViewJusticeTable")).ReturnsAsync(new List<int> { MoleculeId });
        grants.Setup(g => g.GetAccessibleAreaIdsForGrantAsync(UserId, "ViewJusticeTable")).ReturnsAsync(new List<int> { 1 });

        var justice = new JusticeService(_db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(), Mock.Of<IOnDutyService>());
        var model = new AnalyticsModel(Mock.Of<IStringLocalizer<SharedResources>>(), justice, grants.Object, _db, NullLogger<AnalyticsModel>.Instance)
        {
            Level = level,
            ScopeId = scopeId,
            WorkType = JusticeWorkType.Chore,
            PeriodStart = new DateOnly(2026, 5, 1),
            PeriodEnd = new DateOnly(2026, 5, 31),
        };
        model.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, UserId.ToString()) }, "test"))
            }
        };
        return model;
    }

    // ----- M-2: the CSV formula guard ----------------------------------------------------------------

    [Theory]
    [InlineData("=SUM(1+1)", "\"'=SUM(1+1)\"")]
    [InlineData("+1", "\"'+1\"")]
    [InlineData("-1", "\"'-1\"")]
    [InlineData("@x", "\"'@x\"")]
    [InlineData("\tx", "\"'\tx\"")]
    [InlineData("\rx", "\"'\rx\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("מחנות", "\"מחנות\"")]
    [InlineData("Camps", "\"Camps\"")]
    [InlineData("a=b", "\"a=b\"")]
    public void CsvText_NeutralisesALeadingFormulaCharacter_DoublesQuotes_AndWrapsTheCell(string raw, string expected)
    {
        AnalyticsModel.CsvText(raw).Should().Be(expected);
    }

    [Fact]
    public async Task Export_GuardsBothTheNameCellAndTheKeyCell_OfAFormulaNamedDesk()
    {
        using var _ = new CultureScope("en-US");
        var model = BuildModel();

        var result = await model.OnGetExportCsvAsync(CancellationToken.None);

        var file = result.Should().BeOfType<FileContentResult>().Subject;
        var text = Encoding.UTF8.GetString(file.FileContents).TrimStart('﻿');
        var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        var headerIndex = Array.FindIndex(lines, l => l.StartsWith("Name,", StringComparison.Ordinal));
        var formulaRow = lines.Skip(headerIndex + 1).Single(l => l.Contains("HYPERLINK", StringComparison.Ordinal));

        const string guarded = "\"'=HYPERLINK(\"\"http://example.test\"\")\"";
        formulaRow.Should().StartWith(guarded + ",", "the Name cell starts with a quote prefix, not with '='");
        formulaRow.Should().Contain("," + guarded + ",", "the Key cell (the English slug) is guarded the same way");
        lines.Skip(headerIndex + 1).Should().NotContain(l => l.StartsWith("\"=", StringComparison.Ordinal) || l.Contains(",\"=", StringComparison.Ordinal),
            "no cell of the export starts with an unguarded formula character");
    }

    // ----- M-5: a blank DisplayName falls back to the desk's Name -------------------------------------

    private JusticeService Service() => new(_db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(), Mock.Of<IOnDutyService>());

    private static JusticeQuery Query(JusticeLevel level, JusticeScope scope, int scopeId) => new(
        Scope: scope, ScopeId: scopeId, PeriodStart: new DateOnly(2026, 5, 1), PeriodEnd: new DateOnly(2026, 5, 31),
        WorkType: JusticeWorkType.Chore, ExcludeExemptShifts: false, Level: level);

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task JusticeRow_OfADeskWithABlankDisplayName_IsLabelledByItsName(string culture)
    {
        using var _ = new CultureScope(culture);

        var view = await Service().GetJusticeViewAsync(Query(JusticeLevel.CompaniesInMolecule, JusticeScope.Molecule, MoleculeId));

        view.Rows.Select(r => r.Name).Should().Contain("Beta", "a blank DisplayName is not a label; the desk's Name is");
        view.Rows.Select(r => r.Name).Should().NotContain(n => n.StartsWith("Company #", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task ScopeOptions_OfADeskWithABlankDisplayName_AreLabelledByItsName(string culture)
    {
        using var _ = new CultureScope(culture);
        var model = BuildModel();
        await model.OnGetAsync(CancellationToken.None);

        model.CompanyOptions.Select(o => o.Name).Should().Contain("Beta");
        model.CompanyOptions.Select(o => o.Name).Should().NotContain(n => n.StartsWith("#", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UsersInMolecule_GroupTag_OfADeskWithABlankDisplayName_IsItsName()
    {
        using var _ = new CultureScope("en-US");

        var view = await Service().GetJusticeViewAsync(Query(JusticeLevel.UsersInMolecule, JusticeScope.Molecule, MoleculeId));

        view.Rows.Single(r => r.Name == "Noa").GroupLabel.Should().Be("Beta");
    }
}
