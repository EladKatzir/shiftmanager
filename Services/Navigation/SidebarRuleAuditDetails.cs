using System.Text.Json;

namespace ShiftManager.Services.Navigation;

/// <summary>
/// The <c>Details</c> JSON of the sidebar-rule audit rows (<c>SidebarRuleSaved</c>, <c>SidebarRuleDeleted</c>): the rule's four
/// filters and its item keys, before and after a change, so the audit log alone can say who hid what for whom (the rule table
/// keeps only the current state and the first creator).
/// <code>{"rule":{"id":3,"name":"...","roleTemplateId":5,"jobTypeId":null,"moleculeId":null,"deskCompanyId":2,"navKeys":["a","b"]},"before":null}</code>
/// </summary>
public static class SidebarRuleAuditDetails
{
    /// <summary>A save: the rule as stored now, and as it was (null for a new rule).</summary>
    public static string ForSave(SidebarRuleSnapshot? before, SidebarRuleSnapshot after) =>
        JsonSerializer.Serialize(new { rule = Shape(after), before = before is null ? null : Shape(before) });

    /// <summary>A delete: the rule as it was.</summary>
    public static string ForDelete(SidebarRuleSnapshot deleted) =>
        JsonSerializer.Serialize(new { rule = Shape(deleted) });

    private static object Shape(SidebarRuleSnapshot rule) => new
    {
        id = rule.Id,
        name = rule.Name,
        roleTemplateId = rule.RoleTemplateId,
        jobTypeId = rule.JobTypeId,
        moleculeId = rule.MoleculeId,
        deskCompanyId = rule.DeskCompanyId,
        navKeys = rule.NavKeys,
    };
}
