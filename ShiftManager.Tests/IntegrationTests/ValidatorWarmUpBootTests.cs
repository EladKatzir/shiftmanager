using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ShiftManager.Data;
using ShiftManager.Services;

namespace ShiftManager.Tests.IntegrationTests;

/// <summary>
/// C30 - the input validators' compiled regexes are warmed during application start, before the first request, so the
/// first login POST of a cold process does not pay their first-use cost. Booted through the real <c>Program</c> with
/// the same in-memory SQLite as <see cref="ServerBootSmokeTests"/>; own file because that file is edited by other tasks.
/// </summary>
public sealed class ValidatorWarmUpBootTests
{
    private const string ValidatorCategory = "ShiftManager.Services.ValidationService";

    [Fact]
    public void TheValidatorsAreWarmedDuringStartup_BeforeAnyRequest()
    {
        var provider = new CapturingProvider();
        using var factory = new WarmUpFactory(provider);

        // Building the host runs Program's startup code (migration, seeding, warm-ups) up to app.Run(); no request is sent.
        _ = factory.Server;

        var entries = provider.Entries.Where(e => e.Category == ValidatorCategory).ToList();
        entries.Should().ContainSingle(e => e.EventId == 19301 && e.Level == LogLevel.Information,
            "Program runs IValidationService.WarmUp() once during startup");
        entries.Should().NotContain(e => e.Level >= LogLevel.Warning, "a warm-up must not fail or time out");

        factory.Services.GetRequiredService<IValidationService>().Should().BeOfType<ValidationService>();
    }

    private sealed record Captured(string Category, LogLevel Level, int EventId, string Message);

    private sealed class CapturingProvider : ILoggerProvider
    {
        private readonly List<Captured> _entries = new();

        public IReadOnlyList<Captured> Entries
        {
            get { lock (_entries) return _entries.ToList(); }
        }

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

        public void Dispose()
        {
        }

        private void Add(Captured entry)
        {
            lock (_entries) _entries.Add(entry);
        }

        private sealed class CapturingLogger : ILogger
        {
            private readonly CapturingProvider _owner;
            private readonly string _category;

            public CapturingLogger(CapturingProvider owner, string category)
            {
                _owner = owner;
                _category = category;
            }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                _owner.Add(new Captured(_category, logLevel, eventId.Id, formatter(state, exception)));
        }
    }

    private sealed class WarmUpFactory : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection _keepAlive;
        private readonly string _connectionString;
        private readonly ILoggerProvider _provider;

        public WarmUpFactory(ILoggerProvider provider)
        {
            _provider = provider;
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

            builder.ConfigureLogging(logging => logging.AddProvider(_provider));

            builder.ConfigureServices(services =>
            {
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
