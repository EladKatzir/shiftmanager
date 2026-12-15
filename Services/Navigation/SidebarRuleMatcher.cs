using ShiftManager.Models.Navigation;

namespace ShiftManager.Services.Navigation;

/// <summary>
/// The four values of a person that sidebar rules are matched against (R167, Q4 = A): the primary role template, the job type,
/// and the HOME desk with that desk's molecule - never the desk the switcher is showing. A null value means the person has none.
/// The same shape carries a rule's four filters, where null means "all".
/// </summary>
public readonly record struct SidebarTuple(int? RoleTemplateId, int? JobTypeId, int? MoleculeId, int? DeskCompanyId);

/// <summary>
/// The matching rule of <see cref="SidebarHideRule"/> in one place: a rule matches a person when every NON-null filter equals
/// the person's value. A null filter is "all"; a person whose value is null never equals a non-null filter (a person with no job
/// type is not covered by a job-type rule). <see cref="SidebarRuleService"/> evaluates the same predicate in SQL for a request;
/// <c>SidebarRuleServiceTests</c> pins that both agree on every combination.
/// </summary>
public static class SidebarRuleMatcher
{
    public static bool Matches(SidebarHideRule rule, SidebarTuple person) =>
        Matches(new SidebarTuple(rule.RoleTemplateId, rule.JobTypeId, rule.MoleculeId, rule.DeskCompanyId), person);

    /// <summary>The same rule for the four filters of a rule given as a tuple (null = all).</summary>
    public static bool Matches(SidebarTuple filters, SidebarTuple person) =>
        FilterMatches(filters.RoleTemplateId, person.RoleTemplateId)
        && FilterMatches(filters.JobTypeId, person.JobTypeId)
        && FilterMatches(filters.MoleculeId, person.MoleculeId)
        && FilterMatches(filters.DeskCompanyId, person.DeskCompanyId);

    private static bool FilterMatches(int? filter, int? value) => filter is null || (value is not null && filter == value);
}
