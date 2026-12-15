using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShiftManager.Data;

namespace ShiftManager.Services.Housekeeping;

/// <summary>
/// PT-27: the nightly storage housekeeping (Q25, Q26, Q1 c). At <c>Housekeeping:RunAt</c> (default 03:30, after the 03:00 backup):
/// <list type="bullet">
/// <item>on days 1 to 7 of a month it archives every month older than the previous one (so a month a stopped server missed is caught up);</item>
/// <item>every night it runs the 30-day client-telemetry cleanup (moved here from the notification job, which only ran while the daily
/// notification flag was on);</item>
/// <item>it writes one <c>HousekeepingRun</c> audit row under an explicit desk id.</item>
/// </list>
/// <c>Housekeeping:Mode</c> decides what happens to the archived rows: Off does nothing, DryRun (the shipped default) writes and verifies
/// the zips and deletes nothing, Apply deletes exactly the archived rows. The same instance serves the Owner page's "Run dry-run now"
/// button, so only one run is ever in progress.
/// </summary>
public sealed class DataHousekeepingJob : BackgroundService, IHousekeepingRunner
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IMonthlyArchiver _archiver;
    private readonly INotificationCleanup _notifications;
    private readonly IDatabaseVacuum _vacuum;
    private readonly HousekeepingSettings _settings;
    private readonly ISystemAuditWriter _audit;
    private readonly ILogger<DataHousekeepingJob> _logger;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _running = new(1, 1);

    // What the audit rows and the run report say about a failure: that it happened, never the exception text (an I/O message names a server
    // path, and these rows are read by a desk's admins). The exception itself, with the path, is in the server log.
    private const string SeeLog = "see the server log";
    private const string VacuumFailureText = "The vacuum failed; the server log has the reason.";
    private HousekeepingRunReport? _last;
    private DateOnly? _lastScheduledDay;

    public DataHousekeepingJob(
        IServiceScopeFactory scopes,
        IMonthlyArchiver archiver,
        INotificationCleanup notifications,
        IDatabaseVacuum vacuum,
        HousekeepingSettings settings,
        ISystemAuditWriter audit,
        ILogger<DataHousekeepingJob> logger,
        TimeProvider? time = null)
    {
        _scopes = scopes;
        _archiver = archiver;
        _notifications = notifications;
        _vacuum = vacuum;
        _settings = settings;
        _audit = audit;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public HousekeepingRunReport? LastReport => Volatile.Read(ref _last);

    /// <summary>The wait from <paramref name="localNow"/> until the next <paramref name="runAt"/> (today's if still ahead, else tomorrow's).</summary>
    public static TimeSpan DelayUntilNextRun(DateTime localNow, TimeOnly runAt)
    {
        var next = localNow.Date + runAt.ToTimeSpan();
        if (next <= localNow)
            next = next.AddDays(1);
        return next - localNow;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = _settings.Current;
        HousekeepingLog.JobStarted(_logger, options.Mode.ToString(), options.RunAt.ToString("HH:mm", CultureInfo.InvariantCulture), options.ArchiveDirectory);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var delay = DelayUntilNextRun(_time.GetLocalNow().DateTime, _settings.Current.RunAt);
                await Task.Delay(delay, _time, stoppingToken).ConfigureAwait(false);

                // A timer that fires a few milliseconds early would otherwise run the night twice.
                var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
                if (_lastScheduledDay == today)
                    continue;
                _lastScheduledDay = today;

                await RunAsync(HousekeepingRunKind.Scheduled, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                HousekeepingLog.SchedulingLoopError(_logger, ex);
                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    public async Task<HousekeepingRunReport> RunAsync(HousekeepingRunKind kind, CancellationToken ct = default)
    {
        var options = _settings.Current;
        var mode = kind == HousekeepingRunKind.ManualDryRun ? HousekeepingMode.DryRun : options.Mode;
        var report = new HousekeepingRunReport { Mode = mode, Kind = kind, StartedUtc = _time.GetUtcNow().UtcDateTime };

        if (mode == HousekeepingMode.Off)
            return NotRun(report, "Housekeeping:Mode is Off.");
        if (!await _running.WaitAsync(0, ct).ConfigureAwait(false))
            return NotRun(report, "A housekeeping run is already in progress.");

        var clock = Stopwatch.StartNew();
        try
        {
            var localNow = _time.GetLocalNow();
            if (kind == HousekeepingRunKind.ManualDryRun || localNow.Day <= 7)
                await ArchivePassAsync(report, mode, ct).ConfigureAwait(false);

            await NotificationsAsync(report, mode, ct).ConfigureAwait(false);

            if (kind == HousekeepingRunKind.Scheduled)
            {
                await TelemetryAsync(report, options, ct).ConfigureAwait(false);
                await VacuumIfDueAsync(report, options, ct).ConfigureAwait(false);
            }

            report.Ran = true;
        }
        finally
        {
            report.Duration = clock.Elapsed;
            _running.Release();
        }

        await _audit.WriteAsync(BuildAuditEntry(report), ct).ConfigureAwait(false);
        Volatile.Write(ref _last, report);
        HousekeepingLog.RunFinished(_logger, kind.ToString(), mode.ToString(), report.Archives.Count(a => a.ZipPath != null), report.RowsDeleted, report.Errors.Count, report.Duration.TotalSeconds);
        return report;
    }

    public async Task<VacuumResult> VacuumNowAsync(CancellationToken ct = default)
    {
        if (!await _running.WaitAsync(0, ct).ConfigureAwait(false))
            return VacuumResult.Skipped(VacuumSkipReason.AlreadyRunning, 0, "A housekeeping run is already in progress.");

        try
        {
            VacuumResult result;
            var clock = Stopwatch.StartNew();
            try
            {
                result = await _vacuum.VacuumAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                HousekeepingLog.StepFailed(_logger, ex, "Vacuum");
                result = VacuumResult.Failed(0, clock.Elapsed, VacuumFailureText);
            }

            await RecordVacuumAsync(result, "manual", ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _running.Release();
        }
    }

    private HousekeepingRunReport NotRun(HousekeepingRunReport report, string reason)
    {
        report.NotRunReason = reason;
        HousekeepingLog.RunSkipped(_logger, reason);
        return report;
    }

    /// <summary>
    /// Every archivable month of every archived table (the log tables, and the revisions of Free Texts and cell notes), oldest first.
    /// A month that fails is reported and the rest go on.
    /// </summary>
    private async Task ArchivePassAsync(HousekeepingRunReport report, HousekeepingMode mode, CancellationToken ct)
    {
        foreach (var spec in HousekeepingTables.All)
        {
            IReadOnlyList<string> months;
            try
            {
                months = await _archiver.GetArchivableMonthsAsync(spec.Table, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                HousekeepingLog.StepFailed(_logger, ex, spec.FolderName);
                report.Errors.Add($"{spec.FolderName}: could not list the months to archive ({SeeLog})");
                continue;
            }

            foreach (var month in months)
            {
                if (!TryParseMonth(month, out var year, out var monthNumber))
                {
                    report.Errors.Add($"{spec.FolderName}: unreadable month '{month}'");
                    continue;
                }

                var result = await _archiver.ArchiveMonthAsync(spec.Table, year, monthNumber, mode, ct).ConfigureAwait(false);
                report.Archives.Add(result);
                if (result.Error != null)
                    report.Errors.Add($"{spec.FolderName} {result.Month}: {result.Error}");
            }
        }
    }

    private async Task NotificationsAsync(HousekeepingRunReport report, HousekeepingMode mode, CancellationToken ct)
    {
        try
        {
            report.Notifications = await _notifications.RunAsync(mode, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            HousekeepingLog.StepFailed(_logger, ex, "Notifications");
            report.Errors.Add($"Notification cleanup failed ({SeeLog})");
        }

        ct.ThrowIfCancellationRequested();
    }

    private async Task TelemetryAsync(HousekeepingRunReport report, HousekeepingOptions options, CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var telemetry = scope.ServiceProvider.GetRequiredService<IClientTelemetryService>();
            report.Telemetry = await telemetry.CleanupOldDataAsync(options.TelemetryRetentionDays).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            HousekeepingLog.StepFailed(_logger, ex, "ClientTelemetry");
            report.Errors.Add($"Telemetry cleanup failed ({SeeLog})");
        }

        ct.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// The monthly vacuum (Q28 A): after a scheduled Apply run that deleted rows, inside the window, once per calendar month. A skipped or
    /// failed vacuum does not count as the month's, so the next deleting night tries again.
    /// </summary>
    private async Task VacuumIfDueAsync(HousekeepingRunReport report, HousekeepingOptions options, CancellationToken ct)
    {
        if (report.Mode != HousekeepingMode.Apply || options.Vacuum != HousekeepingVacuumMode.Monthly)
            return;
        if (report.RowsDeleted + (report.Notifications?.Deleted ?? 0) == 0)
            return;

        var localNow = _time.GetLocalNow();
        var timeOfDay = TimeOnly.FromDateTime(localNow.DateTime);
        if (timeOfDay < options.VacuumWindowStart || timeOfDay >= options.VacuumWindowEnd)
        {
            HousekeepingLog.RunSkipped(_logger, "The vacuum is due but it is outside the vacuum window.");
            return;
        }

        try
        {
            if (await VacuumedInMonthAsync(MonthMarker(localNow.DateTime), ct).ConfigureAwait(false))
                return;

            var result = await _vacuum.VacuumAsync(ct).ConfigureAwait(false);
            report.Vacuum = result;
            await RecordVacuumAsync(result, "scheduled", ct).ConfigureAwait(false);
            if (result.Outcome == VacuumOutcome.Failed)
                report.Errors.Add($"Vacuum failed ({SeeLog})");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            HousekeepingLog.StepFailed(_logger, ex, "Vacuum");
            report.Errors.Add($"Vacuum failed ({SeeLog})");
        }
    }

    /// <summary>The marker a <c>HousekeepingVacuum</c> audit row carries in its Details: the local calendar month by this job's clock.</summary>
    private static string MonthMarker(DateTime local) => string.Create(CultureInfo.InvariantCulture, $"month={local:yyyy-MM}");

    private async Task<bool> VacuumedInMonthAsync(string marker, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // SECURITY-AUDITED: reads only whether a system audit row of this one action exists for this month; the row belongs to whichever
        // desk the system writer chose, so the desk filter must not hide it. Nothing from the row is returned.
        return await db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.Action == "HousekeepingVacuum" && a.Details == marker, ct).ConfigureAwait(false);
    }

    /// <summary>A vacuum that worked marks the month (<c>HousekeepingVacuum</c>); one that failed is audited on its own; a skip is only logged and shown.</summary>
    private async Task RecordVacuumAsync(VacuumResult result, string how, CancellationToken ct)
    {
        if (result.Outcome == VacuumOutcome.Done)
        {
            var description = string.Create(CultureInfo.InvariantCulture,
                $"Housekeeping vacuum ({how}): database file {result.BytesBefore} -> {result.BytesAfter} bytes in {result.Duration.TotalSeconds:F1} s");
            await _audit.WriteAsync(new AuditEntry("HousekeepingVacuum", "Housekeeping", null, description, MonthMarker(_time.GetLocalNow().DateTime)), ct).ConfigureAwait(false);
        }
        else if (result.Outcome == VacuumOutcome.Failed)
        {
            var description = string.Create(CultureInfo.InvariantCulture, $"Housekeeping vacuum failed ({how}) after {result.Duration.TotalSeconds:F1} s; the database was not changed");
            await _audit.WriteAsync(new AuditEntry("HousekeepingVacuumFailed", "Housekeeping", null, description, VacuumFailureText), ct).ConfigureAwait(false);
        }
    }

    private static bool TryParseMonth(string text, out int year, out int month)
    {
        year = month = 0;
        return text.Length == 7 && text[4] == '-'
            && int.TryParse(text.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out year)
            && int.TryParse(text.AsSpan(5, 2), NumberStyles.None, CultureInfo.InvariantCulture, out month);
    }

    /// <summary>The audit row: names, months and counts only, never a row's contents.</summary>
    private static AuditEntry BuildAuditEntry(HousekeepingRunReport report)
    {
        var how = report.Kind == HousekeepingRunKind.ManualDryRun ? $"manual, {report.Mode}" : report.Mode.ToString();
        var description = string.Create(CultureInfo.InvariantCulture,
            $"Housekeeping run ({how}): {report.Archives.Count(a => a.ZipPath != null)} month(s) archived, {report.RowsDeleted} row(s) deleted, {report.Errors.Count} problem(s)");

        var details = new StringBuilder();
        foreach (var a in report.Archives)
        {
            details.Append(string.Create(CultureInfo.InvariantCulture, $"{a.Table} {a.Month}: {a.Rows} row(s), {a.Deleted} deleted"));
            if (a.ZipPath != null)
                details.Append(", ").Append(Path.GetFileName(a.ZipPath));
            details.AppendLine();
        }

        if (report.Vacuum is { } v)
        {
            details.AppendLine(v.Outcome switch
            {
                VacuumOutcome.Done => string.Create(CultureInfo.InvariantCulture, $"Vacuum: done, {v.BytesBefore} -> {v.BytesAfter} bytes in {v.Duration.TotalSeconds:F1} s"),
                VacuumOutcome.Skipped => $"Vacuum: skipped ({v.Skip}: {v.Detail})",
                _ => $"Vacuum: failed ({SeeLog})",
            });
        }

        if (report.Notifications is { } n)
            details.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Notifications: {n.Eligible} read notification(s) past the retention, {n.Deleted} deleted"));
        if (report.Telemetry is { } t)
            details.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Telemetry: {t.Events} event(s), {t.Errors} error(s), {t.Metrics} metric(s) removed"));
        foreach (var error in report.Errors)
            details.Append("Problem: ").AppendLine(error);

        var text = details.ToString().TrimEnd();
        if (text.Length > 4000)
            text = text[..4000] + "...";
        return new AuditEntry("HousekeepingRun", "Housekeeping", null, description, text.Length == 0 ? null : text);
    }
}
