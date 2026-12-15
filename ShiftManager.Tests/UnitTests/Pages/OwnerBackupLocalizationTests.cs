using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Pages.Owner;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Owner &gt; Backup (browser check of batch 1): the "Prepare for Update" heading showed the raw key (no resx entry), and every
/// action / result message the page puts in TempData was English whatever the UI language. The messages now come from the localizer
/// (EN + HE, one key each) and the heading has its entry.
/// </summary>
public sealed class OwnerBackupLocalizationTests : IDisposable
{
    private static readonly CultureInfo Hebrew = CultureInfo.GetCultureInfo("he-IL");
    private static readonly Regex HebrewLetters = new("[֐-׿]", RegexOptions.CultureInvariant);

    private readonly BackupTestFolder _f = new();
    private readonly Mock<IDeploymentExportService> _export = new();
    private readonly CultureInfo _savedUi = CultureInfo.CurrentUICulture;

    public OwnerBackupLocalizationTests()
    {
        BackupTestFolder.CreateDatabase(_f.DbPath, rows: 100, tag: "live");
        _export.Setup(e => e.GetLastExportInfo(It.IsAny<string?>())).Returns((ExportManifest?)null);
    }

    public void Dispose()
    {
        CultureInfo.CurrentUICulture = _savedUi;
        _f.Dispose();
    }

