using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Navigation;
using ShiftManager.Models.Support;
using ShiftManager.Services.Audit;
using ShiftManager.Tests.Helpers;
using static ShiftManager.Tests.Helpers.AuditCaptureWorld;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// PT-26 / B2: ADDED rows through the real interceptor, one representative per desk rule, with the request's tenant different from the desk the rule
/// names. The desk, the subject and the store-generated keys of an added entity are only known AFTER the save, so the cases with a parent and a child
/// added in one save (the child's foreign keys are temporary at snapshot time) are the ones that matter.
/// </summary>
public sealed class AuditChangeCaptureAddedRowsTests
{
    /// <summary>What one scenario expects of its single audit row. The delegates read the entities after the save, when their keys are real.</summary>
    private sealed record Expected(string Action, Func<int> Desk, Func<int?> Subject, Func<int?> EntityId, Dictionary<string, Func<int>> After);

    public static IEnumerable<object[]> Scenarios => new[]
    {
        "Company_OwnId_IsItsOwnDesk",
        "ShiftTabShiftType_CompositeKey_WithANewTab_KeysAreInDetails_DeskIsTheTenant",
        "ShiftTabCategory_CompositeKey_WithANewTab_KeysAreInDetails_DeskIsTheTenant",
        "SidebarHideRule_WithADesk_LandsOnThatDesk",
        "SidebarHideRule_WithoutADesk_LandsOnTheTenant",
        "FeatureFlag_CompanyScoped_LandsOnThatDesk_AndNamesItsUser",
        "FeatureFlag_Global_LandsOnTheTenant",
        "NewCompany_AndItsSettings_TheSettingsLandOnTheNewDesk",
        "NewShiftInstance_AndItsAssignment_TheAssignmentNamesTheNewInstanceKey",
        "NewUser_AndItsAssignment_TheAssignmentIsAboutTheNewUser",
    }.Select(s => new object[] { s });

