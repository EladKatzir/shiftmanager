namespace ShiftManager.Services.Housekeeping;

/// <summary>
/// PT-27 (Q1 c = A): what the storage housekeeping does. Shipped as <see cref="DryRun"/>: the owner reads the first report, then
/// sets <c>Housekeeping:Mode</c> to <see cref="Apply"/>.
/// </summary>
public enum HousekeepingMode
{
    /// <summary>Nothing runs.</summary>
    Off = 0,

    /// <summary>Archives are written and verified; nothing is deleted. Reports what <see cref="Apply"/> would do.</summary>
    DryRun = 1,

    /// <summary>Archives are written and verified, then exactly the archived rows are deleted.</summary>
    Apply = 2,
}

/// <summary>PT-30 (Q28 = A): whether the nightly run vacuums the database after a run that deleted rows.</summary>
public enum HousekeepingVacuumMode
{
    Off = 0,
    Monthly = 1,
}
