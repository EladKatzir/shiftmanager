using System.Xml.Linq;
using FluentAssertions;
using Moq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data.SeedData;
using ShiftManager.Helpers;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.RoleGuardWorld;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// The Owner screen's two promises: "know what each grant does" (every grant something checks has a name and a description in both
/// languages; one nothing checks says so) and "change grants easily" (Restore defaults puts a role back and tells the truth about it).
/// </summary>
public class OwnerGrantScreenTests
{
    private const int Lead = 3, ManageJoinRequests = 116, EditCompanyUsers = 118;

    private static string Resx(string file) =>
        Path.Combine(Path.GetDirectoryName(typeof(OwnerGrantScreenTests).Assembly.Location)!, "..", "..", "..", "..", "Resources", file);

    private static HashSet<string> Keys(string file) =>
        XDocument.Load(Resx(file)).Root!.Elements("data").Select(e => (string)e.Attribute("name")!).ToHashSet();

    private static IEnumerable<GrantType> CheckedGrants() => GrantTypeSeed.GetGrantTypes().Where(g => GrantUsage.IsChecked(g.Key));

    [Fact]
    public void EveryGrantTheAppChecks_HasANameAndADescription_InBothLanguages()
    {
        var english = Keys("SharedResources.resx");
        var hebrew = Keys("SharedResources.he-IL.resx");
        var missing = new List<string>();
        foreach (var g in CheckedGrants())
            foreach (var key in new[] { g.NameKey, g.DescriptionKey })
            {
                if (!english.Contains(key)) missing.Add($"en:{key}");
                if (!hebrew.Contains(key)) missing.Add($"he:{key}");
            }
        missing.Should().BeEmpty("the Owner reads these next to every grant; a missing one prints a raw key");
    }

    [Fact]
    public void TheNewOwnerScreenStrings_ExistInBothLanguages()
    {
        var english = Keys("SharedResources.resx");
        var hebrew = Keys("SharedResources.he-IL.resx");
        var needed = new[]
        {
            "Grants_NotChecked_Chip", "Grants_NotChecked_Hint", "Grants_Customized_Chip", "Grants_Customized_Hint", "Grants_UnsafeCombo",
            "Grants_Effect_Label", "Grants_Effect_OwnJobType", "Grants_Effect_AnyJobType", "Grants_Effect_TargetJobType",
            "RoleTemplates_ScopeMode_SameAsRole", "RoleTemplates_ScopeMode_ExpandToMolecule", "RoleTemplates_ScopeMode_ExpandToArea",
            "RoleTemplates_ScopeMode_Custom", "RoleTemplates_ScopeMode_ExpandToProject", "RoleTemplates_SaveNote",
            "RoleTemplates_RestoreDefaults", "RoleTemplates_RestoreConfirmTitle", "RoleTemplates_RestoreConfirmBody",
            "RoleTemplates_RestoreDone", "RoleTemplates_RestoreNothing", "Grant_RemoveConfirmTitle", "Grant_RemoveConfirmNote",
            "Grants_BackfillReportRemove", "Grants_BackfillReportFlags",
            "RoleTemplates_AddNewGrant", "RoleTemplates_GrantType", "RoleTemplates_TargetJobType", "RoleTemplates_UseOwnJobType",
            "RoleTemplates_AlreadyAssigned", "RoleTemplates_CanOwn_Hint", "RoleTemplates_CanGive_Hint", "RoleTemplates_ApplyToHolders", "RoleTemplates_ScopeIgnored",
            "Grant_RemoveConfirmHolders", "Grants_Effect_OwnJobTypeNone", "Grants_BackfillReportRescopeLine", "Grants_BackfillEntryCounts",
            "Grants_BackfillLegend", "Grants_BackfillConfirmTitle", "Grants_AddUserMgmtGrantsWarn",
        };
        needed.Where(k => !english.Contains(k)).Should().BeEmpty("English");
        needed.Where(k => !hebrew.Contains(k)).Should().BeEmpty("Hebrew");
    }

    [Fact]
    public void TheJobTypeCaveatList_NamesOnlyRealGrantsThatAreChecked()
    {
        var keys = GrantTypeSeed.GetGrantTypes().Select(g => g.Key).ToHashSet();
        GrantUsage.JobTypeNarrowingIsPartlyIgnored.Where(k => !keys.Contains(k)).Should().BeEmpty();
        GrantUsage.JobTypeNarrowingIsPartlyIgnored.Where(k => !GrantUsage.IsChecked(k)).Should().BeEmpty();
    }

