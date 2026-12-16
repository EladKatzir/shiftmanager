namespace ShiftManager.Models;

/// <summary>The explicit switch of an <see cref="UserOnDutyPool"/> row.</summary>
public enum OnCallPoolMode
{
    /// <summary>Switched off: not counted for this duty type, until a later assignment (made after the switch) brings the person back.</summary>
    Off = 0,

    /// <summary>Switched on: counted for this duty type, with or without any assignment.</summary>
    On = 1,
}

/// <summary>
/// Whether a person is counted in the Justice on-call tab for one duty type (plan 3, 4.6). It is global like <see cref="OnDuty"/>: NOT
/// <c>IBelongsToCompany</c> and no query filter.
///
/// <para>The row is only an explicit switch (the "On-call pool" column of Admin/Users). With no row, the pool is derived from the
/// assignment history: a person is in the pool of a duty type from their first assignment of it. So the table is empty after the
/// migration and the feature works on day one without a back-fill (see <c>OnCallPool</c>).</para>
/// </summary>
public class UserOnDutyPool
{
    public int Id { get; set; }

    /// <summary>The person. FK Users(Id), ON DELETE CASCADE: deleting the user takes their switches.</summary>
    public int UserId { get; set; }

    public AppUser User { get; set; } = null!;

    /// <summary>
    /// The duty type: an <see cref="Support.OnDutyType"/> value (0 Hakam, 1 Lead) or an <see cref="OnDutyTypeConfig.TypeValue"/>. NOT a foreign
    /// key: the built-in types have no config row.
    /// </summary>
    public int TypeValue { get; set; }

    public OnCallPoolMode Mode { get; set; }

    /// <summary>When the switch was set, UTC. Compared with <see cref="OnDuty.CreatedAt"/> (UTC): an assignment made after it overrides an Off.</summary>
    public DateTime SetAt { get; set; }

    /// <summary>Who set it (audit only). FK Users(Id), ON DELETE SET NULL: deleting that person keeps the switch.</summary>
    public int? SetByUserId { get; set; }
}
