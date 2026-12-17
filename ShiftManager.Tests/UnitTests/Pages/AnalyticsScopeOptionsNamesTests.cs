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
/// PT-12a (O4b, same page, different code): <c>/Admin/Analytics</c>'s scope dropdowns and its CSV used the English slug of the
/// desk / molecule / area, so after the table itself was fixed the dropdown would still read English in Hebrew. The options carry the
/// displayed name (a desk: <see cref="Company.ResolveLocalizedName"/>; a molecule or area: <c>DisplayName</c> else <c>Name</c>) and
/// are sorted by it in the viewer's culture; the CSV's "Name" column holds the displayed name and a trailing <c>Key</c> column holds
/// the English slug (Q18 = A; existing columns keep their position).
///
/// The real <see cref="AnalyticsModel"/> over real SQLite and the real <see cref="JusticeService"/>; only the grant lookups are
/// stubbed (everything is accessible).
/// </summary>
public sealed class AnalyticsScopeOptionsNamesTests : IDisposable
{
    // Slug order (Alpha, Beta) is the REVERSE of the Hebrew order (אב, תל): a sort by the slug would show in a Hebrew list.
    private const int AlphaId = 1;   // Name "Alpha", NameHe "תל"
    private const int BetaId = 2;    // Name "Beta",  NameHe "אב"
    private const int MoleculeA = 1; // "Zed" / "אורן"
    private const int MoleculeB = 2; // "Amy" / "תבור"   (slug order Amy, Zed; Hebrew order אורן, תבור)
    private const int AreaId = 1;    // "190" / "אזור 190"
    private const int UserId = 7;

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;

    public AnalyticsScopeOptionsNamesTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        _db.Areas.Add(new Area { Id = AreaId, ProjectId = 0, Name = "190", DisplayName = "אזור 190" });
        _db.Molecules.AddRange(
            new Molecule { Id = MoleculeA, AreaId = AreaId, Name = "Zed", DisplayName = "אורן" },
            new Molecule { Id = MoleculeB, AreaId = AreaId, Name = "Amy", DisplayName = "תבור" });
        _db.Companies.AddRange(
            new Company { Id = AlphaId, MoleculeId = MoleculeA, Name = "Alpha", NameHe = "תל" },
            new Company { Id = BetaId, MoleculeId = MoleculeA, Name = "Beta", NameHe = "אב" });
        _db.Users.AddRange(
            new AppUser { Id = 101, Email = "a@alpha.test", DisplayName = "Talia", CompanyId = AlphaId, IsActive = true, Role = UserRole.Employee },
            new AppUser { Id = 102, Email = "b@beta.test", DisplayName = "Noa", CompanyId = BetaId, IsActive = true, Role = UserRole.Employee });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private AnalyticsModel BuildModel(string tab, int? molecule, int? area = null, int? cjt = null, int? cmol = null)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.GetAccessibleCompanyIdsForGrantAsync(UserId, "ViewJusticeTable")).ReturnsAsync(new List<int> { AlphaId, BetaId });
        grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(UserId, "ViewJusticeTable")).ReturnsAsync(new List<int> { MoleculeA, MoleculeB });
        grants.Setup(g => g.GetAccessibleAreaIdsForGrantAsync(UserId, "ViewJusticeTable")).ReturnsAsync(new List<int> { AreaId });

        var justice = new JusticeService(_db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(), Mock.Of<IOnDutyService>());
        var model = new AnalyticsModel(Mock.Of<IStringLocalizer<SharedResources>>(), justice, grants.Object, _db, NullLogger<AnalyticsModel>.Instance)
        {
            Tab = tab,
            Mol = molecule,
            Area = area,
            Cjt = cjt,
            Cmol = cmol,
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

    [Fact]
    public async Task ScopeOptions_AreTheDisplayedNames_SortedByThem_InHebrewUi()
    {
        using var _ = new CultureScope("he-IL");
        var model = BuildModel("shifts", MoleculeA);

        var result = await model.OnGetAsync(CancellationToken.None);

        result.Should().BeOfType<PageResult>();
        model.CompanyOptions.Select(o => o.Name).Should().Equal(new[] { "אב", "תל" }, "desks show NameHe in Hebrew and sort by it (the slug order would be Alpha, Beta)");
        model.MoleculeOptions.Select(o => o.Name).Should().Equal(new[] { "אורן", "תבור" }, "molecules show DisplayName and sort by it (the slug order would be Amy, Zed)");
        model.AreaOptions.Select(o => o.Name).Should().Equal(new[] { "אזור 190" });
    }

    [Fact]
    public async Task ScopeOptions_FollowTheDisplayNameRule_InEnglishUi()
    {
        using var _ = new CultureScope("en-US");
        var model = BuildModel("shifts", MoleculeA);

        await model.OnGetAsync(CancellationToken.None);

        model.CompanyOptions.Select(o => o.Name).Should().Equal(new[] { "Alpha", "Beta" }, "outside Hebrew a desk shows DisplayName ?? Name");
        model.MoleculeOptions.Select(o => o.Name).Should().Equal(new[] { "אורן", "תבור" }, "a molecule's DisplayName is the label in every language (it has no other-language name)");
    }

    [Fact]
    public async Task Csv_NameColumnIsTheDisplayedName_AndTheLastColumnIsTheEnglishKey_OfTheChoresDeskRows()
    {
        using var _ = new CultureScope("he-IL");
        // the two desks of molecule A, both with people of no job type (key 0): the Chores desk level of the molecule
        var model = BuildModel("chores", null, area: AreaId, cjt: 0, cmol: MoleculeA);

        var result = await model.OnGetExportCsvAsync(CancellationToken.None);

        var file = result.Should().BeOfType<FileContentResult>().Subject;
        var text = Encoding.UTF8.GetString(file.FileContents).TrimStart('\uFEFF');
        var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        var headerIndex = Array.FindIndex(lines, l => l.StartsWith("Name,", StringComparison.Ordinal));
        headerIndex.Should().BeGreaterThanOrEqualTo(0);

        lines[headerIndex].Should().EndWith(",Counted,Key", "the English Key is the last column");
        var rows = lines.Skip(headerIndex + 1).Select(l => l.Split(',')).ToList();
        rows.Should().HaveCount(2);
        rows.Select(r => r[0].Trim('"')).Should().BeEquivalentTo(new[] { "תל", "אב" }, "Name is what the screen shows");
        rows.Select(r => r[^1].Trim('"')).Should().BeEquivalentTo(new[] { "Alpha", "Beta" }, "Key is the English Company.Name, quoted like Name");
    }
}
