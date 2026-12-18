using System.Data.Common;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Services.Audit;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// An <see cref="IHttpContextAccessor"/> that, like the real one, keeps the context per async flow. A value set in one flow wins in that flow; a flow that
/// never set one sees the last value set anywhere (a context set inside an async setup method does not flow back to the test that called it).
/// </summary>
internal sealed class FlowHttpContextAccessor : IHttpContextAccessor
{
    private readonly AsyncLocal<HttpContext?> _current = new();
    private readonly AsyncLocal<bool> _set = new();
    private HttpContext? _shared;

    public HttpContext? HttpContext
    {
        get => _set.Value ? _current.Value : Volatile.Read(ref _shared);
        set
        {
            _current.Value = value;
            _set.Value = true;
            Volatile.Write(ref _shared, value);
        }
    }
}

/// <summary>Counts what a save does to the database: the SQL commands, the transaction events and the number of SaveChanges calls.</summary>
internal sealed class AuditSaveEvents
{
    private readonly object _gate = new();
    private readonly List<string> _commands = new();
    private readonly List<string> _transactions = new();
    private int _saves;

    public IReadOnlyList<string> Commands { get { lock (_gate) return _commands.ToList(); } }
    public IReadOnlyList<string> Transactions { get { lock (_gate) return _transactions.ToList(); } }
    public int SaveChangesCalls => Volatile.Read(ref _saves);

    public void Command(string text) { lock (_gate) _commands.Add(text); }
    public void Transaction(string text) { lock (_gate) _transactions.Add(text); }
    public void Save() => Interlocked.Increment(ref _saves);

    public int Count(string transactionEvent) { lock (_gate) return _transactions.Count(t => t == transactionEvent); }
    public int CommandsContaining(string fragment) { lock (_gate) return _commands.Count(c => c.Contains(fragment, StringComparison.OrdinalIgnoreCase)); }
    public int IndexOfCommand(string fragment) { lock (_gate) return _commands.FindIndex(c => c.Contains(fragment, StringComparison.OrdinalIgnoreCase)); }
    public int IndexOfTransaction(string text) { lock (_gate) return _transactions.IndexOf(text); }

    /// <summary>The order of commands and transaction events together, for "the audit INSERT is before the COMMIT".</summary>
    public readonly List<string> Timeline = new();

    public void Mark(string text) { lock (_gate) Timeline.Add(text); }
}

internal sealed class SaveCountingInterceptor : SaveChangesInterceptor
{
    private readonly AuditSaveEvents _events;
    public SaveCountingInterceptor(AuditSaveEvents events) => _events = events;

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        _events.Save();
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        _events.Save();
        return new ValueTask<InterceptionResult<int>>(result);
    }
}

internal sealed class CommandRecordingInterceptor : DbCommandInterceptor
{
    private readonly AuditSaveEvents _events;
    public CommandRecordingInterceptor(AuditSaveEvents events) => _events = events;

    private void Seen(DbCommand command)
    {
        _events.Command(command.CommandText);
        _events.Mark("cmd:" + command.CommandText.TrimStart().Split(' ', 3).Take(3).Aggregate(string.Empty, (a, b) => a + " " + b).Trim());
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) { Seen(command); return result; }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) { Seen(command); return new(result); }
    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result) { Seen(command); return result; }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) { Seen(command); return new(result); }
    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result) { Seen(command); return result; }
    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default) { Seen(command); return new(result); }
}

internal sealed class TransactionRecordingInterceptor : DbTransactionInterceptor
{
    private readonly AuditSaveEvents _events;
    public TransactionRecordingInterceptor(AuditSaveEvents events) => _events = events;

    private void Seen(string what) { _events.Transaction(what); _events.Mark("tx:" + what); }

    public override InterceptionResult<DbTransaction> TransactionStarting(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result) { Seen("begin"); return result; }
    public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default) { Seen("begin"); return new(result); }
    public override InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result) { Seen("commit"); return result; }
    public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) { Seen("commit"); return new(result); }
    public override InterceptionResult TransactionRollingBack(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result) { Seen("rollback"); return result; }
    public override ValueTask<InterceptionResult> TransactionRollingBackAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) { Seen("rollback"); return new(result); }
}

/// <summary>
/// PT-26 (B2): the world of the interceptor tests: a real SQLite database (the production schema), a seeded desk, an actor and a subject, and a context
/// wired like Program.cs wires it: <see cref="CompanyIdInterceptor"/> first, then the real <see cref="AuditChangeCaptureInterceptor"/>, with counters
/// for commands, transactions and SaveChanges calls. The request is a signed-in user unless a test changes it.
/// </summary>
internal sealed class AuditCaptureWorld : IAsyncDisposable
{
    public const int Actor = 7;
    public const int Subject = 8;
    public const int Third = 9;
    public const int InstanceId = 100;
    public const int AssignmentId = 200;
    public const int ShiftTypeId = 5;

    public SqliteDbContextFixture Fx { get; }
    public AppDbContext Ctx { get; }
    public AuditChangeCaptureInterceptor Capture { get; }
    public AuditCaptureSwitch Switch { get; } = new();
    public RecordingLogger<AuditChangeCaptureInterceptor> Log { get; } = new();
    public FlowHttpContextAccessor Http { get; } = new();
    public AuditSaveEvents Events { get; } = new();

