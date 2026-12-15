using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ShiftManager.Pages.Owner;
using ShiftManager.Services.Housekeeping;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-30 (Q28 = C): the "Compact now" button on Owner &gt; Housekeeping, and (PT-28) a display name for each revision table. The button
/// is a form post (antiforgery by the Razor Pages tag helper), audited with the signed-in user, and answers in the page's own words.
/// </summary>
public sealed class OwnerHousekeepingVacuumPageTests : IAsyncLifetime
{
    private HousekeepingPageKit _kit = null!;

    public async Task InitializeAsync() => _kit = await HousekeepingPageKit.CreateAsync(new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc));

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    private void VacuumReturns(VacuumResult result) =>
        _kit.World.Vacuum.Setup(v => v.VacuumAsync(It.IsAny<CancellationToken>())).ReturnsAsync(result);

    [Fact]
    public async Task VacuumNow_AuditsTheRequest_RunsIt_AndSaysHowMuchWasFreed()
    {
        VacuumReturns(VacuumResult.Done(5_000_000, 1_500_000, TimeSpan.FromSeconds(12)));
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        IActionResult result;
        try
        {
            result = await _kit.Page.OnPostVacuumNowAsync();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        result.Should().BeOfType<RedirectToPageResult>();
        var requested = _kit.Audited.Should().ContainSingle(e => e.Action == "HousekeepingVacuumRequested").Subject;
        requested.EntityType.Should().Be("Housekeeping");
        _kit.World.Vacuum.Verify(v => v.VacuumAsync(It.IsAny<CancellationToken>()), Times.Once);
        var message = _kit.Message("SuccessMessage");
        message.Should().NotBeNullOrEmpty().And.NotStartWith("Housekeeping_");
        message.Should().Contain("4.77 MB").And.Contain("1.43 MB").And.Contain("12");
        _kit.Message("ErrorMessage").Should().BeEmpty();
    }

    [Fact]
    public async Task VacuumNow_WithoutEnoughFreeSpace_SaysSo_AndItIsNotAnErrorId()
    {
        VacuumReturns(VacuumResult.Skipped(VacuumSkipReason.NotEnoughDiskSpace, 5_000_000, "Free space is less than twice the database size."));

        await _kit.Page.OnPostVacuumNowAsync();

        _kit.Message("ErrorMessage").Should().NotBeNullOrEmpty().And.NotStartWith("Housekeeping_");
        _kit.Message("SuccessMessage").Should().BeEmpty();
    }

    [Theory]
    [InlineData(VacuumSkipReason.NotAFile)]
    [InlineData(VacuumSkipReason.DiskSpaceUnknown)]
    [InlineData(VacuumSkipReason.AlreadyRunning)]
    public async Task VacuumNow_EverySkipReason_HasItsOwnText(VacuumSkipReason reason)
    {
        VacuumReturns(VacuumResult.Skipped(reason, 0, "detail"));
        if (reason == VacuumSkipReason.AlreadyRunning)
        {
            // a real concurrent run is covered by VacuumStepTests; here the double reports it
        }

        await _kit.Page.OnPostVacuumNowAsync();

        _kit.Message("ErrorMessage").Should().NotBeNullOrEmpty().And.NotStartWith("Housekeeping_");
    }

    [Fact]
    public async Task VacuumNow_WhenItFails_ShowsTheErrorId_NotTheTechnicalDetail()
    {
        VacuumReturns(VacuumResult.Failed(5_000_000, TimeSpan.FromSeconds(31), "SQLite Error 5: 'database is locked'."));

        await _kit.Page.OnPostVacuumNowAsync();

        _kit.Message("ErrorMessage").Should().NotBeNullOrEmpty().And.NotContain("SQLite");
        _kit.Message("ErrorId").Should().Be(_kit.Page.HttpContext.TraceIdentifier);
    }

    [Fact]
    public void TheMarkup_PostsTheCompactButtonThroughAFormTagHelper()
    {
        var view = CssTestHelpers.ReadRepoFile("Pages", "Owner", "Housekeeping.cshtml");

        view.Should().Contain("asp-page-handler=\"VacuumNow\"");
        Regex.Matches(view, "method=\"post\"").Count.Should().BeGreaterThanOrEqualTo(2);
        view.Should().Contain("Housekeeping_VacuumNow").And.Contain("Housekeeping_VacuumHelp");
    }

    [Fact]
    public void EveryArchivedTable_HasItsOwnDisplayName_InBothLanguages()
    {
        var english = CssTestHelpers.ReadRepoFile("Resources", "SharedResources.resx");
        var hebrew = CssTestHelpers.ReadRepoFile("Resources", "SharedResources.he-IL.resx");

        foreach (var table in Enum.GetValues<HousekeepingTable>())
        {
            var key = HousekeepingModel.TableKey(table);
            key.Should().NotBe("Housekeeping_Table", $"{table} must not fall back to the column heading");
            english.Should().Contain($"<data name=\"{key}\"");
            hebrew.Should().Contain($"<data name=\"{key}\"");
        }
    }
}
