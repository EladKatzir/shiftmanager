using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Models.Api;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Services.Housekeeping;

namespace ShiftManager.Tests.Helpers;

/// <summary>A clock the test sets.</summary>
public sealed class FixedTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    public FixedTimeProvider(DateTime utc) => _now = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));

    public void Set(DateTime utc) => _now = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));

    public override DateTimeOffset GetUtcNow() => _now;
}

/// <summary>
/// PT-27/28/30: a real SQLite database (in memory, production schema), a throw-away archive folder under %TEMP%\pts9, a fixed
/// clock and the service provider the housekeeping classes resolve their <see cref="AppDbContext"/> from.
/// </summary>
public sealed class HousekeepingWorld : IAsyncDisposable
{
    public static readonly DateTime DefaultNow = new(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);

    private readonly ServiceProvider _provider;

    private HousekeepingWorld(
        SqliteDbContextFixture fixture, string root, FixedTimeProvider time, IConfiguration configuration, ServiceProvider provider, int deskId, Mock<IClientTelemetryService> telemetry)
    {
        Fixture = fixture;
        Telemetry = telemetry;
        Vacuum = new Mock<IDatabaseVacuum>();
        Vacuum.Setup(v => v.VacuumAsync(It.IsAny<CancellationToken>())).ReturnsAsync(VacuumResult.Done(1_000_000, 600_000, TimeSpan.FromSeconds(2)));
        Root = root;
        Time = time;
        Configuration = configuration;
        _provider = provider;
        DeskId = deskId;
        Settings = new HousekeepingSettings(configuration, root);
    }

    public SqliteDbContextFixture Fixture { get; }

    public string Root { get; }

    public string ArchiveRoot => Path.Combine(Root, "Archives", "housekeeping");

    public FixedTimeProvider Time { get; }

    /// <summary>The vacuum the jobs of this world call (a double: the real file-level vacuum is tested on its own temp database).</summary>
    public Mock<IDatabaseVacuum> Vacuum { get; }

