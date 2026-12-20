using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-25a/PT-25b: every audit action the coverage work introduces has a readable label in BOTH languages (the audit pages show
/// <c>AuditAction_{Action}</c> and fall back to the raw action name when it is missing, which is what an owner must not see for a
/// new action). The pages' action dropdowns use the same keys.
/// </summary>
public sealed class AuditCoverageLabelsTests
{
    public static IEnumerable<object[]> NewActions()
    {
        foreach (var action in new[]
        {
            // PT-25a requests
            "TimeOffRequestCreated", "TimeOffRequestApproved", "TimeOffRequestFirstApproval", "TimeOffRequestDeclined",
            "TimeOffRequestCanceled", "TimeOffRequestDeleted", "SwapRequestCreated", "SwapRequestApproved", "SwapRequestDeclined",
            // PT-25a permissions
            "GrantBackfillExecuted", "OwnerGrantsApplied", "UserManagementGrantsApplied", "GrantDelegationChanged",
            "RoleTemplateGrantAdded", "RoleTemplateGrantUpdated", "RoleTemplateGrantRemoved", "AllGrantsRepaired", "UserGrantsRepaired",
            "DirectorCompanyAssigned", "DirectorCompanyRevoked", "DirectorCompanyReassigned", "UserRoleChanged",
            // PT-25a sign-in
            "LoginSucceeded", "LoginFailed", "AccountLockedOut", "LoggedOut",
            // PT-25b data access
            "UserDataExported", "DatabaseQueryExecuted", "DatabaseQueryRefused", "SeedDataApplied", "TelemetryCleanedUp",
            // PT-25b REST v1 (FeedbackCreated / FeedbackStatusUpdated / FeedbackDeleted were already written by the Feedback page, unlabelled)
            "ChoreUpdated", "OnDutyUpdated", "UserUpdated", "SwapRequestDeleted", "FeedbackCreated", "FeedbackStatusUpdated", "FeedbackDeleted",
            // PT-25b org structure
            "DeskCreated", "DeskRenamed", "DeskDeleted", "DepartmentCreated", "DepartmentRenamed", "DepartmentDeleted", "ApprovalSettingsChanged",
            "AreaSettingsChanged", "AreaPaletteSaved", "AreaPaletteReset", "StoreCreated", "StoreUpdated", "StoreDeleted", "StoreHoursSet",
            "SetupTaskCompleted", "SetupTaskSkipped", "SetupTaskStarted",
            // Justice redesign B4: the Users-page write of the on-call pool
            "OnCallPoolChanged",
            // Plan 11 B1 (D27): programs
            "ShiftProgramCreated", "ShiftProgramUpdated", "ShiftProgramDeleted", "ShiftProgramGenerated",
            // Plan 11 B1 (D27): master programs
            "MasterProgramCreated", "MasterProgramUpdated", "MasterProgramDeleted", "MasterProgramGenerated",
            // Plan 11 B1 (D27): home types
            "HomeTypeCreated", "HomeTypeUpdated", "HomeTypeDeleted", "HomeTypeActiveChanged",
            "HomeTypeUsersAssigned", "HomeTypeUserUnassigned", "HomeTypeGenerated", "HomeTypeOverrideSaved",
            // Plan 11 B1 (D27): duty rotation
            "DutyRotationCreated", "DutyRotationUpdated", "DutyRotationDeleted",
            "DutyRotationMemberAdded", "DutyRotationMemberRemoved", "DutyRotationReordered",
            // Plan 11 B1 (D27): approval rules
            "ApprovalRuleCreated", "ApprovalRuleUpdated", "ApprovalRuleDeleted",
            // Plan 11 B1 (D27): distribution lists
            "DistributionListCreated", "DistributionListUpdated", "DistributionListDeleted",
            // Plan 11 B1 (D27): announcements
            "AnnouncementCreated", "AnnouncementActiveChanged", "AnnouncementDeleted",
            // Plan 11 B1 (D27): e-mail templates
            "EmailTemplateSaved", "EmailTemplateReset", "EmailTemplateAppliedToAllDesks",
            // Plan 11 A1: the colour of a custom shift type changed in Blueprints
            "ShiftTypeColorChanged",
            // Plan 11 C1: the Tabs page moves and hides tabs
            "ShiftTabMoved", "ShiftTabHidden", "ShiftTabShown",
            // Plan 11 C1 review: the three older Tabs-page actions had no label either
            "ShiftTabCreated",
            "ShiftTabUpdated",
            "ShiftTabDeleted",
            // Plan 11 B3: a draft commit is one summary row
            "DraftCommitted",
        })
            yield return new object[] { action };
    }

    /// <summary>Plan 11 B1: the entity names the D27 rows use (the audit pages show <c>AuditEntity_{EntityType}</c>).</summary>
    public static IEnumerable<object[]> D27Entities()
    {
        foreach (var entity in new[]
        {
            "ShiftProgram", "MasterProgram", "HomeType", "DutyRotation",
            "VacationApprovalRule", "DistributionList", "Announcement", "EmailTemplate",
        })
            yield return new object[] { entity };
    }

    /// <summary>
    /// Plan 11 B3: the entity names of the automatic capture (the audit pages show <c>AuditEntity_{EntityType}</c>): the 25 catalog types that had
    /// no label (the other 20 already had one), the <c>DraftSession</c> of the draft-commit summary row, and <c>Multiple</c>, the entity type of the
    /// cap row (<c>Auto:Bulk</c>), which would otherwise show an English word in the Hebrew pages.
    /// </summary>
    public static IEnumerable<object[]> B3Entities()
    {
        foreach (var entity in new[]
        {
            "ChoreCategory", "ChoreTemplate", "ChoreType", "CompanyMembership", "CompanySettings", "DeskHiddenShiftType",
            "DistributionListMember", "DutyRotationEntry", "FeatureFlag", "HomeTypeOverride", "JobType", "MasterProgramItem",
            "MoleculeApprovalSettings", "MoleculeSettings", "ProgramDay", "RoleTemplate", "RoleTemplateGrant", "ShiftCategory",
            "ShiftGrouping", "ShiftTabCategory", "ShiftTabCompany", "ShiftTabGroup", "ShiftTabShiftType", "SidebarHideRule", "SidebarHideRuleItem", "SwapRequest",
            "TimeOffRequest",
            "DraftSession",
            "Multiple",
        })
            yield return new object[] { entity };
    }

    private static string Value(string resx, string key)
    {
        var match = Regex.Match(resx, "<data name=\"" + Regex.Escape(key) + "\"[^>]*>\\s*<value>(?<v>.*?)</value>", RegexOptions.Singleline);
        return match.Success ? match.Groups["v"].Value : string.Empty;
    }

    [Theory]
    [MemberData(nameof(NewActions))]
    public void TheActionHasAnEnglishAndAHebrewLabel(string action)
    {
        var key = $"AuditAction_{action}";
        var english = Value(CssTestHelpers.ReadRepoFile("Resources", "SharedResources.resx"), key);
        var hebrew = Value(CssTestHelpers.ReadRepoFile("Resources", "SharedResources.he-IL.resx"), key);

        english.Should().NotBeNullOrWhiteSpace($"{key} needs an English label");
        hebrew.Should().NotBeNullOrWhiteSpace($"{key} needs a Hebrew label");
        hebrew.Should().NotBe(english, "the Hebrew label is translated, not a copy of the English one");
    }

    [Theory]
    [MemberData(nameof(D27Entities))]
    [MemberData(nameof(B3Entities))]
    public void TheEntityHasAnEnglishAndAHebrewLabel(string entityType)
    {
        var key = $"AuditEntity_{entityType}";
        var english = Value(CssTestHelpers.ReadRepoFile("Resources", "SharedResources.resx"), key);
        var hebrew = Value(CssTestHelpers.ReadRepoFile("Resources", "SharedResources.he-IL.resx"), key);

        english.Should().NotBeNullOrWhiteSpace($"{key} needs an English label");
        hebrew.Should().NotBeNullOrWhiteSpace($"{key} needs a Hebrew label");
        hebrew.Should().NotBe(english, "the Hebrew label is translated, not a copy of the English one");
        hebrew.Should().NotContain("חברה").And.NotContain("חברות", "Hebrew \"Company\" is דסק, never חברה");
    }

    [Fact]
    public void TheHebrewLabelOfASavedHomeTypeOverride_UsesTheNounOfTheHomeTypesPage()
    {
        // The page calls them "חריגות לפי משתמש" (HomeType_UserOverrides_Toggle); the log must say the same thing, not "דריסה".
        var hebrew = Value(CssTestHelpers.ReadRepoFile("Resources", "SharedResources.he-IL.resx"), "AuditAction_HomeTypeOverrideSaved");

        hebrew.Should().Be("חריגות משתמש בסוג סבב בית נשמרו");
        hebrew.Should().NotContain("דריסה");
    }
}
