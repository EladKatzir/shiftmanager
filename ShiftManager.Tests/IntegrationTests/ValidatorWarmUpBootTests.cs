using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Serilog.Core;
using Serilog.Events;
using ShiftManager.Data;
using ShiftManager.Services;

namespace ShiftManager.Tests.IntegrationTests;

/// <summary>
/// C30 - the input validators' compiled regexes are warmed during application start, before the first request, so the
/// first login POST of a cold process does not pay their first-use cost. Booted through the real <c>Program</c> with
/// the same in-memory SQLite as <see cref="ServerBootSmokeTests"/>; own file because that file is edited by other tasks.
/// <c>Program</c> uses <c>UseSerilog(...ReadFrom.Services)</c>, which replaces the Microsoft logger providers, so the
/// log is captured with an <see cref="ILogEventSink"/> registered in the service collection.
/// </summary>
public sealed class ValidatorWarmUpBootTests
{
    private const string ValidatorCategory = "ShiftManager.Services.ValidationService";

    [Fact]
    public void TheValidatorsAreWarmedDuringStartup_BeforeAnyRequest()
    {
        var sink = new CapturingSink();
        using var factory = new WarmUpFactory(sink);

        // Building the host runs Program's startup code (migration, seeding, warm-ups) up to app.Run(); no request is sent.
        _ = factory.Server;

        var entries = sink.Entries.Where(e => e.Category == ValidatorCategory).ToList();
        entries.Should().ContainSingle(e => e.EventId == 19301 && e.Level == LogEventLevel.Information,
            "Program runs IValidationService.WarmUp() once during startup (captured {0} log events in all)", sink.Entries.Count);
        entries.Should().NotContain(e => e.Level >= LogEventLevel.Warning, "a warm-up must not fail or time out");

        sink.Entries.Should().NotContain(e => e.EventId == 91060, "Program's own warm-up failure line must not appear");
        factory.Services.GetRequiredService<IValidationService>().Should().BeOfType<ValidationService>();
    }

    private sealed record Captured(string? Category, LogEventLevel Level, int? EventId, string Message);

    private sealed class CapturingSink : ILogEventSink
    {
        private readonly List<Captured> _entries = new();

        public IReadOnlyList<Captured> Entries
        {
            get { lock (_entries) return _entries.ToList(); }
        }

        public void Emit(LogEvent logEvent)
        {
            string? category = null;
            if (logEvent.Properties.TryGetValue("SourceContext", out var source) && source is ScalarValue { Value: string text })
                category = text;

            int? eventId = null;
            if (logEvent.Properties.TryGetValue("EventId", out var id) && id is StructureValue structure)
            {
                var idProperty = structure.Properties.FirstOrDefault(p => p.Name == "Id");
                if (idProperty?.Value is ScalarValue { Value: int number })
                    eventId = number;
            }

            lock (_entries)
                _entries.Add(new Captured(category, logEvent.Level, eventId, logEvent.RenderMessage()));
        }
    }

    private sealed class WarmUpFactory : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection _keepAlive;
        private readonly string _connectionString;
        private readonly ILogEventSink _sink;

        public WarmUpFactory(ILogEventSink sink)
        {
            _sink = sink;
            _connectionString = $"DataSource=file:validatorwarmup_{Guid.NewGuid():N}?mode=memory&cache=shared";
            _keepAlive = new SqliteConnection(_connectionString);
            _keepAlive.Open(); // the app's own migration runner creates the schema at boot
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = _connectionString,
                    ["HealthChecks:MemoryWarnMB"] = "1000000",
                    ["HealthChecks:MemoryMaxMB"] = "1000000"
                });
            });

            builder.ConfigureServices(services =>
            {
                services.AddSingleton(_sink); // picked up by Program's UseSerilog(... ReadFrom.Services(services))
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<AppDbContext>();
                services.AddDbContext<AppDbContext>(opt => opt.UseSqlite(_connectionString));
            });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _keepAlive.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
