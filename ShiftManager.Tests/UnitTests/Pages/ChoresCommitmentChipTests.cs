using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.ViewComponents;
using System.Security.Claims;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// The assigner must see, on a person's Chores cell, the shifts that person already works — by name and
/// time — and a HOME shift must not appear twice (it already has its own chip).
/// </summary>
public sealed class ChoresCommitmentChipTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private AppDbContext _db = null!;
    private static readonly DateOnly D = new(2026, 10, 7);

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        await _connection.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private ChoresModel BuildModel()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var model = new ChoresModel(
            db: _db,
            choreService: Mock.Of<IChoreService>(),
            choreTypeService: Mock.Of<IChoreTypeService>(),
            choreCategoryService: new ChoreCategoryService(_db),
            grantService: Mock.Of<IGrantService>(),
            companyContext: Mock.Of<ICompanyContext>(),
            localizer: localizer.Object,
            logger: NullLogger<ChoresModel>.Instance,
            textEntryService: Mock.Of<ICalendarTextEntryService>(),
            calendarService: Mock.Of<IShiftCalendarService>(),
            justiceService: Mock.Of<IJusticeService>(),
            draftChoreService: Mock.Of<IDraftChoreService>(),
            draftLifecycle: Mock.Of<IDraftLifecycle>());
        model.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "99") }, "test"))
            }
        };
        model.StartDate = D;
        model.EndDate = D;
        return model;
    }

    private async Task<List<ExcelCalendarAssignment>> CellChipsAsync(FyiOverlayData overlay)
    {
        _db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "Area", DisplayName = "Area" });
        _db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "Mol", Type = MoleculeType.Workforce });
        _db.Companies.Add(new Company { Id = 1, MoleculeId = 1, Name = "Co", DisplayName = "Co" });
        await _db.SaveChangesAsync();
        _db.Users.Add(new AppUser { Id = 1, Email = "a@test.com", DisplayName = "UserA", CompanyId = 1, IsActive = true,
                                    AccountType = AccountType.Standard, Role = UserRole.Employee, DoesChores = true });
        await _db.SaveChangesAsync();

        var users = new List<AppUser> { new() { Id = 1, DisplayName = "UserA", CompanyId = 1 } };
        var overlays = new Dictionary<(int UserId, DateOnly Date), FyiOverlayData> { [(1, D)] = overlay };

        var (rows, _) = await BuildModel().BuildChoreCategoryGroupedRowsAsync(
            users, 1, new List<Chore>(), overlays,
            new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>>(),
            new Dictionary<(int UserId, DateOnly Date), string>(),
            new Dictionary<(int UserId, DateOnly Date), List<ChoresModel.HomeShiftItem>>(),
            isHebrew: false);

        return rows.Single(r => r.Id == "user-1").Cells[D].Assignments;
    }

    private static FyiOverlayData Overlay(params OverlayShiftItem[] shifts) =>
        new(false, new List<FyiOverlayItem>(), new List<FyiOverlayItem>(),
            shifts.Select(s => s.Name).ToList(), null, shifts.ToList());

    [Fact]
    public async Task AShiftOnTheDay_AppearsAsAReadOnlyCommitmentChip_WithItsTimes()
    {
        var chips = await CellChipsAsync(Overlay(new OverlayShiftItem("party shift", "20:00", "02:00", false)));

        var chip = chips.Should().ContainSingle(c => c.IsCommitment).Subject;
        chip.Name.Should().Be("party shift");
        chip.SubLabel.Should().Be("20:00–02:00");
        chip.Id.Should().Be(0, "Id 0 means no × — commitments are shown, not edited, here");
        chip.Role.Should().BeNull("a non-color Role would be emitted as a bogus --_role-color");
    }

    [Fact]
    public async Task AHomeShift_IsNotDuplicatedAsACommitmentChip()
    {
        var chips = await CellChipsAsync(Overlay(new OverlayShiftItem("Home", "00:00", "23:59", true)));

        chips.Should().NotContain(c => c.IsCommitment);
    }

    [Fact]
    public async Task NoShifts_MeansNoCommitmentChips()
    {
        var chips = await CellChipsAsync(Overlay());

        chips.Should().BeEmpty();
    }
}
