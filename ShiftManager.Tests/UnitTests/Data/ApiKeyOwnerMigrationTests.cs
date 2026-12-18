using System.Data.Common;
using System.Text;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Middleware;
using ShiftManager.Models;
using ShiftManager.Models.Api;
using ShiftManager.Models.Support;
using ShiftManager.Tests.Helpers;
using Xunit.Abstractions;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// P0-08 migrations against a real SQLite FILE in WAL mode, starting from the schema a site database has just before
/// the release (<see cref="PreP008DatabaseTemplate"/>), seeded with legacy keys in the old shape: the approver in
/// CreatedBy and the key in PlainTextKey.
///
/// <list type="bullet">
/// <item><c>ApiKeyOwnerHashOnly</c>: ApprovedByUserId = old CreatedBy, CreatedBy = requester (RD-08: a key without a
/// request row keeps its creator), RevealedAt = CreatedAt (existing keys keep working by hash, RD-05), PlainTextKey =
/// NULL — all in ONE transaction (ruling R21: native ADD COLUMN ... REFERENCES, no table rebuild).</item>
/// <item><c>ApiKeyVacuum</c>: VACUUM + wal_checkpoint(TRUNCATE), so no plaintext byte survives in app.db or
/// app.db-wal; a start killed during VACUUM is followed by a start that applies only this migration (ruling R20:
/// <see cref="StartupMigrator"/> removes EF's stale lock row).</item>
/// </list>
/// </summary>
[Collection(PreP008DatabaseTemplate.CollectionName)]
public sealed class ApiKeyOwnerMigrationTests : IDisposable
{
    private const int CompanyId = 1;
    private const int Requester1 = 101, Requester2 = 102, Approver = 103, Creator = 104;
    private const int KeyOfRequester1 = 1, KeyOfRequester2 = 2, OrphanKeyA = 3, OrphanKeyB = 4;
    private const string LegacyCreatedAt = "2026-01-15 08:30:00";

    // Distinctive legacy plaintexts, searched for byte-for-byte in the database files.
    private const string Plain1 = "sk_LegacyPlaintextRequesterOne0123456789abcdefghijklmn";
    private const string Plain2 = "sk_LegacyPlaintextRequesterTwo0123456789abcdefghijklmn";
    private const string PlainA = "sk_LegacyPlaintextOrphanKeyAAA0123456789abcdefghijklmn";
    private const string PlainB = "sk_LegacyPlaintextOrphanKeyBBB0123456789abcdefghijklmn";
    private static readonly string[] AllPlaintexts = { Plain1, Plain2, PlainA, PlainB };

    private readonly PreP008DatabaseTemplate _template;
    private readonly ITestOutputHelper _output;
    private readonly string _dir;
    private readonly string _dbPath;
    private readonly string _cs;

    public ApiKeyOwnerMigrationTests(PreP008DatabaseTemplate template, ITestOutputHelper output)
    {
        _template = template;
        _output = output;
        _dir = PreP008DatabaseTemplate.NewTempDirectory();
        _dbPath = template.CopyTo(_dir);
        _cs = PreP008DatabaseTemplate.ConnectionStringFor(_dbPath);
    }

