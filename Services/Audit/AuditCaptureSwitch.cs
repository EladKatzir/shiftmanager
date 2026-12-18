using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;

namespace ShiftManager.Services.Audit;

/// <summary>
/// PT-26 (B2): whether the automatic audit capture is on. Read by the capture interceptor on EVERY save, so it is a plain in-memory value: no flag
/// query, no database access, no scope. <see cref="AuditCaptureSwitchRefresher"/> keeps it current.
/// </summary>
public interface IAuditCaptureSwitch
{
    /// <summary>True when changes are captured. The switch starts ON.</summary>
    bool IsOn { get; }
}

/// <summary>The singleton behind <see cref="IAuditCaptureSwitch"/>. ON = the feature flag is on (or has no row) AND the appsettings hard-off key is not false.</summary>
public sealed class AuditCaptureSwitch : IAuditCaptureSwitch
{
    private volatile bool _flagOn = true;
    private volatile bool _hardOff;

    public bool IsOn => _flagOn && !_hardOff;

    /// <summary>Applies one reading of the flag and of the appsettings key.</summary>
    public void Update(bool flagOn, bool hardOff)
    {
        _flagOn = flagOn;
        _hardOff = hardOff;
    }

    /// <summary>Applies the appsettings key alone (the flag could not be read: the last flag value stays).</summary>
    public void SetHardOff(bool hardOff) => _hardOff = hardOff;
}

/// <summary>Where the refresher reads the global flag row from.</summary>
public interface IAuditCaptureFlagSource
{
    /// <summary>The global <c>FF_AUDIT_CHANGE_CAPTURE</c> row (no company, no user) or null when there is none. Throws when the database cannot be read.</summary>
    Task<bool?> ReadGlobalAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Reads the table directly, in its own scope. NOT <c>IFeatureFlagService.IsEnabledAsync</c>: that returns FALSE for a missing row (capture would
/// switch itself off on a database that never had the flag) and caches for a minute (up to 90 s of latency on top of the tick).
/// </summary>
public sealed class DbAuditCaptureFlagSource : IAuditCaptureFlagSource
{
    private readonly IServiceScopeFactory _scopes;

    public DbAuditCaptureFlagSource(IServiceScopeFactory scopes) => _scopes = scopes;

    public async Task<bool?> ReadGlobalAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here. FeatureFlags has no tenant filter that matters for this read: the query asks
        // for the ONE global row (CompanyId and UserId both null) by name and returns a single boolean, which is the system-wide capture
        // switch. No tenant data is read and nothing read is returned to a caller other than the switch.
        return await db.FeatureFlags.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.Name == FeatureFlagSeed.Flags.AuditChangeCapture && f.CompanyId == null && f.UserId == null)
            .Select(f => (bool?)f.IsEnabled)
            .FirstOrDefaultAsync(cancellationToken);
    }
}

/// <summary>
/// Keeps <see cref="AuditCaptureSwitch"/> current: it reads ONCE immediately when the host starts, then every 30 seconds. Only the GLOBAL flag row
/// counts (a company or user override is ignored, so every desk is captured or none is). A missing row is ON. Every read is in try/catch: a failure
/// (for example "database is locked") keeps the last value and logs a Warning, because an unhandled exception in a BackgroundService stops the host.
/// The appsettings key <c>Audit:ChangeCapture:Enabled</c> = false switches capture off without the database (for when the database is the problem);
/// it is re-read on every tick and applied before the flag is read.
/// </summary>
public sealed class AuditCaptureSwitchRefresher : BackgroundService
{
    /// <summary>The tick of the refresher.</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(30);

    /// <summary>The appsettings key that switches capture off.</summary>
    public const string HardOffKey = "Audit:ChangeCapture:Enabled";

    private readonly IAuditCaptureFlagSource _source;
    private readonly AuditCaptureSwitch _switch;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AuditCaptureSwitchRefresher> _logger;
    private readonly TimeSpan _interval;
    private bool _flagOn = true;

    public AuditCaptureSwitchRefresher(
        IAuditCaptureFlagSource source,
        AuditCaptureSwitch @switch,
        IConfiguration configuration,
        ILogger<AuditCaptureSwitchRefresher> logger,
        TimeSpan? interval = null)
    {
        _source = source;
        _switch = @switch;
        _configuration = configuration;
        _logger = logger;
        _interval = interval ?? DefaultInterval;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RefreshOnceAsync(stoppingToken);
            using var timer = new PeriodicTimer(_interval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await RefreshOnceAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // The host is stopping.
        }
    }

    /// <summary>One refresh: the appsettings key first (no database), then the flag. Never throws except for cancellation.</summary>
    public async Task RefreshOnceAsync(CancellationToken cancellationToken)
    {
        var hardOff = false;
        try
        {
            hardOff = string.Equals(_configuration[HardOffKey]?.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Audit capture: the appsettings key {Key} could not be read; the last value stays", HardOffKey);
            hardOff = false;
        }
        _switch.SetHardOff(hardOff);

        try
        {
            var global = await _source.ReadGlobalAsync(cancellationToken);
            _flagOn = global ?? true;
            _switch.Update(_flagOn, hardOff);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Keep the last flag value; the host keeps running.
            _logger.LogWarning(ex, "Audit capture: the {Flag} flag could not be read; the switch keeps its last value ({IsOn})",
                FeatureFlagSeed.Flags.AuditChangeCapture, _switch.IsOn);
        }
    }
}