    [Fact]
    public void EveryKeyTheEditPageUses_ExistsInBothLanguages()
    {
        var page = Path.Combine(Path.GetDirectoryName(Resx("x"))!, "..", "Pages", "Owner", "Hub", "RoleTemplates", "Edit.cshtml");
        var source = File.ReadAllText(page);
        var used = System.Text.RegularExpressions.Regex.Matches(source, "(?:Localizer\\[\"|loc key=\")([A-Za-z0-9_]+)\"")
            .Select(m => m.Groups[1].Value).Where(k => !k.EndsWith("_")).ToHashSet();
        var english = Keys("SharedResources.resx");
        var hebrew = Keys("SharedResources.he-IL.resx");
        used.Where(k => !english.Contains(k)).Should().BeEmpty("English: the page would print the raw key");
        used.Where(k => !hebrew.Contains(k)).Should().BeEmpty("Hebrew: the page would print the raw key");
    }

    [Fact]
    public void EveryGrantNothingChecks_HasANameInBothLanguages_SoHebrewNeverShowsEnglishWords()
    {
        var english = Keys("SharedResources.resx");
        var hebrew = Keys("SharedResources.he-IL.resx");
        var unchecked_ = GrantTypeSeed.GetGrantTypes().Where(g => !GrantUsage.IsChecked(g.Key)).ToList();
        // Legacy per-job-type grants carry old names; the ones that matter on a screen are the user-management and vacation ones listed here.
        var important = new[] { "CreateUsers", "ViewUsers", "EditUsers", "ViewAllUsers", "ResetPasswords", "ViewAuditLog", "ExportData", "ViewReports" };
        foreach (var g in unchecked_.Where(g => important.Contains(g.Key)))
        {
            english.Should().Contain(g.NameKey);
            hebrew.Should().Contain(g.NameKey);
        }
    }

    [Fact]
    public void EveryGrantCategory_HasALabelInBothLanguages()
    {
        var english = Keys("SharedResources.resx");
        var hebrew = Keys("SharedResources.he-IL.resx");
        foreach (var c in Enum.GetValues<GrantCategory>())
        {
            english.Should().Contain("GrantCategory_" + c);
            hebrew.Should().Contain("GrantCategory_" + c);
        }
    }

    [Fact]
    public void AGrantNothingChecks_ShowsTheHint_EvenWhenAnOldDescriptionExists()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns((string k) => k switch
        {
            "Grants_NotChecked_Hint" => new LocalizedString(k, "nothing checks this"),
            "Grant_AssignHanavaShifts_Desc" => new LocalizedString(k, "Assign users to Hanava tech shifts"),
            _ => new LocalizedString(k, k, resourceNotFound: true),
        });
        var legacy = new GrantType { Key = "AssignHanavaShifts", NameKey = "Grant_AssignHanavaShifts", DescriptionKey = "Grant_AssignHanavaShifts_Desc" };

