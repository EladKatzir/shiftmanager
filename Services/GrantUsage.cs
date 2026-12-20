namespace ShiftManager.Services;

/// <summary>
/// Which grant types NOTHING in the app checks. Giving or removing one of these changes nothing a user can see: no page, service,
/// policy, tag helper or script asks for it. The Owner pages say so next to the grant, so nobody edits the wrong grant believing
/// it gates something (the earlier attempt to widen "who sees users" edited <c>CreateUsers</c>, which is on this list).
///
/// This is a registry, not a guess: <c>GrantUsageRegistryTests</c> scans the source for every grant key (a quoted key in code, a
/// <c>Grant:Key</c> policy, a <c>&lt;require-grant key="..."&gt;</c>) and fails when this list and the code disagree, in either
/// direction. Start checking a grant and the test tells you to take it off the list.
/// </summary>
public static class GrantUsage
{
    public static readonly IReadOnlySet<string> NotChecked = new HashSet<string>(StringComparer.Ordinal)
    {
        "AssignAlhutShifts", "AssignBRShifts", "AssignDeltaShifts", "AssignHanavaShifts",
        "AssignJobTypes", "AssignMoviltechShifts", "AssignNOCChores", "AssignShiklutChores",
        "AssignTechShifts", "AssignTextShifts", "AssignYekevShifts", "CanBeAssignedAlhutShifts",
        "CanBeAssignedBRShifts", "CanBeAssignedDelta", "CanBeAssignedHakamShifts", "CanBeAssignedHanava",
        "CanBeAssignedMoviltech", "CanBeAssignedNOC", "CanBeAssignedShiklut", "CanBeAssignedTextShifts",
        "CanBeAssignedYekev", "CreateChoreTypes", "CreateCompany", "CreateMolecule",
        "CreateUsers", "DeactivateUsers", "EditAreaSettings", "EditDutyPrograms",
        "EditJusticeTargets", "EditUsers", "ExportData", "InitiateSwap",
        "ManageAlhutBlueprints", "ManageAlhutPrograms", "ManageBRBlueprints", "ManageBRPrograms",
        "ManageDeltaBlueprints", "ManageDeltaPrograms", "ManageHakamBlueprints", "ManageHakamPrograms",
        "ManageHanavaBlueprints", "ManageHanavaPrograms", "ManageKatzinBlueprints", "ManageKatzinPrograms",
        "ManageMoviltechBlueprints", "ManageMoviltechPrograms", "ManageNOCBlueprints", "ManageNOCPrograms",
        "ManageShiftCapacity", "ManageShiklutBlueprints", "ManageShiklutPrograms", "ManageTextBlueprints",
        "ManageTextPrograms", "ManageYekevBlueprints", "ManageYekevPrograms", "OverrideVacationLimits",
        "RequestVacation", "ResetPasswords", "SendNotifications", "ViewAlhutShiftCalendar",
        "ViewAllUsers", "ViewAuditLog", "ViewBRShiftCalendar", "ViewCompanyCalendar",
        "ViewCompanyUsers", "ViewDeltaCalendar", "ViewHakamShiftCalendar", "ViewHanavaCalendar",
        "ViewMoviltechCalendar", "ViewNOCCalendar", "ViewReports", "ViewShiklutCalendar",
        "ViewTextShiftCalendar", "ViewUsers", "ViewVacations", "ViewYekevCalendar"
    };

    /// <summary>
    /// Grants some screen decides by DESK only, ignoring the "own job type" narrowing on the row (the Users list, the desk-level checks in
    /// Users / Roles index / Directors / Companies), while other screens do honour it. For these, "own job type only" together with a scope
    /// wider than the person's desk does not mean the same thing everywhere, and the Owner page warns about exactly that.
    /// Shift and analytics grants are not on the list: their screens all honour the job type.
    /// </summary>
    public static readonly IReadOnlySet<string> JobTypeNarrowingIsPartlyIgnored = new HashSet<string>(StringComparer.Ordinal)
    {
        "ManageJoinRequests", "EditCompanyUsers", "EditCompany", "AssignRoles"
    };

    /// <summary>
    /// Grants the app checks WITHOUT looking at where the person holds them (a plain "does this person hold it anywhere" check), so the scope
    /// column on their row changes nothing. The Owner page says "applies everywhere" instead of printing a scope sentence that would be false.
    /// </summary>
    public static readonly IReadOnlySet<string> ScopeIsNotUsed = new HashSet<string>(StringComparer.Ordinal)
    {
        "AdminAccess", "ViewAnalytics", "ViewAllAreas"
    };

    /// <summary>True when at least one place in the app checks this grant type.</summary>
    public static bool IsChecked(string grantKey) => !NotChecked.Contains(grantKey);
}
