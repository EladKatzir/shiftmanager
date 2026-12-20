namespace ShiftManager.Models;

/// <summary>
/// A shipped (seeded) grant of a system role template that the Owner REMOVED on purpose.
///
/// At every start the app inserts the seed rows a template is missing (that is how a new release delivers a new grant to an
/// existing deployment). Without this record, a row the Owner deleted looked "missing" and was put back at the next restart,
/// and every user of the template was re-provisioned with it (finding H7). The boot seeding skips an excluded identity;
/// adding the grant back, or "Restore defaults", deletes the exclusion.
///
/// Identity = (template, grant type, target job type), exactly the unique key of <see cref="RoleTemplateGrant"/>.
/// </summary>
public class RoleTemplateGrantExclusion
{
    public int Id { get; set; }
    public int RoleTemplateId { get; set; }
    public int GrantTypeId { get; set; }
    public int? TargetJobTypeId { get; set; }
    public DateTime RemovedAt { get; set; } = DateTime.UtcNow;
    public int? RemovedByUserId { get; set; }
}
