namespace ShiftManager.Services;

/// <summary>
/// Service for purging historical data with safety mechanisms
/// </summary>
public interface IPurgeService
{
    /// <summary>
    /// Purge historical data with safety checks
    /// </summary>
    Task<PurgeResult> PurgeDataAsync(PurgeRequest request);

    /// <summary>
    /// Validate typed confirmation matches expected format
    /// </summary>
    bool ValidateConfirmation(string confirmation, string companyName, DateOnly cutoffDate);
}

/// <summary>
/// Request to purge historical data
/// </summary>
public class PurgeRequest
{
    public DateOnly CutoffDate { get; set; }
    public ArchiveDataTypes Types { get; set; }
    public string TypedConfirmation { get; set; } = string.Empty;
    public bool ArchiveConfirmed { get; set; }
    public bool RunVacuum { get; set; }
    public bool HardDeleteOnDuty { get; set; } // Owner-only checkbox
}

/// <summary>
/// Result of purge operation
/// </summary>
public class PurgeResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public string BackupPath { get; set; } = string.Empty;
    public Dictionary<string, int> DeletedCounts { get; set; } = new();

    /// <summary>
    /// C19-1: records that were NOT deleted although they fall inside the purge window, by record type
    /// (<c>ShiftInstances</c>, <c>OfflineShifts</c>): shift instances that still carry another desk's assignments, which
    /// are not in this desk's archive. Kept apart from <see cref="DeletedCounts"/> on purpose (the Data Lifecycle page
    /// lists and sums every <see cref="DeletedCounts"/> entry as "deleted"). A type with nothing kept has no entry.
    /// </summary>
    public Dictionary<string, int> KeptCounts { get; set; } = new();
    public long DbSizeBeforeBytes { get; set; }
    public long DbSizeAfterBytes { get; set; }
    public TimeSpan Duration { get; set; }
}