    public void Dispose()
    {
        foreach (var file in new[] { "app.db", "crash.db", "model.db" })
            PreP008DatabaseTemplate.ReleaseConnections(Path.Combine(_dir, file));
        PreP008DatabaseTemplate.DeleteDirectory(_dir);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Seed: the pre-P0-08 shape. Users/requests go through EF (their tables are unchanged by this release); the keys
    // are written with the OLD ApiKeys columns via raw SQL, because the current model maps columns that do not exist
    // in this schema yet.
    // ------------------------------------------------------------------------------------------------------------

    private async Task SeedLegacyAsync()
    {
        await using (var ctx = PreP008DatabaseTemplate.OlderSchemaContext(_cs))
        {
            var project = new Project { Name = "P", DisplayName = "P" };
            ctx.Projects.Add(project);
            await ctx.SaveChangesAsync();
            var area = new Area { ProjectId = project.Id, Name = "A", DisplayName = "A" };
            ctx.Areas.Add(area);
            await ctx.SaveChangesAsync();
            var molecule = new Molecule { AreaId = area.Id, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce };
            ctx.Molecules.Add(molecule);
            await ctx.SaveChangesAsync();
            ctx.Companies.Add(new Company { Id = CompanyId, MoleculeId = molecule.Id, Name = "C", DisplayName = "C" });
            ctx.Users.AddRange(
                new AppUser { Id = Requester1, Email = "r1@test.local", DisplayName = "R1", CompanyId = CompanyId, IsActive = true },
                new AppUser { Id = Requester2, Email = "r2@test.local", DisplayName = "R2", CompanyId = CompanyId, IsActive = true },
                new AppUser { Id = Approver, Email = "ap@test.local", DisplayName = "Approver", CompanyId = CompanyId, IsActive = true, Role = UserRole.Manager },
                new AppUser { Id = Creator, Email = "cr@test.local", DisplayName = "Creator", CompanyId = CompanyId, IsActive = true, Role = UserRole.Owner });
            await ctx.SaveChangesAsync();
        }

        await using (var conn = new SqliteConnection(_cs))
        {
            await conn.OpenAsync();
            await InsertLegacyKeyAsync(conn, KeyOfRequester1, Approver, Plain1);
            await InsertLegacyKeyAsync(conn, KeyOfRequester2, Approver, Plain2);
            await InsertLegacyKeyAsync(conn, OrphanKeyA, Creator, PlainA); // no request row (RD-08)
            await InsertLegacyKeyAsync(conn, OrphanKeyB, Creator, PlainB); // no request row (RD-08)
        }

        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
        {
            ctx.ApiKeyRequests.AddRange(
                ApprovedRequest(Requester1, KeyOfRequester1),
                ApprovedRequest(Requester2, KeyOfRequester2)); // regenerated in the past: same key id, link holds
            await ctx.SaveChangesAsync();
        }
    }

    private static async Task InsertLegacyKeyAsync(SqliteConnection conn, int id, int createdBy, string plaintext)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "INSERT INTO \"ApiKeys\" (\"Id\", \"CompanyId\", \"CreatedAt\", \"CreatedBy\", \"ExpiresAt\", \"IsActive\", \"KeyHash\", " +
            "\"LastUsedAt\", \"Name\", \"PlainTextKey\", \"RateLimitPerMinute\", \"Scopes\") " +
            "VALUES ($id, $company, $createdAt, $createdBy, NULL, 1, $hash, NULL, $name, $plain, 100, 'chore:read,chore:write');";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$company", CompanyId);
        cmd.Parameters.AddWithValue("$createdAt", LegacyCreatedAt);
        cmd.Parameters.AddWithValue("$createdBy", createdBy);
        cmd.Parameters.AddWithValue("$hash", ApiAuthenticationMiddleware.HashApiKey(plaintext));
        cmd.Parameters.AddWithValue("$name", "legacy-" + id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$plain", plaintext);
        await cmd.ExecuteNonQueryAsync();
    }

    private static ApiKeyRequest ApprovedRequest(int requester, int keyId) => new()
    {
        CompanyId = CompanyId,
        RequestedBy = requester,
        Name = "legacy-" + keyId.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Description = "legacy",
        RequestedScopes = "chore:read,chore:write",
        Status = ApiKeyRequestStatus.Approved,
        RequestedAt = new DateTime(2026, 1, 14, 9, 0, 0, DateTimeKind.Utc),
        ReviewedBy = Approver,
        ReviewedAt = new DateTime(2026, 1, 15, 8, 30, 0, DateTimeKind.Utc),
        GeneratedApiKeyId = keyId,
    };

    // ------------------------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------------------------

    private async Task<IReadOnlyList<string>> MigrationsFromVacuumOnwardsAsync()
    {
        await using var ctx = PreP008DatabaseTemplate.Context(_cs);
        return ctx.Database.GetMigrations().SkipWhile(m => m != _template.VacuumMigrationId).ToList();
    }

    private static async Task<IReadOnlyList<string>> PendingAsync(string cs)
    {
        await using var ctx = PreP008DatabaseTemplate.Context(cs);
        return (await ctx.Database.GetPendingMigrationsAsync()).ToList();
    }

    private static async Task<long> ScalarAsync(string cs, string sql)
    {
        await using var conn = new SqliteConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<(int CreatedBy, int? ApprovedBy, string? RevealedAt, string CreatedAt, string? Plain)> ReadKeyAsync(string cs, int id)
    {
        await using var conn = new SqliteConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT \"CreatedBy\", \"ApprovedByUserId\", \"RevealedAt\", \"CreatedAt\", \"PlainTextKey\" FROM \"ApiKeys\" WHERE \"Id\" = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await using var r = await cmd.ExecuteReaderAsync();
        (await r.ReadAsync()).Should().BeTrue($"key {id} must exist");
        return (r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2),
            r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4));
    }

