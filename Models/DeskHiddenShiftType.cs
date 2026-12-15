namespace ShiftManager.Models;

/// <summary>
/// PT-07 (R164, PD-4): "Hide from my calendar" - this desk's Shifts calendars no longer draw the shift type. One row per
/// (desk, shift type); the desk is the viewer's CURRENT desk (the tenant the row is stamped with and filtered by), so another
/// desk of the same molecule still sees the shift type. A hidden shift type that carries an assignment (live, or staged in the
/// viewer's draft) in the viewed period is drawn anyway, and the calendar annotation rules keep reading the unfiltered set (a
/// note on a hidden row stays valid) - see <c>IDeskShiftVisibilityService</c>.
/// <para>Deleting the shift type deletes its hide rows (cascade), and so does deleting the desk. <see cref="HiddenByUserId"/> is a
/// plain stamp with no foreign key (the user-delete flow meets no new reference; the audit log holds the history).</para>
/// </summary>
public class DeskHiddenShiftType : IBelongsToCompany
{
    public int Id { get; set; }

    /// <summary>The desk that hid the shift type (stamped by the tenant, never by the request).</summary>
    public int CompanyId { get; set; }

    public int ShiftTypeId { get; set; }

    /// <summary>Who hid it (an id stamp, no foreign key).</summary>
    public int HiddenByUserId { get; set; }

    public DateTime HiddenAt { get; set; } = DateTime.UtcNow;

    public ShiftType ShiftType { get; set; } = null!;
}