    private BackupModel NewPage(string? connectionString = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = connectionString ?? _f.ConnectionString,
            ["Backup:Directory"] = _f.BackupsDir,
        }).Build();
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "7") }, "test")),
        };
        return new BackupModel(configuration, Mock.Of<IAuditLogService>(), NullLogger<BackupModel>.Instance, _export.Object, BlueprintsPageKit.RealLocalizer())
        {
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>()),
        };
    }

    private static string Error(BackupModel page) => page.TempData["ErrorMessage"]?.ToString() ?? string.Empty;

    private static string Success(BackupModel page) => page.TempData["SuccessMessage"]?.ToString() ?? string.Empty;

    private static void AssertHebrewText(string message)
    {
        message.Should().NotBeNullOrWhiteSpace();
        message.Should().NotStartWith("Backup_Msg_", "the localizer found the key");
        HebrewLetters.IsMatch(message).Should().BeTrue($"'{message}' is in Hebrew");
    }

    // ---- the heading -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ThePrepareForUpdateHeading_HasItsResxEntry_InBothLanguages()
    {
        var english = CssTestHelpers.ReadRepoFile("Resources", "SharedResources.resx");
        var hebrew = CssTestHelpers.ReadRepoFile("Resources", "SharedResources.he-IL.resx");

        english.Should().Contain("<data name=\"Owner_Backup_PrepareForUpdate\"");
        Value(english, "Owner_Backup_PrepareForUpdate").Should().NotBeNullOrWhiteSpace();
        HebrewLetters.IsMatch(Value(hebrew, "Owner_Backup_PrepareForUpdate") ?? string.Empty).Should().BeTrue();
    }

    [Fact]
    public void EveryKeyTheBackupViewAndPageUse_ExistsInBothLanguages()
    {
        var sources = CssTestHelpers.ReadRepoFile("Pages", "Owner", "Backup.cshtml") + CssTestHelpers.ReadRepoFile("Pages", "Owner", "Backup.cshtml.cs");
        var keys = Regex.Matches(sources, "key=\"([A-Za-z0-9_]+)\"").Select(m => m.Groups[1].Value)
            .Concat(Regex.Matches(sources, "(?:Localizer|_localizer)\\[\"([A-Za-z0-9_]+)\"").Select(m => m.Groups[1].Value))
            .Distinct().ToList();
        var english = CssTestHelpers.ReadRepoFile("Resources", "SharedResources.resx");
        var hebrew = CssTestHelpers.ReadRepoFile("Resources", "SharedResources.he-IL.resx");

        keys.Should().HaveCountGreaterThan(30);
        foreach (var key in keys)
        {
            Value(english, key).Should().NotBeNullOrWhiteSpace($"{key} is in the English resx");
            Value(hebrew, key).Should().NotBeNullOrWhiteSpace($"{key} is in the Hebrew resx");
        }

        foreach (var key in keys.Where(k => k.StartsWith("Backup_Msg_", StringComparison.Ordinal)))
            HebrewLetters.IsMatch(Value(hebrew, key)!).Should().BeTrue($"{key} is translated, not copied");
    }

    [Fact]
    public void NoMessageTheSourceStoresInTempData_IsAnEnglishLiteral()
    {
        var source = CssTestHelpers.ReadRepoFile("Pages", "Owner", "Backup.cshtml.cs");

        Regex.Matches(source, "TempData\\[\"(?:Success|Error)Message\"\\]\\s*=\\s*\\$?\"").Should().BeEmpty("every message goes through the localizer");
    }

    // ---- the messages, in Hebrew ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateBackup_InHebrew_ThanksInHebrew_AndNamesTheFile()
    {
        CultureInfo.CurrentUICulture = Hebrew;
        var page = NewPage();

        await page.OnPostCreateBackupAsync();

        AssertHebrewText(Success(page));
        Success(page).Should().Contain(".zip");
    }

    [Fact]
    public async Task CreateBackup_InEnglish_StaysEnglish()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        var page = NewPage();

        await page.OnPostCreateBackupAsync();

        Success(page).Should().StartWith("Backup created successfully: ");
    }

    [Fact]
    public async Task CreateBackup_WithoutADatabaseFile_SaysSoInHebrew()
    {
        CultureInfo.CurrentUICulture = Hebrew;
        var page = NewPage("Data Source=" + Path.Combine(_f.Root, "missing.db"));

        await page.OnPostCreateBackupAsync();

        AssertHebrewText(Error(page));
    }

    [Fact]
    public async Task RestoreAndDelete_WithoutAFileName_AreRefusedInHebrew()
    {
        CultureInfo.CurrentUICulture = Hebrew;
        var restore = NewPage();
        var delete = NewPage();

        await restore.OnPostRestoreBackupAsync("");
        await delete.OnPostDeleteBackupAsync(" ");

        AssertHebrewText(Error(restore));
        AssertHebrewText(Error(delete));
    }

    [Fact]
    public async Task RestoreAndDelete_OfAFileThatIsNotThere_AreRefusedInHebrew()
    {
        CultureInfo.CurrentUICulture = Hebrew;
        var restore = NewPage();
        var delete = NewPage();

        await restore.OnPostRestoreBackupAsync("backup_20250101_000000.db.zip");
        await delete.OnPostDeleteBackupAsync("backup_20250101_000000.db.zip");

        AssertHebrewText(Error(restore));
        AssertHebrewText(Error(delete));
    }

    [Fact]
    public async Task DeleteBackup_InHebrew_ConfirmsInHebrew()
    {
        var path = BackupTestFolder.TouchFile(_f.BackupsDir, "backup_20250101_000000.db.zip", new DateTime(2025, 1, 1));
        CultureInfo.CurrentUICulture = Hebrew;
        var page = NewPage();

        await page.OnPostDeleteBackupAsync(Path.GetFileName(path));

        AssertHebrewText(Success(page));
        Success(page).Should().Contain("backup_20250101_000000.db.zip");
    }

    [Fact]
    public async Task ARestoreThatIsRefused_SaysWhyInHebrew_AndThatTheDatabaseWasNotChanged()
    {
        File.WriteAllBytes(_f.InBackups("backup_20250101_000000.db"), new byte[200]);
        CultureInfo.CurrentUICulture = Hebrew;
        var page = NewPage();

        await page.OnPostRestoreBackupAsync("backup_20250101_000000.db");

        AssertHebrewText(Error(page));
        Error(page).Should().NotContain("The file is not", "the English technical detail is in the log, not in the Hebrew message");
        page.TempData["ErrorId"].Should().NotBeNull();
    }

    [Fact]
    public async Task ARestoreThatWorks_InHebrew_TellsTheOwnerToRestartTheApplication_InHebrew()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        var created = NewPage();
        await created.OnPostCreateBackupAsync();
        var name = Directory.GetFiles(_f.BackupsDir, "backup_*").Select(Path.GetFileName).Single()!;
        CultureInfo.CurrentUICulture = Hebrew;
        var page = NewPage();

        await page.OnPostRestoreBackupAsync(name);

        AssertHebrewText(Success(page));
        Success(page).Should().Contain(name).And.Contain("IIS");
    }

    [Fact]
    public async Task APrepareForUpdate_InHebrew_ReportsTheExportInHebrew()
    {
        var manifest = new ExportManifest { AvatarCount = 3, FeedbackImageCount = 2, DataProtectionKeyCount = 4, Database = new DatabaseInfo { SizeBytes = 5 * 1024 } };
        _export.Setup(e => e.ExportAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string?>())).ReturnsAsync(new ExportResult(true, null, manifest));
        CultureInfo.CurrentUICulture = Hebrew;
        var page = NewPage();

        await page.OnPostPrepareForUpdateAsync();

        AssertHebrewText(Success(page));
        Success(page).Should().Contain("5").And.Contain("3").And.Contain("2").And.Contain("4");
    }

    [Fact]
    public async Task AFailedExport_SaysSoInHebrew_AndCarriesTheErrorId()
    {
        _export.Setup(e => e.ExportAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string?>())).ReturnsAsync(new ExportResult(false, "The database could not be copied.", null));
        CultureInfo.CurrentUICulture = Hebrew;
        var page = NewPage();

        await page.OnPostPrepareForUpdateAsync();

        AssertHebrewText(Error(page));
        page.TempData["ErrorId"].Should().NotBeNull();
    }

    [Fact]
    public async Task AnExportThatThrows_SaysSoInHebrew()
    {
        _export.Setup(e => e.ExportAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string?>())).ThrowsAsync(new InvalidOperationException("boom"));
        CultureInfo.CurrentUICulture = Hebrew;
        var page = NewPage();

        await page.OnPostPrepareForUpdateAsync();

        AssertHebrewText(Error(page));
    }

    private static string? Value(string resx, string key)
    {
        var m = Regex.Match(resx, "<data name=\"" + Regex.Escape(key) + "\"[^>]*>\\s*<value>(.*?)</value>", RegexOptions.Singleline);
        return m.Success ? m.Groups[1].Value : null;
    }
}
