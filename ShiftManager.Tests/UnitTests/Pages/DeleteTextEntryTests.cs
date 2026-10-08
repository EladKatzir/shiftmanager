using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using DeleteTextEntryModel = ShiftManager.Pages.Api.Calendar.DeleteTextEntryModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// DeleteTextEntry used to let ANY molecule member delete ANY note (it reused the broad note-reach check),
/// although its own error message says "only on your own row, or as a manager within your scope".
/// Rule now: the row's owner, the note's author, or an assign-tier user for the row's company.
/// Seed: row owner = 7 (company 1); author = 8 (company 1); stranger = 9 (company 1); assigner = 5 (company 1);
/// other-company row user = 10 (company 2, same molecule).
/// </summary>
public sealed class DeleteTextEntryTests
{
    private const int RowOwner = 7, Author = 8, Stranger = 9, Assigner = 5, OtherCompanyRowUser = 10;
    private static readonly DateOnly D = new(2026, 10, 9);

    private static async Task SeedAsync(AppDbContext db)
    {
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce });
        db.Companies.AddRange(
            new Company { Id = 1, Name = "A", Slug = "a", DisplayName = "A", MoleculeId = 1 },
            new Company { Id = 2, Name = "B", Slug = "b", DisplayName = "B", MoleculeId = 1 });
        db.Users.AddRange(
            new AppUser { Id = RowOwner, Email = "o@test", DisplayName = "Owner", CompanyId = 1, IsActive = true },
            new AppUser { Id = Author, Email = "a@test", DisplayName = "Author", CompanyId = 1, IsActive = true },
            new AppUser { Id = Stranger, Email = "s@test", DisplayName = "Stranger", CompanyId = 1, IsActive = true },
            new AppUser { Id = Assigner, Email = "m@test", DisplayName = "Assigner", CompanyId = 1, IsActive = true },
            new AppUser { Id = OtherCompanyRowUser, Email = "x@test", DisplayName = "OtherCompanyRow", CompanyId = 2, IsActive = true });
        await db.SaveChangesAsync();
    }

    private static async Task<int> SeedNoteAsync(
        AppDbContext db, CalendarTextEntryType type = CalendarTextEntryType.QuickEntry, int rowUserId = RowOwner)
    {
        var e = new CalendarTextEntry
        {
            UserId = rowUserId, Date = D, Text = "I'm unavailable", CompanyId = 1,
            CreatedByUserId = Author, EntryType = type
        };
        db.CalendarTextEntries.Add(e);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return e.Id;
    }

    private static DeleteTextEntryModel MakeModel(AppDbContext db, int entryId, int callerId, bool callerIsAssignerForCompany1)
        => MakeModel(db, entryId, callerId, out _, (1, callerIsAssignerForCompany1));

    // The assign check is answered only for the (companyId, result) pairs listed in assignChecks; the mock is
    // Strict, so asking about any other company throws (the endpoint then returns 500 and the test fails).
    // Whether the check is reached at all is asserted per test via the exposed mock (e.g. Verify Times.Never
    // for the owner/author short-circuit).
    private static DeleteTextEntryModel MakeModel(
        AppDbContext db, int entryId, int callerId, out Mock<IGrantService> grants,
        params (int CompanyId, bool IsAssigner)[] assignChecks)
    {
        grants = new Mock<IGrantService>(MockBehavior.Strict);
        grants.Setup(g => g.HasCalendarNotePermissionAsync(callerId)).ReturnsAsync(true);
        foreach (var (companyId, isAssigner) in assignChecks)
        {
            grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(callerId, companyId)).ReturnsAsync(isAssigner);
        }

        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));

        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, callerId.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test"))
        };
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes($"{{\"id\":{entryId}}}"));

        return new DeleteTextEntryModel(
            new CalendarTextEntryService(db),
            Mock.Of<IAuditLogService>(),
            grants.Object,
            Mock.Of<ICalendarNotificationService>(),
            db,
            NullLogger<DeleteTextEntryModel>.Instance,
            loc.Object)
        { PageContext = new PageContext { HttpContext = http } };
    }

    private static int StatusOf(IActionResult r) => ((JsonResult)r).StatusCode ?? 200;
    private static Task<int> CountAsync(AppDbContext db) => db.CalendarTextEntries.IgnoreQueryFilters().CountAsync();

    [Fact]
    public async Task TheRowOwner_CanDeleteANoteOnTheirOwnRow()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedAsync(f.Db);
        var id = await SeedNoteAsync(f.Db);

        StatusOf(await MakeModel(f.Db, id, RowOwner, out var grants).OnPostAsync()).Should().Be(200);
        (await CountAsync(f.Db)).Should().Be(0);
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task TheAuthor_CanDeleteTheirOwnNote_EvenOnSomeoneElsesRow()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedAsync(f.Db);
        var id = await SeedNoteAsync(f.Db);

        StatusOf(await MakeModel(f.Db, id, Author, out var grants).OnPostAsync()).Should().Be(200);
        (await CountAsync(f.Db)).Should().Be(0);
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task AColleagueWithoutAnAssignGrant_CannotDeleteSomeoneElsesNote()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedAsync(f.Db);
        var id = await SeedNoteAsync(f.Db);

        StatusOf(await MakeModel(f.Db, id, Stranger, false).OnPostAsync()).Should().Be(403);
        (await CountAsync(f.Db)).Should().Be(1, "the note must survive");
    }

    [Fact]
    public async Task AnAssignerForTheRowsCompany_CanDelete()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedAsync(f.Db);
        var id = await SeedNoteAsync(f.Db);

        StatusOf(await MakeModel(f.Db, id, Assigner, true).OnPostAsync()).Should().Be(200);
        (await CountAsync(f.Db)).Should().Be(0);
    }

    // The note's own CompanyId is 1 here, while its row user belongs to company 2: the assign check must be
    // asked about the ROW USER's company (2), not entry.CompanyId (1) and not the caller's company (1).
    [Fact]
    public async Task AnAssignerForTheRowUsersCompany_CanDelete_EvenWhenTheNoteCarriesAnotherCompanyId()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedAsync(f.Db);
        var id = await SeedNoteAsync(f.Db, rowUserId: OtherCompanyRowUser);

        // Granted for company 2 ONLY; the Strict mock has no setup for (Assigner, 1) and would throw.
        StatusOf(await MakeModel(f.Db, id, Assigner, out var grants, (2, true)).OnPostAsync()).Should().Be(200);
        (await CountAsync(f.Db)).Should().Be(0);
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(Assigner, 2), Times.Once);
    }

    [Fact]
    public async Task AnAssignerForOnlyTheCallersCompany_CannotDeleteANoteOnAnotherCompanysRow()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedAsync(f.Db);
        var id = await SeedNoteAsync(f.Db, rowUserId: OtherCompanyRowUser);

        // Granted for company 1 (the caller's own, and the note's own CompanyId) but explicitly NOT company 2.
        StatusOf(await MakeModel(f.Db, id, Assigner, out var grants, (1, true), (2, false)).OnPostAsync()).Should().Be(403);
        (await CountAsync(f.Db)).Should().Be(1, "the note must survive");
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(Assigner, 2), Times.Once);
    }

    [Fact]
    public async Task ANoteWhoseRowUserCannotBeFound_IsRefused_EvenForAnAssigner()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedAsync(f.Db);

        // CalendarTextEntry.UserId is a Restrict FK, so a dangling row user cannot exist while FK
        // enforcement is on; switch it off on the fixture's single connection to reach the fail-closed branch.
        await f.Db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");
        const int missingRowUser = 99;
        var id = await SeedNoteAsync(f.Db, rowUserId: missingRowUser);

        // The caller would pass the assign-tier mock for company 1, so only the null-company guard can refuse.
        StatusOf(await MakeModel(f.Db, id, Assigner, true).OnPostAsync()).Should().Be(403);
        (await CountAsync(f.Db)).Should().Be(1, "an unknown row company must deny rather than fall through");
    }

    [Fact]
    public async Task AnOverviewNote_IsStillRefusedByThisEndpoint()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedAsync(f.Db);
        var id = await SeedNoteAsync(f.Db, CalendarTextEntryType.OverviewNote);

        StatusOf(await MakeModel(f.Db, id, RowOwner, false).OnPostAsync()).Should().Be(403);
        (await CountAsync(f.Db)).Should().Be(1);
    }
}
