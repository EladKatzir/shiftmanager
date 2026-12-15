using System.ComponentModel.DataAnnotations;

namespace ShiftManager.Models.Navigation;

/// <summary>
/// One sidebar hide rule (R167, PT-19): "for the people these four filters pick, hide these navigation items". A NULL filter
/// means "all". Rules only ever hide (the union of every rule that matches a person is hidden - there is no "show" rule), and
/// hiding is cosmetic: the sidebar and the command palette drop the item, the page still opens by its direct URL and no grant
/// changes.
///
/// <para><b>Global, not tenant-scoped.</b> NOT <c>IBelongsToCompany</c> and no query filter: a rule is an Owner-level setting
/// that covers people of every desk, and the sidebar of a person who looks at another desk (the desk switcher) must still
/// follow the same rules. Writing and reading the rule list sits behind <c>Grant:AdminAccess</c> (the rules page); every
/// person's own sidebar reads only the keys that apply to them.</para>
///
/// <para><b>The four filter columns are plain nullable integers - deliberately NO foreign key.</b> A <c>SetNull</c> key would
/// silently widen a rule to "all" when its role template, job type, molecule or desk is deleted (a rule meant for one desk would
/// start hiding items for everybody); a <c>Restrict</c> key would block those existing delete flows. With no key the stale id
/// simply stays: no person carries it, so the rule matches nobody, and the editor shows the filter as "unknown".</para>
///
/// <para>The person's tuple that the filters are compared with (Q4 = A): <c>AppUser.RoleTemplateId</c>,
/// <c>AppUser.JobTypeId</c>, the HOME desk <c>AppUser.CompanyId</c> and that desk's <c>Company.MoleculeId</c> - never the desk
/// the switcher currently shows, so a person's sidebar does not change when they switch desks.</para>
/// </summary>
public class SidebarHideRule
{
    public int Id { get; set; }

    /// <summary>Role template filter (<c>RoleTemplate.Id</c>); null = all.</summary>
    public int? RoleTemplateId { get; set; }

    /// <summary>Job type filter (<c>JobType.Id</c>); null = all. A person with no job type never matches a non-null filter.</summary>
    public int? JobTypeId { get; set; }

    /// <summary>Molecule filter: the molecule of the person's home desk (<c>Company.MoleculeId</c>); null = all.</summary>
    public int? MoleculeId { get; set; }

    /// <summary>Desk filter: the person's HOME desk (<c>AppUser.CompanyId</c>); null = all.</summary>
    public int? DeskCompanyId { get; set; }

    /// <summary>A label for the editor's rule list.</summary>
    [MaxLength(120)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Who saved the rule first. A plain id with no foreign key (an audit-style stamp: the Admin/Users delete flow
    /// must not meet one more reference to <c>AppUser</c>); the audit log holds the full history.</summary>
    public int? CreatedByUserId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    /// <summary>The navigation items this rule hides.</summary>
    public List<SidebarHideRuleItem> Items { get; set; } = new();
}
