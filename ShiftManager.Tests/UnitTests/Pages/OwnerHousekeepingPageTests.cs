using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ShiftManager.Pages.Owner;
using ShiftManager.Services;
using ShiftManager.Services.Housekeeping;
using ShiftManager.Services.Navigation;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-27 (Q25): Owner &gt; Housekeeping. AdminAccess only (the Owner template), mode and last run, per-table rows and oldest row, the monthly
/// zips with a download that builds its path server-side, disk figures, and the "Run dry-run now" button (antiforgery by the Razor Pages
/// form, audited).
/// </summary>
public sealed class OwnerHousekeepingPageTests : IAsyncLifetime
{
    private static readonly DateTime FirstWeek = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    private HousekeepingPageKit _kit = null!;

    public async Task InitializeAsync() => _kit = await HousekeepingPageKit.CreateAsync(FirstWeek);

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    private static DateTime D(int month, int day) => new(2026, month, day, 8, 0, 0, DateTimeKind.Utc);

    private async Task SeedAndRunAsync(HousekeepingRunKind kind = HousekeepingRunKind.Scheduled)
    {
        await _kit.World.AddAuditAsync("Seed", D(9, 5), D(9, 6), D(9, 7), D(11, 9));
        await _kit.World.AddApiRequestLogsAsync(D(9, 2), D(12, 1));
        await _kit.Job.RunAsync(kind);
    }

    // ---- who may open it ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void ThePage_IsForAdminAccessOnly()
    {
        var authorize = typeof(HousekeepingModel).GetCustomAttribute<AuthorizeAttribute>();

        authorize.Should().NotBeNull();
        authorize!.Policy.Should().Be("Grant:AdminAccess");
    }

    [Fact]
    public void TheNavEntry_IsInTheSystemHubNextToTheOtherDataTools_WithTheSamePolicy()
    {
        var node = NavRegistry.AllLeaves().Single(n => n.LocKey == "Nav2_Housekeeping");

        node.Route.Should().Be("/Owner/Housekeeping");
        node.Policy.Should().Be("Grant:AdminAccess", "the nav policy equals the page policy (NavRegistryPolicyParityTests)");
        var dataOps = NavRegistry.Root.SelectMany(h => h.ChildNodes).Single(n => n.LocKey == "Nav2_DataOps");
        dataOps.ChildNodes.Select(c => c.LocKey).Should().Contain("Nav2_Housekeeping").And.Contain("Nav2_DataLifecycle");
    }

