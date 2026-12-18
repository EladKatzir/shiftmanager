using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// The daily job that keeps every rotation user's HOME rows generated a few months ahead: each run opens its own scope,
/// asks the service to top up with today's date, and never lets one failed run take the host down.
/// </summary>
public class HomeRotationTopUpJobTests
{
    private static HomeRotationTopUpJob Job(Mock<IHomeTypeService> service)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => service.Object);
        var provider = services.BuildServiceProvider();
        return new HomeRotationTopUpJob(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<HomeRotationTopUpJob>.Instance,
            new ConfigurationBuilder().Build());
    }

    [Fact]
    public async Task RunOnce_CallsTopUpWithToday()
    {
        var service = new Mock<IHomeTypeService>();
        service.Setup(s => s.TopUpHorizonAsync(It.IsAny<DateOnly>())).ReturnsAsync(12);

        await Job(service).RunOnceAsync(CancellationToken.None);

        service.Verify(s => s.TopUpHorizonAsync(DateOnly.FromDateTime(DateTime.Today)), Times.Once);
    }

    [Fact]
    public async Task RunOnce_WhenTheServiceThrows_IsLogged_NotRethrown()
    {
        var service = new Mock<IHomeTypeService>();
        service.Setup(s => s.TopUpHorizonAsync(It.IsAny<DateOnly>())).ThrowsAsync(new InvalidOperationException("db is busy"));

        var act = async () => await Job(service).RunOnceAsync(CancellationToken.None);

        await act.Should().NotThrowAsync("one failed run must not stop the daily loop or the host");
    }

    [Fact]
    public async Task Execute_StopsPromptly_WhenCancelledBeforeTheFirstRun()
    {
        var service = new Mock<IHomeTypeService>();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var job = Job(service);

        await job.StartAsync(cts.Token);
        await job.StopAsync(CancellationToken.None);

        service.Verify(s => s.TopUpHorizonAsync(It.IsAny<DateOnly>()), Times.Never);
    }
}