    private static Expected Build(string scenario, AuditCaptureWorld w)
    {
        var ctx = w.Ctx;
        switch (scenario)
        {
            case "Company_OwnId_IsItsOwnDesk":
            {
                w.TenantId = 1;
                var company = new Company { Name = "Desk Three", Slug = "d3", DisplayName = "Desk Three", MoleculeId = 1 };
                ctx.Companies.Add(company);
                return new Expected("Auto:company:Added", () => company.Id, () => null, () => company.Id,
                    new() { ["Id"] = () => company.Id });
            }
            case "ShiftTabShiftType_CompositeKey_WithANewTab_KeysAreInDetails_DeskIsTheTenant":
            {
                w.TenantId = 2;
                var tab = new ShiftTab { MoleculeId = 1, NameEn = "Night", NameHe = "Night" };
                ctx.ShiftTabs.Add(tab);
                ctx.ShiftTabShiftTypes.Add(new ShiftTabShiftType { ShiftTab = tab, ShiftTypeId = ShiftTypeId });
                return new Expected("Auto:ShiftTabShiftType:Added", () => 2, () => null, () => null,
                    new() { ["ShiftTabId"] = () => tab.Id, ["ShiftTypeId"] = () => ShiftTypeId });
            }
            case "ShiftTabCategory_CompositeKey_WithANewTab_KeysAreInDetails_DeskIsTheTenant":
            {
                w.TenantId = 2;
                var tab = new ShiftTab { MoleculeId = 1, NameEn = "Night", NameHe = "Night" };
                var category = new ShiftCategory { MoleculeId = 1, Name = "Yekev", DisplayName = "Yekev" };
                ctx.ShiftTabs.Add(tab);
                ctx.ShiftCategories.Add(category);
                ctx.ShiftTabCategories.Add(new ShiftTabCategory { ShiftTab = tab, ShiftCategory = category });
                return new Expected("Auto:ShiftTabCategory:Added", () => 2, () => null, () => null,
                    new() { ["ShiftTabId"] = () => tab.Id, ["ShiftCategoryId"] = () => category.Id });
            }
            case "SidebarHideRule_WithADesk_LandsOnThatDesk":
            {
                w.TenantId = 1;
                var rule = new SidebarHideRule { Name = "Hide for desk two", DeskCompanyId = 2 };
                ctx.SidebarHideRules.Add(rule);
                return new Expected("Auto:SidebarHideRule:Added", () => 2, () => null, () => rule.Id,
                    new() { ["Id"] = () => rule.Id, ["DeskCompanyId"] = () => 2 });
            }
            case "SidebarHideRule_WithoutADesk_LandsOnTheTenant":
            {
                w.TenantId = 2;
                var rule = new SidebarHideRule { Name = "Hide for everyone" };
                ctx.SidebarHideRules.Add(rule);
                return new Expected("Auto:SidebarHideRule:Added", () => 2, () => null, () => rule.Id,
                    new() { ["Id"] = () => rule.Id });
            }
            case "FeatureFlag_CompanyScoped_LandsOnThatDesk_AndNamesItsUser":
            {
                w.TenantId = 1;
                var flag = new FeatureFlag { Name = "FF_BOOT_TEST", IsEnabled = true, CompanyId = 2, UserId = Subject };
                ctx.FeatureFlags.Add(flag);
                return new Expected("Auto:FeatureFlag:Added", () => 2, () => Subject, () => flag.Id,
                    new() { ["Id"] = () => flag.Id, ["CompanyId"] = () => 2, ["UserId"] = () => Subject });
            }
            case "FeatureFlag_Global_LandsOnTheTenant":
            {
                w.TenantId = 2;
                var flag = new FeatureFlag { Name = "FF_BOOT_TEST_GLOBAL", IsEnabled = true };
                ctx.FeatureFlags.Add(flag);
                return new Expected("Auto:FeatureFlag:Added", () => 2, () => null, () => flag.Id,
                    new() { ["Id"] = () => flag.Id });
            }
            case "NewCompany_AndItsSettings_TheSettingsLandOnTheNewDesk":
            {
                w.TenantId = 1;
                var company = new Company { Name = "Desk Four", Slug = "d4", DisplayName = "Desk Four", MoleculeId = 1 };
                var settings = new CompanySettings { Company = company, RestHoursOverride = 9 };
                ctx.Companies.Add(company);
                ctx.CompanySettings.Add(settings);
                return new Expected("Auto:CompanySettings:Added", () => company.Id, () => null, () => settings.Id,
                    new() { ["CompanyId"] = () => company.Id, ["Id"] = () => settings.Id });
            }
            case "NewShiftInstance_AndItsAssignment_TheAssignmentNamesTheNewInstanceKey":
            {
                w.TenantId = 2;
                var instance = new ShiftInstance { CompanyId = 1, ShiftTypeId = ShiftTypeId, WorkDate = new DateOnly(2027, 2, 1), Name = "Parent", StaffingRequired = 1 };
                var assignment = new ShiftAssignment { ShiftInstance = instance, UserId = Third, CompanyId = 1 };
                ctx.ShiftInstances.Add(instance);
                ctx.ShiftAssignments.Add(assignment);
                return new Expected("Auto:ShiftAssignment:Added", () => 1, () => Third, () => assignment.Id,
                    new() { ["ShiftInstanceId"] = () => instance.Id, ["Id"] = () => assignment.Id });
            }
            case "NewUser_AndItsAssignment_TheAssignmentIsAboutTheNewUser":
            {
                w.TenantId = 2;
                var user = new AppUser { Email = "newbie@test", DisplayName = "Newbie", CompanyId = 1, IsActive = true };
                var assignment = new ShiftAssignment { ShiftInstanceId = InstanceId, User = user, CompanyId = 1 };
                ctx.Users.Add(user);
                ctx.ShiftAssignments.Add(assignment);
                return new Expected("Auto:ShiftAssignment:Added", () => 1, () => user.Id, () => assignment.Id,
                    new() { ["UserId"] = () => user.Id });
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task AnAddedEntity_GetsItsDesk_ItsSubject_AndItsStoreGeneratedKeys_FromTheRowAfterTheSave(string scenario)
    {
        await using var w = await CreateAsync();
        var expected = Build(scenario, w);

        await w.Ctx.SaveChangesAsync();

        var rows = (await w.AutoRows()).Where(r => r.Action == expected.Action).ToList();
        var row = rows.Should().ContainSingle($"{scenario} adds one {expected.Action}").Subject;
        row.CompanyId.Should().Be(expected.Desk(), "the desk comes from the entity (or the tenant when it names none), read after the save");
        row.SubjectUserId.Should().Be(expected.Subject());
        row.EntityId.Should().Be(expected.EntityId());
        var after = AuditChangeDetails.TryParse(row.Details)!.After;
        foreach (var (name, value) in expected.After)
            after[name].GetInt32().Should().Be(value(), $"after.{name} is the real value, not the temporary one the snapshot saw");
        after.Values.Where(v => v.ValueKind == System.Text.Json.JsonValueKind.Number).Select(v => v.GetInt64())
            .Should().OnlyContain(n => n >= 0, "no temporary (negative) key ever reaches a stored row");
    }
}
