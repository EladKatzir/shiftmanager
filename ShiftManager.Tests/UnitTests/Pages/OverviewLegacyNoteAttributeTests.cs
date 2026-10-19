using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-04: /Calendar/Overview is the only page that opts in to <see cref="ExcelCalendarTableViewModel.RenderNoteAttribute"/>
/// (its note editor reads the legacy note from <c>data-legacy-overview-note</c>), and only for a viewer who has the
/// editor: Overview.cshtml renders the modal and its script under <c>CanEditNotes</c> (WriteOverviewNotes). The flag is
/// set by the page model on the view model the shared <see cref="IOverviewCalendarBuilder"/> returns, so /Calendar/Team
/// — which shares that builder — is not affected (see TeamPageTests.Get_DoesNotAskForTheLegacyNoteAttribute).
/// </summary>
public sealed class OverviewLegacyNoteAttributeTests
{
    private const int CompanyId = 5;
    private const int CallerId = 99;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnGet_AsksForTheLegacyNoteAttribute_OnlyWhenTheViewerHasTheNoteEditor(bool canWriteOverviewNotes)
    {
        await using var connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { Id = CompanyId, Name = "Tzafona", DisplayName = "Tzafona", MoleculeId = 1 });
        await db.SaveChangesAsync();

        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));

        var tenantResolver = new Mock<ITenantResolver>();
        tenantResolver.Setup(t => t.GetCurrentTenantId()).Returns(CompanyId);

        var grantService = new Mock<IGrantService>();
        grantService.Setup(g => g.HasGrantAsync(CallerId, "WriteOverviewNotes")).ReturnsAsync(canWriteOverviewNotes);

        // What the shared builder hands back: a default view model, so the flag can only be true if the page set it.
        var builder = new Mock<IOverviewCalendarBuilder>();
        builder
            .Setup(b => b.BuildAsync(It.IsAny<int>(), It.IsAny<IReadOnlyList<AppUser>>(), It.IsAny<DateOnly>(),
                It.IsAny<DateOnly>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>()))
            .ReturnsAsync(new ExcelCalendarTableViewModel());

        var model = new OverviewModel(
            db: db,
            textEntryService: Mock.Of<ICalendarTextEntryService>(),
            grantService: grantService.Object,
            companyContext: Mock.Of<ICompanyContext>(),
            localizer: localizer.Object,
            companyLocalizationService: Mock.Of<ICompanyLocalizationService>(),
            tenantResolver: tenantResolver.Object,
            auditLogService: Mock.Of<IAuditLogService>(),
            notificationService: Mock.Of<ICalendarNotificationService>(),
            calendarBuilder: builder.Object,
            logger: NullLogger<OverviewModel>.Instance)
        {
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.NameIdentifier, CallerId.ToString(CultureInfo.InvariantCulture)) }, "test")),
                },
            },
        };

        var result = await model.OnGetAsync();

        result.Should().BeOfType<PageResult>();
        model.CanEditNotes.Should().Be(canWriteOverviewNotes);
        model.CalendarData.RenderNoteAttribute.Should().Be(canWriteOverviewNotes,
            "the attribute exists for Overview's note editor, so it is requested exactly when the editor is rendered");
    }
}