    // ---- what it shows -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OnGet_ShowsTheModeTheLastRunTheTablesAndTheArchives()
    {
        await SeedAndRunAsync();

        await _kit.Page.OnGetAsync();

        _kit.Page.Options.Mode.Should().Be(HousekeepingMode.Apply);
        _kit.Page.LastRun.Should().NotBeNull();
        _kit.Page.LastRun!.Description.Should().Contain("Apply");
        _kit.Page.LastRun.WhenUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(2));
        _kit.Page.Stats.Single(s => s.Table == HousekeepingTable.AuditLogs).RowsInDatabase.Should().BeGreaterThan(0);
        _kit.Page.Stats.Single(s => s.Table == HousekeepingTable.ApiRequestLogs).RowsInDatabase.Should().Be(1);
        _kit.Page.Archives.Select(a => (a.Table, a.ArchiveId, a.Rows)).Should().BeEquivalentTo(new[]
        {
            (HousekeepingTable.AuditLogs, "2026-09", 3),
            (HousekeepingTable.ApiRequestLogs, "2026-09", 1),
        });
    }

    [Fact]
    public async Task OnGet_BeforeAnyRun_HasNoLastRun_AndNoArchives()
    {
        await _kit.Page.OnGetAsync();

        _kit.Page.LastRun.Should().BeNull();
        _kit.Page.Archives.Should().BeEmpty();
        _kit.Page.Stats.Should().HaveCount(HousekeepingTables.All.Count);
    }

    [Fact]
    public async Task OnGet_TheLastRunIsTheNewestHousekeepingRunRow_EvenWhenItIsFiledUnderAnotherDesk()
    {
        await _kit.World.AddAuditAsync("Seed", D(9, 5));
        await _kit.Job.RunAsync(HousekeepingRunKind.Scheduled);
        _kit.World.Execute("INSERT INTO Companies (Id, Name, SortOrder, IsHeadquarters) VALUES (99, 'Other', 0, 0)");
        _kit.World.Execute(
            "INSERT INTO AuditLogs (CompanyId, UserEmail, UserDisplayName, Action, EntityType, Description, Timestamp, IpAddress, UserAgent) " +
            "VALUES (99, 'System', 'System', 'HousekeepingRun', 'Housekeeping', 'newest from another desk', '2099-01-01 00:00:00', 'System', 'System')");

        await _kit.Page.OnGetAsync();

        _kit.Page.LastRun!.Description.Should().Be("newest from another desk");
    }

    [Fact]
    public async Task OnGet_ShowsTheDiskFigures()
    {
        File.WriteAllBytes(Path.Combine(_kit.BackupsDir, "a.zip"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(_kit.BackupsDir, "b.zip"), new byte[500]);
        await SeedAndRunAsync();

        await _kit.Page.OnGetAsync();

        _kit.Page.Storage.DiskFreeBytes.Should().Be(123_456_789L);
        _kit.Page.Storage.DatabaseBytes.Should().Be(4096);
        _kit.Page.Storage.BackupsBytes.Should().Be(1500);
        _kit.Page.Storage.ArchivesBytes.Should().Be(_kit.Page.Archives.Sum(a => a.SizeBytes));
        _kit.Page.Storage.ArchivesBytes.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task OnGet_ADriveThatCannotBeRead_IsAnUnknownFigure_NotAnError()
    {
        _kit.Disk.Setup(d => d.GetFreeBytes(It.IsAny<string>())).Returns((long?)null);

        await _kit.Page.OnGetAsync();

        _kit.Page.Storage.DiskFreeBytes.Should().BeNull();
    }

    // ---- the download -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Download_ReturnsTheZip_AndAuditsTheDownload()
    {
        await SeedAndRunAsync();

        var result = await _kit.Page.OnGetDownloadAsync("AuditLogs", "2026-09");

        var file = result.Should().BeOfType<PhysicalFileResult>().Subject;
        file.FileName.Should().Be(_kit.World.ZipPath(HousekeepingTable.AuditLogs, "2026-09"));
        file.ContentType.Should().Be("application/zip");
        file.FileDownloadName.Should().Be("AuditLogs_2026-09.zip");
        var row = _kit.Audited.Should().ContainSingle(e => e.Action == "HousekeepingArchiveDownloaded").Subject;
        row.EntityType.Should().Be("Housekeeping");
        row.Description.Should().Contain("AuditLogs").And.Contain("2026-09");
    }

    [Theory]
    [InlineData("AuditLogs", "..\\..\\appsettings")]
    [InlineData("AuditLogs", "../2026-09")]
    [InlineData("AuditLogs", "2026-9")]
    [InlineData("AuditLogs", "2026-09.zip")]
    [InlineData("AuditLogs", "")]
    [InlineData("AuditLogs", null)]
    [InlineData("..\\AuditLogs", "2026-09")]
    [InlineData("Users", "2026-09")]
    [InlineData("auditlogs", "2026-09")]
    [InlineData("0", "2026-09")]
    [InlineData("", "2026-09")]
    [InlineData(null, "2026-09")]
    public async Task Download_ATableOrMonthThatIsNotExactlyKnown_IsABadRequest_AndNothingIsAudited(string? table, string? month)
    {
        await SeedAndRunAsync();

        var result = await _kit.Page.OnGetDownloadAsync(table, month);

        result.Should().BeOfType<BadRequestResult>();
        _kit.Audited.Should().BeEmpty();
    }

    [Fact]
    public async Task Download_AWellFormedIdWithNoFile_IsNotFound()
    {
        await SeedAndRunAsync();

        var result = await _kit.Page.OnGetDownloadAsync("EmailApiLogs", "2026-09");

        result.Should().BeOfType<NotFoundResult>();
        _kit.Audited.Should().BeEmpty();
    }

    [Fact]
    public async Task Download_ASupplementZip_IsDownloadableByItsId()
    {
        await SeedAndRunAsync();
        await _kit.World.AddAuditAsync("Late", D(9, 29));
        await _kit.Job.RunAsync(HousekeepingRunKind.Scheduled);

        var result = await _kit.Page.OnGetDownloadAsync("AuditLogs", "2026-09-2");

        result.Should().BeOfType<PhysicalFileResult>().Which.FileDownloadName.Should().Be("AuditLogs_2026-09-2.zip");
    }

    // ---- the dry-run button -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task RunDryRun_WritesTheZips_DeletesNothing_AuditsTheRequest_AndTellsTheOwner()
    {
        await _kit.World.AddAuditAsync("Seed", D(9, 5), D(9, 6), D(11, 9));

        var result = await _kit.Page.OnPostRunDryRunAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        _kit.World.FilesOf(HousekeepingTable.AuditLogs).Should().Equal("2026-09.zip");
        _kit.World.Count("AuditLogs", "Action = 'Seed'").Should().Be(3, "a dry run deletes nothing");
        var requested = _kit.Audited.Should().ContainSingle(e => e.Action == "HousekeepingDryRunRequested").Subject;
        requested.EntityType.Should().Be("Housekeeping");
        _kit.Message("SuccessMessage").Should().NotBeNullOrEmpty().And.NotStartWith("Housekeeping_", "the real localizer found the key");
    }

    [Fact]
    public async Task RunDryRun_WhileARunIsInProgress_SaysSo_AndStartsNothing()
    {
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        _kit.World.Telemetry.Setup(t => t.CleanupOldDataAsync(It.IsAny<int>())).Returns(async () =>
        {
            entered.TrySetResult();
            await release.Task;
            return (0, 0, 0);
        });
        var running = _kit.Job.RunAsync(HousekeepingRunKind.Scheduled);
        await entered.Task;

        var result = await _kit.Page.OnPostRunDryRunAsync();
        release.SetResult();
        await running;

        result.Should().BeOfType<RedirectToPageResult>();
        _kit.Message("ErrorMessage").Should().NotBeNullOrEmpty().And.NotStartWith("Housekeeping_");
        _kit.Message("SuccessMessage").Should().BeEmpty();
    }

    // ---- markup and strings --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheMarkup_PostsTheButtonThroughAFormTagHelper_AndUsesNoNativeDialogs()
    {
        var view = CssTestHelpers.ReadRepoFile("Pages", "Owner", "Housekeeping.cshtml");

        view.Should().Contain("asp-page-handler=\"RunDryRun\"");
        view.Should().Contain("method=\"post\"");
        view.Should().NotMatchRegex(@"\b(alert|confirm)\s*\(");
        view.Should().Contain("asp-page-handler=\"Download\"");
    }

    [Fact]
    public void EveryHousekeepingKeyTheViewOrThePageUses_ExistsInEnglishAndHebrew_AndHebrewIsTranslated()
    {
        var sources = CssTestHelpers.ReadRepoFile("Pages", "Owner", "Housekeeping.cshtml") + CssTestHelpers.ReadRepoFile("Pages", "Owner", "Housekeeping.cshtml.cs");
        var keys = Regex.Matches(sources, "\"((?:Housekeeping_|Vacuum_|Owner_Housekeeping|Nav2_Housekeeping)[A-Za-z0-9_]*)\"").Select(m => m.Groups[1].Value)
            .Concat(Regex.Matches(sources, "key=\"((?:Housekeeping_|Vacuum_|Owner_Housekeeping)[A-Za-z0-9_]*)\"").Select(m => m.Groups[1].Value))
            .Concat(new[] { "Nav2_Housekeeping", "ShiftHistory_OlderArchived" })
            .Distinct().ToList();

        keys.Should().HaveCountGreaterThan(10);
        var english = CssTestHelpers.ReadRepoFile("Resources", "SharedResources.resx");
        var hebrew = CssTestHelpers.ReadRepoFile("Resources", "SharedResources.he-IL.resx");
        foreach (var key in keys)
        {
            var en = Value(english, key);
            var he = Value(hebrew, key);
            en.Should().NotBeNullOrWhiteSpace($"{key} is in the English resx");
            he.Should().NotBeNullOrWhiteSpace($"{key} is in the Hebrew resx");
            he.Should().MatchRegex("[֐-׿]", $"{key} is translated, not copied");
        }
    }

    private static string? Value(string resx, string key)
    {
        var m = Regex.Match(resx, "<data name=\"" + Regex.Escape(key) + "\"[^>]*>\\s*<value>(.*?)</value>", RegexOptions.Singleline);
        return m.Success ? m.Groups[1].Value : null;
    }
}