    /// <summary>Byte search in a database file (read while SQLite may hold it open, as an attacker with disk access would).</summary>
    private static bool FileContains(string path, string text)
    {
        if (!File.Exists(path)) return false;
        byte[] bytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var memory = new MemoryStream())
        {
            stream.CopyTo(memory);
            bytes = memory.ToArray();
        }
        return bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;
    }

    private static IEnumerable<string> PlaintextsFoundIn(string dbPath) =>
        AllPlaintexts.Where(p => FileContains(dbPath, p) || FileContains(dbPath + "-wal", p));

    private static async Task<ApiAuthResult> AuthenticateAsync(string cs, string apiKey)
    {
        await using var ctx = PreP008DatabaseTemplate.Context(cs);
        System.Security.Claims.ClaimsPrincipal? forwarded = null;
        var middleware = new ApiAuthenticationMiddleware(
            c => { forwarded = c.User; return Task.CompletedTask; },
            NullLogger<ApiAuthenticationMiddleware>.Instance, new NoopBackgroundQueue());
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        http.Request.Path = "/api/v1/chores";
        http.Request.Method = "POST";
        http.Request.Headers["X-API-Key"] = apiKey;
        http.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(http, ctx);
        http.Response.Body.Position = 0;
        return new ApiAuthResult(http.Response.StatusCode, forwarded, await new StreamReader(http.Response.Body).ReadToEndAsync());
    }

    private static string Id(int id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------------------------
    // Tests
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task LegacyKeys_AfterBothMigrations_HaveTheirOwnerBackfilled_KeepWorking_AndNoPlaintextByteRemainsOnDisk()
    {
        await SeedLegacyAsync();
        PlaintextsFoundIn(_dbPath).Should().BeEquivalentTo(AllPlaintexts,
            "control: before the release every legacy plaintext is on disk, so the search below is meaningful");

        // An idle open connection, like the pooled ones a running app holds: the WAL file stays, so its content is
        // checked too, and VACUUM + TRUNCATE must succeed next to it.
        await using var idle = new SqliteConnection(_cs);
        await idle.OpenAsync();

        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
        {
            await StartupMigrator.MigrateAsync(ctx, NullLogger.Instance);
        }

        (await PendingAsync(_cs)).Should().BeEmpty();
        File.Exists(_dbPath + "-wal").Should().BeTrue("the idle connection keeps the WAL file in place for the check");
        PlaintextsFoundIn(_dbPath).Should().BeEmpty("VACUUM + wal_checkpoint(TRUNCATE) leave no plaintext in app.db or app.db-wal");

        var k1 = await ReadKeyAsync(_cs, KeyOfRequester1);
        k1.ApprovedBy.Should().Be(Approver, "the old CreatedBy was the approver");
        k1.CreatedBy.Should().Be(Requester1, "CreatedBy is backfilled from the request (GeneratedApiKeyId -> RequestedBy)");
        k1.RevealedAt.Should().Be(k1.CreatedAt, "existing keys count as revealed (RD-05: no rotation)");
        k1.Plain.Should().BeNull();
        var k2 = await ReadKeyAsync(_cs, KeyOfRequester2);
        k2.CreatedBy.Should().Be(Requester2);
        k2.ApprovedBy.Should().Be(Approver);
        (await ScalarAsync(_cs, "SELECT COUNT(*) FROM \"ApiKeys\" WHERE \"PlainTextKey\" IS NOT NULL;")).Should().Be(0);

        var rest1 = await AuthenticateAsync(_cs, Plain1);
        rest1.Authenticated.Should().BeTrue("existing integrations keep working by hash");
        rest1.UserIdClaim.Should().Be(Id(Requester1), "REST writes are now credited to the requester");
        (await AuthenticateAsync(_cs, Plain2)).UserIdClaim.Should().Be(Id(Requester2));

        await idle.CloseAsync();
        PreP008DatabaseTemplate.ReleaseConnections(_dbPath);
        PlaintextsFoundIn(_dbPath).Should().BeEmpty("nor after every connection closed");
    }

    [Fact]
    public async Task AKeyWithoutARequestRow_KeepsItsCreator_StillAuthenticates_AndItsOwnerCanListRevokeAndRegenerateIt()
    {
        await SeedLegacyAsync();
        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
        {
            await StartupMigrator.MigrateAsync(ctx, NullLogger.Instance);
        }

        var orphan = await ReadKeyAsync(_cs, OrphanKeyA);
        orphan.CreatedBy.Should().Be(Creator, "RD-08: a key without a request row keeps its CreatedBy");
        orphan.RevealedAt.Should().NotBeNull();
        (await AuthenticateAsync(_cs, PlainA)).UserIdClaim.Should().Be(Id(Creator), "today's REST identity for it is kept");

        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
        {
            var keys = await ApiKeyTestDb.NewService(ctx, CompanyId).ListUserKeysAsync(CompanyId, Creator);
            keys.Select(k => k.Id).Should().BeEquivalentTo(new[] { OrphanKeyA, OrphanKeyB }, "its owner sees it like any other key");
        }

        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
        {
            var (ok, error) = await ApiKeyTestDb.NewService(ctx, CompanyId).RegenerateApiKeyAsync(OrphanKeyA, Creator);
            ok.Should().BeTrue($"the owner regenerates their key (error: {error})");
        }
        (await AuthenticateAsync(_cs, PlainA)).StatusCode.Should().Be(401, "the regenerated key replaced the old one");
        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
        {
            var (newKey, error) = await ApiKeyTestDb.NewService(ctx, CompanyId).RevealApiKeyAsync(OrphanKeyA, Creator);
            error.Should().BeNull();
            (await AuthenticateAsync(_cs, newKey!)).UserIdClaim.Should().Be(Id(Creator));
        }

        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
        {
            var (_, error) = await ApiKeyTestDb.NewService(ctx, CompanyId).RevokeApiKeyAsync(OrphanKeyB, Creator, "cleanup");
            error.Should().BeNull("the owner can revoke it");
        }
        (await AuthenticateAsync(_cs, PlainB)).StatusCode.Should().Be(401);
    }

    [Fact]
    public async Task AStartKilledDuringVacuum_IsFollowedByAStartThatResumesAtApiKeyVacuum_AndCompletes()
    {
        await SeedLegacyAsync();
        var crashPath = Path.Combine(_dir, "crash.db");

        // First start: dies at the VACUUM. The interceptor first copies app.db + app.db-wal byte for byte — the state a
        // killed process leaves on disk (SQLite discards the unfinished VACUUM's uncommitted frames on recovery).
        var killer = new KillAtVacuum(_dbPath, crashPath);
        await using (var ctx = PreP008DatabaseTemplate.Context(_cs, killer))
        {
            var died = await Record.ExceptionAsync(() => StartupMigrator.MigrateAsync(ctx, NullLogger.Instance));
            died.Should().NotBeNull();
            Unwrap(died!).Should().ContainItemsAssignableTo<SimulatedKill>();
        }
        killer.SnapshotTaken.Should().BeTrue();

        var crashCs = PreP008DatabaseTemplate.ConnectionStringFor(crashPath);
        // ApiKeyVacuum is no longer the last migration (FND-02 added migration 3 after it): what is left is ApiKeyVacuum and
        // every migration after it, in order — never ApiKeyOwnerHashOnly or anything before it.
        (await PendingAsync(crashCs)).Should().Equal(await MigrationsFromVacuumOnwardsAsync(),
            "the irreversible steps were committed and recorded before the VACUUM; only ApiKeyVacuum and the migrations after it are left");
        (await ScalarAsync(crashCs, $"SELECT COUNT(*) FROM \"{StartupMigrator.EfMigrationsLockTable}\";")).Should().Be(1,
            "EF Core commits its migration lock row before applying anything, and the killed process never deleted it");
        PlaintextsFoundIn(crashPath).Should().NotBeEmpty("control: before the VACUUM the plaintext is still on disk");

        // Next start, on the crashed files.
        var spy = new CommandSpy();
        var logger = new ListLogger();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var idle = new SqliteConnection(crashCs);
        await idle.OpenAsync();
        await using (var ctx = PreP008DatabaseTemplate.Context(crashCs, spy))
        {
            try
            {
                await StartupMigrator.MigrateAsync(ctx, logger, timeout.Token);
            }
            catch (OperationCanceledException)
            {
                throw new Xunit.Sdk.XunitException(
                    "The next start was still waiting after 30 s: EF Core's stale __EFMigrationsLock row blocks every start.");
            }
        }

        (await PendingAsync(crashCs)).Should().BeEmpty("the next start completes");
        logger.Has(19002).Should().BeTrue("the stale EF lock row is found, removed and logged");
        (await ScalarAsync(crashCs, $"SELECT COUNT(*) FROM \"{StartupMigrator.EfMigrationsLockTable}\";")).Should().Be(0);
        spy.Commands.Should().Contain(c => c.Contains("VACUUM", StringComparison.Ordinal));
        spy.Commands.Should().NotContain(c => c.Contains("ADD \"ApprovedByUserId\"", StringComparison.Ordinal),
            "ApiKeyOwnerHashOnly is not applied again");
        spy.Commands.Should().NotContain(c => c.Contains("SET \"ApprovedByUserId\" = \"CreatedBy\"", StringComparison.Ordinal),
            "the irreversible data steps never run twice");
        var k1 = await ReadKeyAsync(crashCs, KeyOfRequester1);
        k1.ApprovedBy.Should().Be(Approver, "had the copy step re-run after the backfill it would name the requester");
        k1.CreatedBy.Should().Be(Requester1);
        PlaintextsFoundIn(crashPath).Should().BeEmpty("the re-run VACUUM erased the plaintext from app.db and app.db-wal");

        await idle.CloseAsync();
        PreP008DatabaseTemplate.ReleaseConnections(crashPath);
        PlaintextsFoundIn(crashPath).Should().BeEmpty("nor after every connection closed");
    }

    [Fact]
    public async Task TheMigratedApproverForeignKey_IsSetNull_SoDeletingTheApproverNullsItAndTheKeySurvives()
    {
        await SeedLegacyAsync();
        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
        {
            await StartupMigrator.MigrateAsync(ctx, NullLogger.Instance);
        }

        // Not pooled: a different connection string is a different pool, which Dispose's pool release would not reach,
        // so a pooled connection would keep app.db open after the test.
        var foreignKeys = new SqliteConnectionStringBuilder(_cs) { ForeignKeys = true, Pooling = false }.ToString();
        await using (var conn = new SqliteConnection(foreignKeys))
        {
            await conn.OpenAsync();
            await using (var check = conn.CreateCommand())
            {
                check.CommandText = "SELECT \"on_delete\" FROM pragma_foreign_key_list('ApiKeys') WHERE \"from\" = 'ApprovedByUserId';";
                (await check.ExecuteScalarAsync()).Should().Be("SET NULL");
            }
            // What the hard delete on /Admin/Users does first for an approver (ApiKeyRequests.ReviewedBy is Restrict).
            await using (var unlink = conn.CreateCommand())
            {
                unlink.CommandText = $"UPDATE \"ApiKeyRequests\" SET \"ReviewedBy\" = NULL WHERE \"ReviewedBy\" = {Approver};";
                await unlink.ExecuteNonQueryAsync();
            }
            await using var delete = conn.CreateCommand();
            delete.CommandText = $"DELETE FROM \"Users\" WHERE \"Id\" = {Approver};";
            (await delete.ExecuteNonQueryAsync()).Should().Be(1, "the approver's approvals must not block deleting them");
        }

        var k1 = await ReadKeyAsync(_cs, KeyOfRequester1);
        k1.ApprovedBy.Should().BeNull("ON DELETE SET NULL");
        k1.CreatedBy.Should().Be(Requester1);
        (await AuthenticateAsync(_cs, Plain1)).Authenticated.Should().BeTrue("the owner's key survives its approver");
    }

    [Fact]
    public async Task TheMigratedApiKeysSchema_MatchesTheModel()
    {
        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
        {
            await StartupMigrator.MigrateAsync(ctx, NullLogger.Instance);
            ctx.Database.HasPendingModelChanges().Should().BeFalse("the snapshot and Designers are exactly as EF generated them");
        }

        var modelPath = Path.Combine(_dir, "model.db");
        var modelCs = PreP008DatabaseTemplate.ConnectionStringFor(modelPath);
        await using (var ctx = PreP008DatabaseTemplate.Context(modelCs))
        {
            await ctx.Database.EnsureCreatedAsync(); // the schema EF derives from the model itself
        }

        var migrated = await DescribeTableAsync(_cs, "ApiKeys");
        var fromModel = await DescribeTableAsync(modelCs, "ApiKeys");
        _output.WriteLine(string.Join(Environment.NewLine, migrated));
        migrated.Should().Equal(fromModel, "columns, foreign keys (with actions) and indexes of the migrated table match the model");
    }

    [Fact]
    public async Task ApiKeyOwnerHashOnly_IsOneTransaction_IncludingItsHistoryRow()
    {
        await using var ctx = PreP008DatabaseTemplate.Context(_cs);
        var script = ctx.GetService<IMigrator>().GenerateScript(_template.PreviousMigrationId, _template.OwnerHashOnlyMigrationId);
        _output.WriteLine(script);

        // EF's script marks every transaction boundary the executor uses: it COMMITs before a transaction-suppressed
        // command and BEGINs again after it (Migrator.GenerateScript). One BEGIN ... COMMIT around everything means
        // the migration — data steps and history row together — is atomic.
        CountOf(script, "BEGIN TRANSACTION;").Should().Be(1);
        CountOf(script, "COMMIT;").Should().Be(1);
        script.Should().NotContain("PRAGMA foreign_keys", "no table rebuild (ruling R21)");
        script.Should().NotContain("ef_temp_");
        script.IndexOf("INSERT INTO \"__EFMigrationsHistory\"", StringComparison.Ordinal)
            .Should().BeLessThan(script.IndexOf("COMMIT;", StringComparison.Ordinal), "the history row commits with the data steps");
        script.IndexOf("SET \"ApprovedByUserId\" = \"CreatedBy\"", StringComparison.Ordinal)
            .Should().BeLessThan(script.IndexOf("SET \"CreatedBy\" = (", StringComparison.Ordinal),
                "the approver is copied out of CreatedBy before CreatedBy is overwritten");
    }

    private static int CountOf(string text, string token)
    {
        var count = 0;
        for (var i = text.IndexOf(token, StringComparison.Ordinal); i >= 0; i = text.IndexOf(token, i + token.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static async Task<List<string>> DescribeTableAsync(string cs, string table)
    {
        var lines = new List<string>();
        await using var conn = new SqliteConnection(cs);
        await conn.OpenAsync();

        async Task AddAsync(string prefix, string sql)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            await using var r = await cmd.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await r.ReadAsync())
                rows.Add(prefix + string.Join("|", Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "NULL" : Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
            lines.AddRange(rows.OrderBy(x => x, StringComparer.Ordinal));
        }

        await AddAsync("column:", $"SELECT name, type, \"notnull\", dflt_value, pk FROM pragma_table_info('{table}');");
        await AddAsync("fk:", $"SELECT \"from\", \"table\", \"to\", on_update, on_delete, \"match\" FROM pragma_foreign_key_list('{table}');");
        await AddAsync("index:", $"SELECT il.name, il.\"unique\", il.partial, group_concat(ii.name) FROM pragma_index_list('{table}') AS il " +
                                 "JOIN pragma_index_info(il.name) AS ii GROUP BY il.name;");
        return lines;
    }

    private static IEnumerable<Exception> Unwrap(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
            yield return e;
    }

    private sealed class SimulatedKill : Exception
    {
        public SimulatedKill() : base("Simulated process kill during VACUUM") { }
    }

    /// <summary>Snapshots the database files at the moment VACUUM starts, then stops the start — a kill at that point.</summary>
    private sealed class KillAtVacuum(string dbPath, string snapshotPath) : DbCommandInterceptor
    {
        public bool SnapshotTaken { get; private set; }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Intercept(command);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Intercept(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Intercept(DbCommand command)
        {
            if (!command.CommandText.TrimStart().StartsWith("VACUUM", StringComparison.OrdinalIgnoreCase))
                return;
            CopyShared(dbPath, snapshotPath);
            if (File.Exists(dbPath + "-wal"))
                CopyShared(dbPath + "-wal", snapshotPath + "-wal");
            SnapshotTaken = true;
            throw new SimulatedKill();
        }

        private static void CopyShared(string from, string to)
        {
            using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var target = new FileStream(to, FileMode.CreateNew, FileAccess.Write);
            source.CopyTo(target);
        }
    }

    /// <summary>Records every command text the context executes.</summary>
    private sealed class CommandSpy : DbCommandInterceptor
    {
        private readonly List<string> _commands = new();

        public IReadOnlyList<string> Commands
        {
            get { lock (_commands) return _commands.ToList(); }
        }

        private void Record(DbCommand command)
        {
            lock (_commands) _commands.Add(command.CommandText);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Record(command);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Record(command);
            return base.ScalarExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