    /// <summary>What the tenant resolver says for the request (0 = no tenant).</summary>
    public int TenantId { get; set; } = 1;

    private readonly ServiceProvider _requestServices;

    private AuditCaptureWorld(SqliteDbContextFixture fx, IAuditCaptureSwitch? captureSwitch)
    {
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(() => TenantId);
        _requestServices = new ServiceCollection().AddSingleton(tenant.Object).BuildServiceProvider();

        Fx = fx;
        Capture = new AuditChangeCaptureInterceptor(Http, captureSwitch ?? Switch, Log);
        Ctx = BuildContext((SqliteConnection)fx.Db.Database.GetDbConnection(), Capture, Events);
        NewRequest(Actor);
    }

    /// <summary>A context on <paramref name="connection"/> wired like Program.cs wires it (CompanyIdInterceptor first, then the capture interceptor), optionally with event counters.</summary>
    public static AppDbContext BuildContext(SqliteConnection connection, AuditChangeCaptureInterceptor capture, AuditSaveEvents? events = null)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(
                new CompanyIdInterceptor(new ServiceCollection().BuildServiceProvider(), new ConfigurationBuilder().Build(), NullLogger<CompanyIdInterceptor>.Instance),
                capture);
        if (events != null)
            builder.AddInterceptors(new SaveCountingInterceptor(events), new CommandRecordingInterceptor(events), new TransactionRecordingInterceptor(events));
        return new AppDbContext(builder.Options, null);
    }

    /// <summary>The services a request carries (the tenant resolver), for tests that build their own HttpContext.</summary>
    public IServiceProvider RequestServices => _requestServices;

    public static async Task<AuditCaptureWorld> CreateAsync(IAuditCaptureSwitch? captureSwitch = null)
    {
        var fx = await SqliteDbContextFixture.CreateAsync();
        Seed(fx.Db);
        fx.Db.ChangeTracker.Clear();
        return new AuditCaptureWorld(fx, captureSwitch);
    }

    /// <summary>The rows every test starts from: one project/area/molecule, two desks, an actor (7), a subject (8) and a third person (9) on desk 1, a shift type (5), an instance (100) and an assignment (200).</summary>
    public static void Seed(AppDbContext db)
    {
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce });
        db.Companies.Add(new Company { Id = 1, Name = "Desk One", Slug = "d1", DisplayName = "Desk One", MoleculeId = 1 });
        db.Companies.Add(new Company { Id = 2, Name = "Desk Two", Slug = "d2", DisplayName = "Desk Two", MoleculeId = 1 });
        db.Users.Add(new AppUser { Id = Actor, Email = "actor@test", DisplayName = "Actor Seven", CompanyId = 1, IsActive = true });
        db.Users.Add(new AppUser { Id = Subject, Email = "subject@test", DisplayName = "Subject Eight", CompanyId = 1, IsActive = true });
        db.Users.Add(new AppUser { Id = Third, Email = "third@test", DisplayName = "Third Nine", CompanyId = 1, IsActive = true });
        db.ShiftTypes.Add(new ShiftType { Id = ShiftTypeId, Key = "CUSTOM_A", NameEn = "Night North", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0), CompanyId = 1, MoleculeId = 1, RowColor = "#112233" });
        db.ShiftInstances.Add(new ShiftInstance { Id = InstanceId, CompanyId = 1, ShiftTypeId = ShiftTypeId, WorkDate = new DateOnly(2026, 12, 15), Name = "Named", StaffingRequired = 1 });
        db.ShiftAssignments.Add(new ShiftAssignment { Id = AssignmentId, CompanyId = 1, ShiftInstanceId = InstanceId, UserId = Subject });
        db.SaveChanges();
    }

    // ----- the request -----------------------------------------------------------------------------------------------------------

    /// <summary>A fresh request for a signed-in person (a new HttpContext: the per-request actor cache starts empty).</summary>
    public HttpContext NewRequest(int userId)
    {
        var http = AuditCaptureKit.SignedIn(userId, _requestServices);
        Http.HttpContext = http;
        return http;
    }

    /// <summary>A request authenticated like an API key: no NameIdentifier, a <c>UserId</c> claim (the key's owner).</summary>
    public HttpContext NewApiKeyRequest(int ownerId)
    {
        var http = new DefaultHttpContext { RequestServices = _requestServices };
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("UserId", ownerId.ToString()), new Claim("ApiKeyId", "3") }, "ApiKey"));
        Http.HttpContext = http;
        return http;
    }

    public void NoRequest() => Http.HttpContext = null;

    public void Anonymous() => Http.HttpContext = new DefaultHttpContext { RequestServices = _requestServices };

    // ----- reading what was stored --------------------------------------------------------------------------------------------

    /// <summary>The audit rows as stored (a context without interceptors on the same connection; call only when no transaction is open on it).</summary>
    public async Task<List<AuditLog>> AuditRows()
    {
        await using var plain = Fx.CreateContext();
        return await plain.AuditLogs.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
    }

    public async Task<List<AuditLog>> AutoRows() => (await AuditRows()).Where(r => r.Action.StartsWith("Auto:", StringComparison.Ordinal)).ToList();

    public AppDbContext PlainContext() => Fx.CreateContext();

    public async ValueTask DisposeAsync()
    {
        await Ctx.DisposeAsync();
        await Fx.DisposeAsync();
        await _requestServices.DisposeAsync();
    }
}
