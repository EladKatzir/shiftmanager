using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ShiftManager.Data;
using ShiftManager.Services;
using ShiftManager.Tests.UnitTests.Security;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// Test fixture that creates an <see cref="AppDbContext"/> backed by a real SQLite in-memory
/// database — NOT the EF Core `UseInMemoryDatabase` provider.
///
/// **Why this exists**: the EF Core In-Memory provider executes LINQ in C# without invoking
/// the SQL translator. That makes it blind to LINQ-to-SQL translation failures, which is
/// exactly the bug class that produced GRIFFIN-USERLOOKUP-510 in production (a
/// `.ToLowerInvariant()` inside an EF expression that the SQLite provider cannot translate).
/// All 1256 existing tests passed against the In-Memory provider while the real SQLite engine
/// would have thrown `InvalidOperationException` on the first invocation.
///
/// **When to use**: any new test that exercises an EF query expression — `.Where(...)`,
/// `.FirstOrDefaultAsync(...)`, `.AnyAsync(...)`, `.CountAsync(...)`, `.OrderBy(...)`,
/// `.Select(...)`, etc. — should use this fixture instead of `UseInMemoryDatabase`. The
/// SQLite provider is the same translator that runs in production, so anything that translates
/// here will work in production and anything that throws here is a real bug.
///
/// **When NOT to use**: tests that only exercise service business logic on already-materialized
/// objects (e.g. validation rules, mapping functions) and never touch the EF query layer can
/// keep using In-Memory — those tests don't gain anything from the SQLite engine.
///
/// **Usage**:
/// <code>
/// using var fixture = await SqliteDbContextFixture.CreateAsync();
/// fixture.Db.Users.Add(new AppUser { ... });
/// await fixture.Db.SaveChangesAsync();
/// // ... run tests against fixture.Db ...
/// </code>
///
/// The fixture implements <see cref="IAsyncDisposable"/> — the connection is closed and the
/// in-memory database is destroyed when disposed. Each fixture gets its own isolated DB.
///
/// **Second context**: <see cref="CreateContext"/> returns another <see cref="AppDbContext"/> on the same
/// connection (own change tracker, same database) — for tests that need two writers/readers, such as optimistic
/// concurrency conflicts.
/// </summary>
public sealed class SqliteDbContextFixture : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly ITenantResolver? _tenantResolver;
    public AppDbContext Db { get; }

    private SqliteDbContextFixture(
        SqliteConnection connection,
        DbContextOptions<AppDbContext> options,
        ITenantResolver? tenantResolver,
        AppDbContext db)
    {
        _connection = connection;
        _options = options;
        _tenantResolver = tenantResolver;
        Db = db;
    }

    /// <summary>
    /// Returns a NEW <see cref="AppDbContext"/> on this fixture's single open connection, so it sees the same
    /// in-memory database as <see cref="Db"/> (and every other context from this method) but has its own change
    /// tracker. It uses the same options and tenant resolver as <see cref="Db"/>, so a tenant-aware fixture's
    /// company query filters apply to it too. The caller owns the returned context and should dispose it; the
    /// connection stays owned by the fixture.
    /// </summary>
    public AppDbContext CreateContext() => new(_options, _tenantResolver);

    /// <summary>
    /// Create a fresh SQLite-backed AppDbContext with the production schema applied.
    /// EnsureCreated() materialises every table the model defines — no migrations needed
    /// because we're starting from an empty in-memory file.
    /// </summary>
    public static async Task<SqliteDbContextFixture> CreateAsync(ITenantResolver? tenantResolver = null)
    {
        // ":memory:" databases are scoped to the connection. We keep the connection alive
        // for the lifetime of the fixture so the in-memory DB persists across queries; when
        // the connection closes, the DB is gone.
        var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection);

        // A resolver switches the Chore/User/... company query filters ON (AppDbContext only
        // registers them when a resolver is present). Without one, cross-tenant bugs are invisible.
        //
        // EF caches the model per context type for the whole test process, and the filters are baked in
        // (closing over the first builder's resolver) — or omitted entirely — at that point. So a
        // tenant-aware fixture must get its own freshly built model, or it silently inherits whatever
        // an earlier test built (no filters, or filters bound to another resolver) and the result
        // depends on test order. Resolver-less callers keep the shared cached model: rebuilding it
        // per test would slow every existing test for no benefit.
        if (tenantResolver != null)
        {
            optionsBuilder.ReplaceService<IModelCacheKeyFactory, DynamicModelCacheKeyFactory>();
        }

        var options = optionsBuilder.Options;
        var db = new AppDbContext(options, tenantResolver);
        await db.Database.EnsureCreatedAsync();

        return new SqliteDbContextFixture(connection, options, tenantResolver, db);
    }

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