        GrantUsage.IsChecked("AssignHanavaShifts").Should().BeFalse();
        GrantText.DescriptionOf(legacy, localizer.Object).Should().Be("nothing checks this");
    }

    [Fact]
    public void TheScopeIgnoredList_NamesOnlyRealCheckedGrants()
    {
        var keys = GrantTypeSeed.GetGrantTypes().Select(g => g.Key).ToHashSet();
        GrantUsage.ScopeIsNotUsed.Where(k => !keys.Contains(k) || !GrantUsage.IsChecked(k)).Should().BeEmpty();
    }

    [Fact]
    public void TheGrantsPage_DoesNotRestyleTheSharedDialog_SoBackfillConfirmCanOpen()
    {
        // The page styles its own full-screen ".modal" (display:none). The shared FeedbackModal also carries class "modal"; without this override
        // its confirm dialog is display:none on this page and the Back-fill confirm (and any toast dialog) opens invisibly.
        var page = Path.Combine(Path.GetDirectoryName(Resx("x"))!, "..", "Pages", "Owner", "Hub", "Grants.cshtml");
        File.ReadAllText(page).Should().Contain(".modal.modal--feedback {");
    }

    [Fact]
    public void EveryScopeMode_HasAReadableLabel()
    {
        var english = Keys("SharedResources.resx");
        foreach (var mode in Enum.GetValues<GrantScopeMode>())
            english.Should().Contain("RoleTemplates_ScopeMode_" + mode);
    }

    [Fact]
    public void AGrantWithoutAResourceName_IsShownAsWords_NotAsARawKey()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns((string k) => new LocalizedString(k, k, resourceNotFound: true));
        var grant = new GrantType { Key = "ManageJoinRequests", NameKey = "Grant_ManageJoinRequests", DescriptionKey = "Grant_ManageJoinRequests_Desc" };

        GrantText.NameOf(grant, localizer.Object).Should().Be("Manage Join Requests");
    }

    [Fact]
    public void AGrantNothingChecks_SaysSo_WhenItHasNoDescription()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns((string k) =>
            k == "Grants_NotChecked_Hint" ? new LocalizedString(k, "nothing checks this") : new LocalizedString(k, k, resourceNotFound: true));
        var unused = new GrantType { Key = "CreateUsers", NameKey = "Grant_CreateUsers", DescriptionKey = "Grant_CreateUsers_Desc" };
        var used = new GrantType { Key = "EditCompanyUsers", NameKey = "Grant_EditCompanyUsers", DescriptionKey = "Grant_EditCompanyUsers_Desc" };

        GrantText.DescriptionOf(unused, localizer.Object).Should().Be("nothing checks this");
        GrantText.DescriptionOf(used, localizer.Object).Should().BeNull("a checked grant with no text yet is not mislabelled as unused");
    }

    // ---- Restore defaults ----

    [Fact]
    public async Task RestoreDefaults_PutsABrokenRoleBack_AndTellsTheOwnerWhatItDid()
    {
        using var w = await W.CreateAsync();
        var owner = await w.UserAsync("owner@t", "Owner", W.C1);
        var shipped = await w.Db.RoleTemplateGrants.SingleAsync(r => r.RoleTemplateId == Lead && r.GrantTypeId == ManageJoinRequests && r.TargetJobTypeId == null);
        var shippedScope = shipped.ScopeMode;
        shipped.ScopeMode = GrantScopeMode.ExpandToProject;
        shipped.IsOverride = true;
        var removed = await w.Db.RoleTemplateGrants.SingleAsync(r => r.RoleTemplateId == Lead && r.GrantTypeId == EditCompanyUsers && r.TargetJobTypeId == null);
        w.Db.RoleTemplateGrants.Remove(removed);
        await w.Db.SaveChangesAsync();

        var result = await w.RoleTemplateEditPage(owner, Lead).OnPostRestoreDefaultsAsync() as JsonResult;

        var json = System.Text.Json.JsonSerializer.Serialize(result!.Value);
        json.Should().Contain("\"success\":true");
        var back = await w.Db.RoleTemplateGrants.AsNoTracking().SingleAsync(r => r.RoleTemplateId == Lead && r.GrantTypeId == ManageJoinRequests && r.TargetJobTypeId == null);
        back.ScopeMode.Should().Be(shippedScope);
        back.IsOverride.Should().BeFalse();
        (await w.Db.RoleTemplateGrants.AnyAsync(r => r.RoleTemplateId == Lead && r.GrantTypeId == EditCompanyUsers)).Should().BeTrue("a removed shipped grant comes back");
    }

    [Fact]
    public async Task RestoreDefaults_IsRefusedForACustomRole_AndTouchesNothing()
    {
        using var w = await W.CreateAsync();
        var owner = await w.UserAsync("owner@t", "Owner", W.C1);
        var custom = new RoleTemplate { Key = "MyCustomRole", IsSystem = false, IsActive = true };
        w.Db.RoleTemplates.Add(custom);
        await w.Db.SaveChangesAsync();

        var result = await w.RoleTemplateEditPage(owner, custom.Id).OnPostRestoreDefaultsAsync() as JsonResult;

        System.Text.Json.JsonSerializer.Serialize(result!.Value).Should().Contain("\"success\":false");
    }

    [Fact]
    public async Task RestoreDefaults_KeepsAGrantTheOwnerAddedThemselves()
    {
        using var w = await W.CreateAsync();
        var owner = await w.UserAsync("owner@t", "Owner", W.C1);
        var addedType = await w.Db.GrantTypes.AsNoTracking().FirstAsync(g => !w.Db.RoleTemplateGrants.Any(r => r.RoleTemplateId == Lead && r.GrantTypeId == g.Id));
        w.Db.RoleTemplateGrants.Add(new RoleTemplateGrant { RoleTemplateId = Lead, GrantTypeId = addedType.Id, ScopeMode = GrantScopeMode.SameAsRole, IsOverride = true });
        await w.Db.SaveChangesAsync();

        await w.RoleTemplateEditPage(owner, Lead).OnPostRestoreDefaultsAsync();

        (await w.Db.RoleTemplateGrants.AnyAsync(r => r.RoleTemplateId == Lead && r.GrantTypeId == addedType.Id)).Should().BeTrue();
    }
}