    /// <summary>The UTC instant of a local wall-clock time (the housekeeping window and day rules use the machine's local time).</summary>
    public static DateTime LocalToUtc(int year, int month, int day, int hour, int minute) =>
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified), TimeZoneInfo.Local);

    public IConfiguration Configuration { get; }

    public HousekeepingSettings Settings { get; }

    public int DeskId { get; }

    /// <summary>The client-telemetry service the job's scope resolves (cleanup returns 0/0/0 unless a test sets it up otherwise).</summary>
    public Mock<IClientTelemetryService> Telemetry { get; }

    public IServiceProvider Services => _provider;

    public IServiceScopeFactory Scopes => _provider.GetRequiredService<IServiceScopeFactory>();

    public static async Task<HousekeepingWorld> CreateAsync(DateTime? nowUtc = null, Dictionary<string, string?>? config = null, Action<IServiceCollection>? configure = null)
    {
        var fixture = await SqliteDbContextFixture.CreateAsync();
        var root = Path.Combine(Path.GetTempPath(), "pts9", "hk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        var company = new Company { Name = "Desk A", Slug = "desk-a", DisplayName = "Desk A" };
        fixture.Db.Companies.Add(company);
        await fixture.Db.SaveChangesAsync();

        var settings = new Dictionary<string, string?> { ["Housekeeping:Mode"] = "Apply" };
        if (config != null)
            foreach (var kv in config) settings[kv.Key] = kv.Value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var telemetry = new Mock<IClientTelemetryService>();
        telemetry.Setup(t => t.CleanupOldDataAsync(It.IsAny<int>())).ReturnsAsync((0, 0, 0));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => fixture.CreateContext());
        services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
        services.AddScoped(_ => Mock.Of<ITenantResolver>());
        services.AddScoped<IAuditLogService, AuditLogService>();
        services.AddSingleton(telemetry.Object);
        configure?.Invoke(services);
        var provider = services.BuildServiceProvider();

        return new HousekeepingWorld(fixture, root, new FixedTimeProvider(nowUtc ?? DefaultNow), configuration, provider, company.Id, telemetry);
    }

    public MonthlyArchiver NewArchiver() => new(Scopes, Settings, NullLogger<MonthlyArchiver>.Instance, Time);

    public SystemAuditWriter NewAuditWriter() => new(Scopes, NullLogger<SystemAuditWriter>.Instance);

    public NotificationCleanup NewNotificationCleanup() => new(Scopes, Settings, NullLogger<NotificationCleanup>.Instance, Time);

    public DataHousekeepingJob NewJob(IMonthlyArchiver? archiver = null, IDatabaseVacuum? vacuum = null) =>
        new(Scopes, archiver ?? NewArchiver(), NewNotificationCleanup(), vacuum ?? Vacuum.Object, Settings, NewAuditWriter(), NullLogger<DataHousekeepingJob>.Instance, Time);

    /// <summary>A user who can author notes and receive notifications (desk <see cref="DeskId"/>).</summary>
    public async Task<int> AddUserAsync(string email = "u@test")
    {
        await using var db = Fixture.CreateContext();
        var user = new AppUser { Email = email, DisplayName = email, CompanyId = DeskId, IsActive = true };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    /// <summary>One notification per tuple: (is read, created, read at).</summary>
    public async Task<List<int>> AddNotificationsAsync(int userId, params (bool IsRead, DateTime CreatedAt, DateTime? ReadAt)[] rows)
    {
        await using var db = Fixture.CreateContext();
        var list = rows.Select(r => new UserNotification
        {
            CompanyId = DeskId, UserId = userId, Title = "t", Message = "m", IsRead = r.IsRead,
            CreatedAt = Utc(r.CreatedAt), ReadAt = r.ReadAt.HasValue ? Utc(r.ReadAt.Value) : null,
        }).ToList();
        db.UserNotifications.AddRange(list);
        await db.SaveChangesAsync();
        return list.Select(n => n.Id).ToList();
    }

    // ---- note revisions (PT-28) ---------------------------------------------------------------------------------------------

    /// <summary>
    /// A Free Text with <paramref name="versions"/> revisions (v1..vN, text "v{n}"); revision n is edited at <paramref name="editedAt"/>(n),
    /// the note itself holds the last version. One note per <paramref name="date"/> (the anchor is unique).
    /// </summary>
    public async Task<int> AddFreeTextAsync(int versions, Func<int, DateTime> editedAt, DateOnly? date = null, Func<int, int?>? viaDraft = null)
    {
        await using var db = Fixture.CreateContext();
        var note = new CalendarFreeText
        {
            ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", CalendarKind = AnnotationCalendarKind.Shifts,
            AnchorKind = AnnotationAnchorKind.DateHeader, Date = date ?? new DateOnly(2026, 12, 10), TargetId = 0,
            Text = "v" + versions.ToString(CultureInfo.InvariantCulture), Version = versions,
            CreatedAt = Utc(editedAt(1)), UpdatedAt = Utc(editedAt(versions)),
        };
        for (var n = 1; n <= versions; n++)
            note.Revisions.Add(new CalendarFreeTextRevision
            {
                Version = n, Text = "v" + n.ToString(CultureInfo.InvariantCulture),
                ChangeKind = n == 1 ? AnnotationChangeKind.Created : AnnotationChangeKind.Edited,
                ViaDraftSessionId = viaDraft?.Invoke(n), EditedAt = Utc(editedAt(n)),
            });
        db.CalendarFreeTexts.Add(note);
        await db.SaveChangesAsync();
        return note.Id;
    }

    /// <summary>A cell note with <paramref name="versions"/> revisions, built like <see cref="AddFreeTextAsync"/>.</summary>
    public async Task<int> AddCellNoteAsync(int versions, Func<int, DateTime> editedAt, Func<int, int?>? viaDraft = null)
    {
        await using var db = Fixture.CreateContext();
        var note = new CalendarCellNote
        {
            ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", CalendarKind = AnnotationCalendarKind.Shifts,
            AnchorKind = AnnotationAnchorKind.DateHeader, Date = new DateOnly(2026, 12, 10), TargetId = 0,
            Text = "v" + versions.ToString(CultureInfo.InvariantCulture), Version = versions,
            CreatedAt = Utc(editedAt(1)), UpdatedAt = Utc(editedAt(versions)),
        };
        for (var n = 1; n <= versions; n++)
            note.Revisions.Add(new CalendarCellNoteRevision
            {
                Version = n, Text = "v" + n.ToString(CultureInfo.InvariantCulture),
                ChangeKind = n == 1 ? AnnotationChangeKind.Created : AnnotationChangeKind.Edited,
                ViaDraftSessionId = viaDraft?.Invoke(n), EditedAt = Utc(editedAt(n)),
            });
        db.CalendarCellNotes.Add(note);
        await db.SaveChangesAsync();
        return note.Id;
    }

    /// <summary>A draft session of one user in the given state.</summary>
    public async Task<int> AddDraftSessionAsync(int ownerUserId, DraftSessionStatus status, DateOnly? weekStart = null)
    {
        await using var db = Fixture.CreateContext();
        var week = weekStart ?? new DateOnly(2026, 12, 6);
        var session = new DraftSession
        {
            OwnerUserId = ownerUserId, Surface = DraftSurface.Shifts, WeekStart = week, WeekEnd = week.AddDays(6),
            Status = status, CreatedAt = Utc(Time.GetUtcNow().UtcDateTime),
        };
        db.DraftSessions.Add(session);
        await db.SaveChangesAsync();
        return session.Id;
    }

    /// <summary>The versions a note still has in its revision table, ascending.</summary>
    public List<int> Versions(string revisionTable, string noteColumn, int noteId) =>
        Ids(revisionTable, $"\"{noteColumn}\" = {noteId}", "Version");

    /// <summary>The audit rows of one action, oldest first (read across desks).</summary>
    public async Task<List<AuditLog>> AuditRowsAsync(string action)
    {
        await using var db = Fixture.CreateContext();
        return await db.AuditLogs.IgnoreQueryFilters().Where(a => a.Action == action).OrderBy(a => a.Id).ToListAsync();
    }

    // ---- rows -----------------------------------------------------------------------------------------------------------

    private static DateTime Utc(DateTime ts) => DateTime.SpecifyKind(ts, DateTimeKind.Utc);

    public async Task<List<int>> AddAuditAsync(string action, params DateTime[] timestamps)
    {
        await using var db = Fixture.CreateContext();
        var rows = timestamps.Select((ts, i) => new AuditLog
        {
            CompanyId = DeskId,
            Action = action,
            EntityType = "Test",
            Description = $"row {i} שלום",
            Timestamp = Utc(ts),
        }).ToList();
        db.AuditLogs.AddRange(rows);
        await db.SaveChangesAsync();
        return rows.Select(r => r.Id).ToList();
    }

    public async Task<List<int>> AddApiRequestLogsAsync(params DateTime[] timestamps)
    {
        await using var db = Fixture.CreateContext();
        var rows = timestamps.Select(ts => new ApiRequestLog { Method = "GET", Path = "/api/x", StatusCode = 200, Timestamp = Utc(ts) }).ToList();
        db.ApiRequestLogs.AddRange(rows);
        await db.SaveChangesAsync();
        return rows.Select(r => r.Id).ToList();
    }

    public async Task<List<int>> AddEmailApiLogsAsync(params DateTime[] timestamps)
    {
        await using var db = Fixture.CreateContext();
        var rows = timestamps.Select(ts => new EmailApiLog { CompanyId = DeskId, RequestUrl = "http://mail", EmailSubject = "s", RecipientEmail = "a@b.c", Timestamp = Utc(ts) }).ToList();
        db.EmailApiLogs.AddRange(rows);
        await db.SaveChangesAsync();
        return rows.Select(r => r.Id).ToList();
    }

    public async Task<List<int>> AddGriffinApiLogsAsync(params DateTime[] timestamps)
    {
        await using var db = Fixture.CreateContext();
        var rows = timestamps.Select(ts => new GriffinApiLog { CompanyId = DeskId, RequestUrl = "http://griffin", Timestamp = Utc(ts) }).ToList();
        db.GriffinApiLogs.AddRange(rows);
        await db.SaveChangesAsync();
        return rows.Select(r => r.Id).ToList();
    }

    public long Count(string sqlTable, string? where = null)
    {
        var conn = Fixture.Db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM \"{sqlTable}\"" + (where is null ? "" : " WHERE " + where);
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public List<int> Ids(string sqlTable, string? where = null, string column = "Id")
    {
        var conn = Fixture.Db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT \"{column}\" FROM \"{sqlTable}\"" + (where is null ? "" : " WHERE " + where) + $" ORDER BY \"{column}\"";
        using var reader = cmd.ExecuteReader();
        var ids = new List<int>();
        while (reader.Read()) ids.Add(Convert.ToInt32(reader.GetInt64(0)));
        return ids;
    }

    public int Execute(string sql)
    {
        var conn = Fixture.Db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteNonQuery();
    }

    // ---- zips -----------------------------------------------------------------------------------------------------------

    public string ZipPath(HousekeepingTable table, string archiveId) => Path.Combine(ArchiveRoot, table.ToString(), archiveId + ".zip");

    public IEnumerable<string> FilesOf(HousekeepingTable table, string pattern = "*") =>
        Directory.Exists(Path.Combine(ArchiveRoot, table.ToString()))
            ? Directory.GetFiles(Path.Combine(ArchiveRoot, table.ToString()), pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal)
            : Enumerable.Empty<string>();

    public static IReadOnlyList<string> EntryNames(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        return zip.Entries.Select(e => e.FullName).ToList();
    }

    public static byte[] ReadEntry(string zipPath, string entryName)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        using var stream = zip.GetEntry(entryName)!.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public static List<JsonDocument> RowsOf(string zipPath) =>
        Encoding.UTF8.GetString(ReadEntry(zipPath, "rows.jsonl"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line))
            .ToList();

    public static JsonDocument ManifestOf(string zipPath) => JsonDocument.Parse(ReadEntry(zipPath, "manifest.json"));

    public static string Sha256Hex(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        await Fixture.DisposeAsync();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { /* a handle held by a hung test run: the %TEMP%\pts9 folder is swept by hand */ }
    }
}
