using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace ShiftManager.Services.Housekeeping;

/// <summary>
/// PT-27/28/30: the <c>Housekeeping</c> configuration section. A missing or unreadable value takes its (safe) default; an unknown
/// <c>Mode</c> is read as <see cref="HousekeepingMode.DryRun"/>, never as <see cref="HousekeepingMode.Apply"/>.
/// </summary>
/// <param name="Mode">Off | DryRun | Apply (default DryRun).</param>
/// <param name="RunAt">Local time of the nightly run (default 03:30, after the 03:00 backup).</param>
/// <param name="ArchiveDirectory">Where the monthly zips go (default <c>&lt;content root&gt;\Archives\housekeeping</c>).</param>
/// <param name="Vacuum">Off | Monthly (default Monthly).</param>
/// <param name="VacuumWindowStart">The nightly VACUUM only starts inside this local window (default 03:30).</param>
/// <param name="VacuumWindowEnd">End of the window (default 05:00).</param>
/// <param name="NotificationRetentionDays">Read notifications older than this are deleted (default 90).</param>
/// <param name="RevisionsKept">Note / free-text revisions: the newest N of each note are always kept (default 20).</param>
/// <param name="RevisionRetentionDays">Revisions edited within this many days are always kept (default 90).</param>
/// <param name="TelemetryRetentionDays">Client telemetry older than this is deleted (default 30; moved here from the notification job).</param>
public sealed record HousekeepingOptions(
    HousekeepingMode Mode,
    TimeOnly RunAt,
    string ArchiveDirectory,
    HousekeepingVacuumMode Vacuum,
    TimeOnly VacuumWindowStart,
    TimeOnly VacuumWindowEnd,
    int NotificationRetentionDays = 90,
    int RevisionsKept = 20,
    int RevisionRetentionDays = 90,
    int TelemetryRetentionDays = 30)
{
    public const string ConfigSection = "Housekeeping";

    public static readonly TimeOnly DefaultRunAt = new(3, 30);
    public static readonly TimeOnly DefaultVacuumWindowStart = new(3, 30);
    public static readonly TimeOnly DefaultVacuumWindowEnd = new(5, 0);

    /// <summary>Reads the section; <paramref name="contentRootPath"/> anchors the default and any relative archive directory.</summary>
    public static HousekeepingOptions From(IConfiguration configuration, string contentRootPath)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        string? Get(string key) => configuration[$"{ConfigSection}:{key}"];

        var archiveDirectory = Get("ArchiveDirectory");
        archiveDirectory = string.IsNullOrWhiteSpace(archiveDirectory)
            ? Path.Combine(contentRootPath, "Archives", "housekeeping")
            : Path.GetFullPath(archiveDirectory.Trim(), contentRootPath);

        return new HousekeepingOptions(
            ParseMode(Get("Mode")),
            ParseTime(Get("RunAt"), DefaultRunAt),
            archiveDirectory,
            ParseVacuum(Get("Vacuum")),
            ParseWindow(Get("VacuumWindow"), DefaultVacuumWindowStart, DefaultVacuumWindowEnd).Start,
            ParseWindow(Get("VacuumWindow"), DefaultVacuumWindowStart, DefaultVacuumWindowEnd).End,
            ParseCount(Get("NotificationRetentionDays"), 90),
            ParseCount(Get("RevisionsKept"), 20),
            ParseCount(Get("RevisionRetentionDays"), 90),
            ParseCount(Get("TelemetryRetentionDays"), 30));
    }

    public static HousekeepingMode ParseMode(string? value) =>
        value is not null && Enum.TryParse<HousekeepingMode>(value.Trim(), ignoreCase: true, out var mode) && Enum.IsDefined(mode)
            ? mode
            : HousekeepingMode.DryRun;

    public static HousekeepingVacuumMode ParseVacuum(string? value) =>
        value is not null && Enum.TryParse<HousekeepingVacuumMode>(value.Trim(), ignoreCase: true, out var mode) && Enum.IsDefined(mode)
            ? mode
            : HousekeepingVacuumMode.Monthly;

    private static TimeOnly ParseTime(string? value, TimeOnly fallback) =>
        TimeOnly.TryParseExact(value?.Trim(), new[] { "HH:mm", "H:mm", "HH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : fallback;

    /// <summary>"HH:mm-HH:mm" (also with an en dash); anything else is the default window.</summary>
    private static (TimeOnly Start, TimeOnly End) ParseWindow(string? value, TimeOnly defaultStart, TimeOnly defaultEnd)
    {
        var parts = value?.Replace('–', '-').Split('-', StringSplitOptions.TrimEntries);
        if (parts is { Length: 2 }
            && TimeOnly.TryParseExact(parts[0], new[] { "HH:mm", "H:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            && TimeOnly.TryParseExact(parts[1], new[] { "HH:mm", "H:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var end)
            && start < end)
            return (start, end);
        return (defaultStart, defaultEnd);
    }

    private static int ParseCount(string? value, int fallback) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 1 ? n : fallback;
}

/// <summary>
/// The live <see cref="HousekeepingOptions"/>: read from configuration at every use, so that flipping <c>Housekeeping:Mode</c> in
/// <c>appsettings</c> (reloaded by the host) takes effect without a code change.
/// </summary>
public sealed class HousekeepingSettings
{
    private readonly IConfiguration _configuration;
    private readonly string _contentRootPath;

    public HousekeepingSettings(IConfiguration configuration, string contentRootPath)
    {
        _configuration = configuration;
        _contentRootPath = contentRootPath;
    }

    public HousekeepingOptions Current => HousekeepingOptions.From(_configuration, _contentRootPath);
}
