namespace ShiftManager.Services;

/// <summary>
/// Keeps every home-rotation user's generated HOME rows reaching <see cref="HomeTypeService.HorizonMonths"/> months ahead:
/// a few minutes after start-up and then once a day, it asks <see cref="IHomeTypeService.TopUpHorizonAsync"/> to extend each
/// user's rows from where they stopped (never into the past, never over a day somebody removed by hand). A failed run is logged and
/// tried again at the next tick; it never stops the host.
/// </summary>
public class HomeRotationTopUpJob : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<HomeRotationTopUpJob> _logger;
    private readonly IConfiguration _configuration;

    public HomeRotationTopUpJob(IServiceScopeFactory scopeFactory, ILogger<HomeRotationTopUpJob> logger, IConfiguration configuration)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _configuration = configuration;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var startupDelay = TimeSpan.FromMinutes(_configuration.GetValue("HomeRotation:TopUpStartupDelayMinutes", 2));
        var interval = TimeSpan.FromHours(_configuration.GetValue("HomeRotation:TopUpIntervalHours", 24));
        _logger.LogInformation("HomeRotationTopUpJob started. First run in {Delay}, then every {Interval}", startupDelay, interval);

        try
        {
            await Task.Delay(startupDelay, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IHomeTypeService>();
            var created = await service.TopUpHorizonAsync(DateOnly.FromDateTime(DateTime.Today));
            _logger.LogInformation("HomeRotationTopUpJob created {Created} HOME row(s)", created);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "HomeRotationTopUpJob run failed; it will try again at the next tick");
        }
    }
}
